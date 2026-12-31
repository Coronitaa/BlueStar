/* bs_webview_windows.c - WebView2 COM backend (C11 + COBJMACROS).
 *
 * Compiles the real backend only when <WebView2.h> is on the include
 * path (NuGet Microsoft.Web.WebView2, pinned by
 * blood/tools/build-webview-native.ps1; header + WebView2Loader.dll
 * are vendored under blood/native/webview/vendor/, never committed).
 * Without the header this TU is the honest stub.
 *
 * The loader DLL is loaded at runtime (exe directory first, then
 * config browser_executable_folder, then the DLL search path) so the
 * binary never link-depends on it. Runtime resolution mirrors .NET:
 * config browser_executable_folder, else installed Evergreen, else a
 * bundled fixed runtime in <exe>\WebView2Runtime when it contains
 * msedgewebview2.exe. Granting the AppContainer sandbox ACLs on that
 * folder (the .NET .acl-granted icacls step) is a packaging step, not
 * done here; see docs/WEBVIEW2_BRIDGE.md.
 *
 * parent_handle != 0 creates a child window inside it (embedding once
 * the Blood ui package exposes an HWND); 0 creates an owned top-level
 * window. All calls/callbacks run on the creating (STA) thread.
 */
#include "bs_webview_common.h"

#if defined(__has_include) && __has_include(<WebView2.h>) && defined(_WIN32)
#define BS_WEBVIEW_WINDOWS_REAL 1
#endif

#ifndef BS_WEBVIEW_WINDOWS_REAL

#define BS_WEBVIEW_STUB_INCLUDED 1
#define BS_WEBVIEW_STUB_REASON                                                 \
    "WebView2 backend not compiled in: WebView2.h not found at build time "    \
    "(run blood/tools/build-webview-native.ps1 to vendor the pinned SDK)"
#include "bs_webview_stub.c"

#else

#ifndef COBJMACROS
#define COBJMACROS
#endif
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
/* Define the WebView2 IIDs in this TU so linking needs no uuid.lib. */
#define INITGUID
#include <windows.h>
#include <objbase.h>
#include <WebView2.h>

static BS_WEBVIEW_THREAD_LOCAL char bs_win_error[512] = "";
static char bs_win_version_cache[128] = "";

/* ------------------------- loader ------------------------- */

typedef HRESULT(STDMETHODCALLTYPE *bs_create_env_fn)(
    PCWSTR, PCWSTR, ICoreWebView2EnvironmentOptions *,
    ICoreWebView2CreateCoreWebView2EnvironmentCompletedHandler *);
typedef HRESULT(STDMETHODCALLTYPE *bs_get_version_fn)(PCWSTR, LPWSTR *);

static HMODULE bs_loader_module = NULL;
static bs_create_env_fn bs_loader_create_env = NULL;
static bs_get_version_fn bs_loader_get_version = NULL;

static wchar_t *bs_utf8_to_wide(const char *s);
static char *bs_wide_to_utf8(const wchar_t *s);

static void bs_exe_dir(wchar_t *dst, size_t cap) {
    DWORD n = GetModuleFileNameW(NULL, dst, (DWORD)cap);
    wchar_t *slash;
    if (n == 0 || n >= cap) {
        dst[0] = L'\0';
        return;
    }
    slash = wcsrchr(dst, L'\\');
    if (slash) *slash = L'\0';
    else dst[0] = L'\0';
}

static int bs_file_exists_w(const wchar_t *path) {
    DWORD attrs = GetFileAttributesW(path);
    return attrs != INVALID_FILE_ATTRIBUTES &&
           !(attrs & FILE_ATTRIBUTE_DIRECTORY);
}

static int bs_load_loader(const char *browser_executable_folder) {
    wchar_t path[MAX_PATH * 2];
    wchar_t exe_dir[MAX_PATH];
    if (bs_loader_module) return 1;
    bs_exe_dir(exe_dir, MAX_PATH);
    if (exe_dir[0]) {
        _snwprintf(path, sizeof(path) / sizeof(path[0]),
                   L"%s\\WebView2Loader.dll", exe_dir);
        bs_loader_module = LoadLibraryW(path);
    }
    if (!bs_loader_module && browser_executable_folder &&
        browser_executable_folder[0]) {
        wchar_t *folder = bs_utf8_to_wide(browser_executable_folder);
        if (folder) {
            _snwprintf(path, sizeof(path) / sizeof(path[0]),
                       L"%s\\WebView2Loader.dll", folder);
            bs_loader_module = LoadLibraryW(path);
            free(folder);
        }
    }
    if (!bs_loader_module)
        bs_loader_module = LoadLibraryW(L"WebView2Loader.dll");
    if (!bs_loader_module) {
        bsw_errorf(bs_win_error, sizeof(bs_win_error),
                   "WebView2Loader.dll not found next to the exe, in "
                   "browser_executable_folder, or on the DLL search path");
        return 0;
    }
    bs_loader_create_env = (bs_create_env_fn)GetProcAddress(
        bs_loader_module, "CreateCoreWebView2EnvironmentWithOptions");
    bs_loader_get_version = (bs_get_version_fn)GetProcAddress(
        bs_loader_module, "GetAvailableCoreWebView2BrowserVersionString");
    if (!bs_loader_create_env || !bs_loader_get_version) {
        bsw_errorf(bs_win_error, sizeof(bs_win_error),
                   "WebView2Loader.dll is missing expected exports");
        return 0;
    }
    return 1;
}

/* Resolve the browser executable folder like .NET
 * WebView2AvailabilityService.GetBrowserExecutableFolder: explicit
 * config wins; otherwise Evergreen (NULL) when installed, else the
 * bundled fixed runtime. Returns a malloc'd wide string or NULL for
 * Evergreen; *ok is 0 when no runtime was found at all. */
static wchar_t *bs_resolve_browser_folder(const bsw_config *cfg, int *ok) {
    LPWSTR version = NULL;
    HRESULT hr;
    *ok = 0;
    if (!bs_load_loader(cfg ? cfg->browser_executable_folder : NULL))
        return NULL;
    if (cfg && cfg->browser_executable_folder[0]) {
        wchar_t *folder = bs_utf8_to_wide(cfg->browser_executable_folder);
        hr = bs_loader_get_version(folder, &version);
        if (SUCCEEDED(hr) && version && version[0]) {
            char *utf8 = bs_wide_to_utf8(version);
            if (utf8) {
                bsw_copy(bs_win_version_cache, sizeof(bs_win_version_cache),
                         utf8);
                free(utf8);
            }
            *ok = 1;
        }
        if (version) CoTaskMemFree(version);
        if (!*ok) {
            bsw_errorf(bs_win_error, sizeof(bs_win_error),
                       "no WebView2 runtime in browser_executable_folder");
            free(folder);
            return NULL;
        }
        return folder;
    }
    hr = bs_loader_get_version(NULL, &version);
    if (SUCCEEDED(hr) && version && version[0]) {
        char *utf8 = bs_wide_to_utf8(version);
        if (utf8) {
            bsw_copy(bs_win_version_cache, sizeof(bs_win_version_cache), utf8);
            free(utf8);
        }
        CoTaskMemFree(version);
        *ok = 1;
        return NULL; /* Evergreen */
    }
    if (version) CoTaskMemFree(version);
    {
        wchar_t exe_dir[MAX_PATH];
        wchar_t candidate[MAX_PATH * 2];
        bs_exe_dir(exe_dir, MAX_PATH);
        if (exe_dir[0]) {
            _snwprintf(candidate, sizeof(candidate) / sizeof(candidate[0]),
                       L"%s\\WebView2Runtime\\msedgewebview2.exe", exe_dir);
            if (bs_file_exists_w(candidate)) {
                wchar_t *folder;
                _snwprintf(candidate,
                           sizeof(candidate) / sizeof(candidate[0]),
                           L"%s\\WebView2Runtime", exe_dir);
                version = NULL;
                hr = bs_loader_get_version(candidate, &version);
                if (SUCCEEDED(hr) && version && version[0]) {
                    char *utf8 = bs_wide_to_utf8(version);
                    if (utf8) {
                        bsw_copy(bs_win_version_cache,
                                 sizeof(bs_win_version_cache), utf8);
                        free(utf8);
                    }
                    *ok = 1;
                }
                if (version) CoTaskMemFree(version);
                if (*ok) {
                    folder = (wchar_t *)malloc(
                        (wcslen(candidate) + 1) * sizeof(wchar_t));
                    if (folder) wcscpy(folder, candidate);
                    return folder;
                }
            }
        }
    }
    bsw_errorf(bs_win_error, sizeof(bs_win_error),
               "no WebView2 runtime installed and no bundled "
               "WebView2Runtime folder next to the exe");
    return NULL;
}

/* ------------------------- string helpers ------------------------- */

static wchar_t *bs_utf8_to_wide(const char *s) {
    int n;
    wchar_t *out;
    if (!s) s = "";
    n = MultiByteToWideChar(CP_UTF8, 0, s, -1, NULL, 0);
    if (n <= 0) return NULL;
    out = (wchar_t *)malloc((size_t)n * sizeof(wchar_t));
    if (!out) return NULL;
    MultiByteToWideChar(CP_UTF8, 0, s, -1, out, n);
    return out;
}

static char *bs_wide_to_utf8(const wchar_t *s) {
    int n;
    char *out;
    if (!s) return NULL;
    n = WideCharToMultiByte(CP_UTF8, 0, s, -1, NULL, 0, NULL, NULL);
    if (n <= 0) return NULL;
    out = (char *)malloc((size_t)n);
    if (!out) return NULL;
    WideCharToMultiByte(CP_UTF8, 0, s, -1, out, n, NULL, NULL);
    return out;
}

static void bs_mkdir_recursive_w(wchar_t *path) {
    wchar_t *p;
    if (!path || !path[0]) return;
    for (p = path + 1; *p; p++) {
        if (*p == L'\\' || *p == L'/') {
            *p = L'\0';
            CreateDirectoryW(path, NULL);
            *p = L'\\';
        }
    }
    CreateDirectoryW(path, NULL);
}

static void bs_mkdir_utf8(const char *path) {
    wchar_t *wide = bs_utf8_to_wide(path);
    if (wide) {
        bs_mkdir_recursive_w(wide);
        free(wide);
    }
}

/* ------------------------- instance ------------------------- */

enum bs_win_state { BS_WIN_CREATING = 0, BS_WIN_READY = 1, BS_WIN_FAILED = 2 };

typedef struct bs_win_inst {
    uint64_t handle;
    bsw_config cfg;
    bs_webview_event_cb cb;
    uint64_t user_data;
    HWND hwnd;
    ICoreWebView2Environment *env;
    ICoreWebView2Controller *controller;
    ICoreWebView2 *core;
    ICoreWebView2_4 *core4;   /* DownloadStarting */
    ICoreWebView2_18 *core18; /* LaunchingExternalUriScheme */
    int state;
    int refs;
    int dead;
    int fixed_active;
    char fixed_current[2048];
    int low_memory;
    char last_nxm_manual[2048];
    ULONGLONG last_nxm_tick;
    EventRegistrationToken tok_nav_starting, tok_nav_completed, tok_source,
        tok_title, tok_new_window, tok_web_message, tok_permission,
        tok_process_failed, tok_resource, tok_download, tok_external;
    int has_tok_resource, has_tok_download, has_tok_external;
    struct bs_win_inst *next;
} bs_win_inst;

static bs_win_inst *bs_win_list = NULL;
static uint64_t bs_win_next_handle = 1;

static void bs_win_ref(bs_win_inst *inst) { inst->refs++; }
static void bs_win_unref(bs_win_inst *inst) {
    if (--inst->refs <= 0) free(inst);
}

static bs_win_inst *bs_win_find(uint64_t handle) {
    bs_win_inst *inst;
    for (inst = bs_win_list; inst; inst = inst->next)
        if (inst->handle == handle && !inst->dead) return inst;
    return NULL;
}

static void bs_win_emit(bs_win_inst *inst, bsw_event *ev) {
    if (!inst->dead) bsw_emit(inst->cb, inst->user_data, ev);
}

static void bs_win_navigate_raw(bs_win_inst *inst, const char *url_utf8) {
    wchar_t *wide = bs_utf8_to_wide(url_utf8);
    if (wide && inst->core) ICoreWebView2_Navigate(inst->core, wide);
    free(wide);
}

/* Emit nxm_captured (never the token) and, on the nexus surface,
 * navigate to the manual download page like .NET. NavigationStarting
 * and LaunchingExternalUriScheme can both fire for one click, so an
 * identical capture inside one second is de-duplicated. */
static void bs_win_capture_nxm(bs_win_inst *inst,
                               const bsw_policy_result *res) {
    ULONGLONG now = GetTickCount64();
    bsw_event ev;
    if (res->manual_url[0] &&
        strcmp(inst->last_nxm_manual, res->manual_url) == 0 &&
        now - inst->last_nxm_tick < 1000)
        return;
    bsw_copy(inst->last_nxm_manual, sizeof(inst->last_nxm_manual),
             res->manual_url);
    inst->last_nxm_tick = now;
    bsw_event_init(&ev, "nxm_captured", inst->handle);
    ev.game_domain = res->game_domain[0] ? res->game_domain : NULL;
    ev.mod_id = res->mod_id[0] ? res->mod_id : NULL;
    ev.file_id = res->file_id[0] ? res->file_id : NULL;
    ev.manual_url = res->manual_url[0] ? res->manual_url : NULL;
    bs_win_emit(inst, &ev);
    if (strcmp(inst->cfg.surface, "nexus") == 0 && res->manual_url[0])
        bs_win_navigate_raw(inst, res->manual_url);
}

static void bs_win_external_scheme(bs_win_inst *inst,
                                   const bsw_policy_result *res) {
    bsw_event ev;
    bsw_event_init(&ev, "external_scheme", inst->handle);
    ev.scheme = res->scheme;
    bs_win_emit(inst, &ev);
}

/* Host-initiated navigation; mirrors the Linux backend semantics. */
static int bs_win_navigate_internal(bs_win_inst *inst, const char *url) {
    bsw_policy_result res;
    if (!url || !url[0]) {
        bsw_errorf(bs_win_error, sizeof(bs_win_error), "empty url");
        return BS_WEBVIEW_INVALID;
    }
    if (inst->state == BS_WIN_CREATING) return BS_WEBVIEW_NOT_READY;
    if (inst->state == BS_WIN_FAILED) return BS_WEBVIEW_RUNTIME;
    if (strcmp(inst->cfg.surface, "mod_page") == 0) {
        inst->fixed_active = 0;
        bsw_copy(inst->fixed_current, sizeof(inst->fixed_current), url);
    }
    bsw_policy_decide(&inst->cfg, url, inst->fixed_active,
                      inst->fixed_current, &res);
    switch (res.decision) {
    case BSW_ALLOW:
        bs_win_navigate_raw(inst, url);
        return BS_WEBVIEW_OK;
    case BSW_REWRITE:
        bs_win_navigate_raw(inst, res.manual_url);
        return BS_WEBVIEW_OK;
    case BSW_CAPTURE_NXM:
        bs_win_capture_nxm(inst, &res);
        return BS_WEBVIEW_OK;
    case BSW_EXTERNAL:
        bs_win_external_scheme(inst, &res);
        bsw_errorf(bs_win_error, sizeof(bs_win_error),
                   "external scheme blocked: %s", res.scheme);
        return BS_WEBVIEW_INVALID;
    default:
        bsw_errorf(bs_win_error, sizeof(bs_win_error),
                   "navigation blocked by %s policy", inst->cfg.surface);
        return BS_WEBVIEW_INVALID;
    }
}

/* ------------------------- generic COM handler ------------------------- */

/* One allocation per handler: vtable pointer first (COM layout), then
 * bookkeeping. The handler holds a ref on the instance so async
 * completions after destroy see dead=1 instead of freed memory. */
typedef struct bs_win_handler {
    const void *vtable;
    LONG refs;
    const IID *iid;
    bs_win_inst *inst;
    void *extra;
    unsigned long long request_id;
    int has_request_id;
    char name[256];
} bs_win_handler;

static HRESULT STDMETHODCALLTYPE bs_handler_qi(void *This, REFIID riid,
                                               void **ppv) {
    bs_win_handler *h = (bs_win_handler *)This;
    if (!ppv) return E_POINTER;
    *ppv = NULL;
    if (IsEqualIID(riid, &IID_IUnknown) || IsEqualIID(riid, h->iid)) {
        *ppv = This;
        InterlockedIncrement(&h->refs);
        return S_OK;
    }
    return E_NOINTERFACE;
}

static ULONG STDMETHODCALLTYPE bs_handler_addref(void *This) {
    bs_win_handler *h = (bs_win_handler *)This;
    return (ULONG)InterlockedIncrement(&h->refs);
}

static ULONG STDMETHODCALLTYPE bs_handler_release(void *This) {
    bs_win_handler *h = (bs_win_handler *)This;
    LONG refs = InterlockedDecrement(&h->refs);
    if (refs == 0) {
        bs_win_unref(h->inst);
        free(h);
    }
    return (ULONG)refs;
}

#define BS_HANDLER_VTABLE(Name, InvokeFn)                                      \
    static const Name##Vtbl bs_vtbl_##Name = {                                 \
        (HRESULT(STDMETHODCALLTYPE *)(Name *, REFIID, void **))bs_handler_qi,  \
        (ULONG(STDMETHODCALLTYPE *)(Name *))bs_handler_addref,                 \
        (ULONG(STDMETHODCALLTYPE *)(Name *))bs_handler_release,                \
        InvokeFn}

static bs_win_handler *bs_handler_new(const void *vtable, const IID *iid,
                                      bs_win_inst *inst) {
    bs_win_handler *h = (bs_win_handler *)calloc(1, sizeof(*h));
    if (!h) return NULL;
    h->vtable = vtable;
    h->refs = 1;
    h->iid = iid;
    h->inst = inst;
    bs_win_ref(inst);
    return h;
}

/* ------------------------- environment options ------------------------- */

typedef struct bs_env_options {
    const ICoreWebView2EnvironmentOptionsVtbl *vtable;
    LONG refs;
    wchar_t *args;
    wchar_t *language;
} bs_env_options;

static wchar_t *bs_co_task_dup(const wchar_t *s) {
    size_t n = (s ? wcslen(s) : 0) + 1;
    wchar_t *out = (wchar_t *)CoTaskMemAlloc(n * sizeof(wchar_t));
    if (out) wcscpy(out, s ? s : L"");
    return out;
}

static HRESULT STDMETHODCALLTYPE bs_options_qi(
    ICoreWebView2EnvironmentOptions *This, REFIID riid, void **ppv) {
    if (!ppv) return E_POINTER;
    *ppv = NULL;
    if (IsEqualIID(riid, &IID_IUnknown) ||
        IsEqualIID(riid, &IID_ICoreWebView2EnvironmentOptions)) {
        *ppv = This;
        InterlockedIncrement(&((bs_env_options *)This)->refs);
        return S_OK;
    }
    return E_NOINTERFACE;
}
static ULONG STDMETHODCALLTYPE bs_options_addref(
    ICoreWebView2EnvironmentOptions *This) {
    return (ULONG)InterlockedIncrement(&((bs_env_options *)This)->refs);
}
static ULONG STDMETHODCALLTYPE bs_options_release(
    ICoreWebView2EnvironmentOptions *This) {
    bs_env_options *o = (bs_env_options *)This;
    LONG refs = InterlockedDecrement(&o->refs);
    if (refs == 0) {
        free(o->args);
        free(o->language);
        free(o);
    }
    return (ULONG)refs;
}
static HRESULT STDMETHODCALLTYPE bs_options_get_args(
    ICoreWebView2EnvironmentOptions *This, LPWSTR *value) {
    if (!value) return E_POINTER;
    *value = bs_co_task_dup(((bs_env_options *)This)->args);
    return *value ? S_OK : E_OUTOFMEMORY;
}
static HRESULT STDMETHODCALLTYPE bs_options_put_args(
    ICoreWebView2EnvironmentOptions *This, LPCWSTR value) {
    bs_env_options *o = (bs_env_options *)This;
    free(o->args);
    o->args = NULL;
    if (value) {
        o->args = (wchar_t *)malloc((wcslen(value) + 1) * sizeof(wchar_t));
        if (o->args) wcscpy(o->args, value);
    }
    return S_OK;
}
static HRESULT STDMETHODCALLTYPE bs_options_get_language(
    ICoreWebView2EnvironmentOptions *This, LPWSTR *value) {
    if (!value) return E_POINTER;
    *value = bs_co_task_dup(((bs_env_options *)This)->language);
    return *value ? S_OK : E_OUTOFMEMORY;
}
static HRESULT STDMETHODCALLTYPE bs_options_put_language(
    ICoreWebView2EnvironmentOptions *This, LPCWSTR value) {
    bs_env_options *o = (bs_env_options *)This;
    free(o->language);
    o->language = NULL;
    if (value) {
        o->language =
            (wchar_t *)malloc((wcslen(value) + 1) * sizeof(wchar_t));
        if (o->language) wcscpy(o->language, value);
    }
    return S_OK;
}
static HRESULT STDMETHODCALLTYPE bs_options_get_target(
    ICoreWebView2EnvironmentOptions *This, LPWSTR *value) {
    (void)This;
    if (!value) return E_POINTER;
    *value = bs_co_task_dup(L"");
    return *value ? S_OK : E_OUTOFMEMORY;
}
static HRESULT STDMETHODCALLTYPE bs_options_put_target(
    ICoreWebView2EnvironmentOptions *This, LPCWSTR value) {
    (void)This;
    (void)value;
    return S_OK;
}
static HRESULT STDMETHODCALLTYPE bs_options_get_sso(
    ICoreWebView2EnvironmentOptions *This, BOOL *allow) {
    (void)This;
    if (!allow) return E_POINTER;
    *allow = FALSE;
    return S_OK;
}
static HRESULT STDMETHODCALLTYPE bs_options_put_sso(
    ICoreWebView2EnvironmentOptions *This, BOOL allow) {
    (void)This;
    (void)allow;
    return S_OK;
}

static const ICoreWebView2EnvironmentOptionsVtbl bs_options_vtbl = {
    bs_options_qi,        bs_options_addref,   bs_options_release,
    bs_options_get_args,  bs_options_put_args, bs_options_get_language,
    bs_options_put_language, bs_options_get_target, bs_options_put_target,
    bs_options_get_sso,   bs_options_put_sso};

/* ------------------------- downloads ------------------------- */

typedef struct bs_win_download {
    bs_win_inst *inst;
    ICoreWebView2DownloadOperation *op;
    EventRegistrationToken tok_bytes, tok_state;
    char path[4096];
    LONG refs;
} bs_win_download;

static void bs_download_unref(bs_win_download *dl) {
    if (InterlockedDecrement(&dl->refs) == 0) {
        if (dl->op) ICoreWebView2DownloadOperation_Release(dl->op);
        bs_win_unref(dl->inst);
        free(dl);
    }
}

static HRESULT STDMETHODCALLTYPE bs_download_bytes_invoke(
    ICoreWebView2BytesReceivedChangedEventHandler *This,
    ICoreWebView2DownloadOperation *sender, IUnknown *args) {
    bs_win_handler *h = (bs_win_handler *)This;
    bs_win_download *dl = (bs_win_download *)h->extra;
    INT64 received = 0, total = -1;
    bsw_event ev;
    (void)args;
    ICoreWebView2DownloadOperation_get_BytesReceived(sender, &received);
    ICoreWebView2DownloadOperation_get_TotalBytesToReceive(sender, &total);
    bsw_event_init(&ev, "download_progress", dl->inst->handle);
    ev.path = dl->path[0] ? dl->path : NULL;
    ev.has_bytes = 1;
    ev.bytes_received = (long long)received;
    if (total > 0) {
        ev.has_total = 1;
        ev.total_bytes = (long long)total;
    }
    bs_win_emit(dl->inst, &ev);
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE bs_download_state_invoke(
    ICoreWebView2StateChangedEventHandler *This,
    ICoreWebView2DownloadOperation *sender, IUnknown *args) {
    bs_win_handler *h = (bs_win_handler *)This;
    bs_win_download *dl = (bs_win_download *)h->extra;
    COREWEBVIEW2_DOWNLOAD_STATE state;
    (void)args;
    if (FAILED(ICoreWebView2DownloadOperation_get_State(sender, &state)))
        return S_OK;
    if (state == COREWEBVIEW2_DOWNLOAD_STATE_IN_PROGRESS) return S_OK;
    {
        bsw_event ev;
        INT64 received = 0;
        ICoreWebView2DownloadOperation_get_BytesReceived(sender, &received);
        if (state == COREWEBVIEW2_DOWNLOAD_STATE_COMPLETED) {
            bsw_event_init(&ev, "download_completed", dl->inst->handle);
            ev.success = 1;
        } else {
            COREWEBVIEW2_DOWNLOAD_INTERRUPT_REASON reason;
            bsw_event_init(&ev, "download_interrupted", dl->inst->handle);
            ev.success = 0;
            if (SUCCEEDED(ICoreWebView2DownloadOperation_get_InterruptReason(
                    sender, &reason))) {
                ev.has_code = 1;
                ev.code = (long long)reason;
            }
        }
        ev.path = dl->path[0] ? dl->path : NULL;
        ev.has_bytes = 1;
        ev.bytes_received = (long long)received;
        bs_win_emit(dl->inst, &ev);
    }
    /* Break the op -> handler -> ctx -> op cycle. Removing our own
     * handler mid-Invoke is safe: WebView2 holds a ref for the call. */
    ICoreWebView2DownloadOperation_remove_BytesReceivedChanged(
        sender, dl->tok_bytes);
    ICoreWebView2DownloadOperation_remove_StateChanged(sender, dl->tok_state);
    return S_OK;
}

BS_HANDLER_VTABLE(ICoreWebView2BytesReceivedChangedEventHandler,
                  bs_download_bytes_invoke);
BS_HANDLER_VTABLE(ICoreWebView2StateChangedEventHandler,
                  bs_download_state_invoke);

/* Handler release must also drop the download ctx ref; wrap by using
 * a dedicated release through extra bookkeeping: the generic release
 * frees the handler only, so download handlers get their own vtable
 * release that unrefs the ctx first. */
static ULONG STDMETHODCALLTYPE bs_download_handler_release(void *This) {
    bs_win_handler *h = (bs_win_handler *)This;
    bs_win_download *dl = (bs_win_download *)h->extra;
    ULONG refs = bs_handler_release(This);
    if (refs == 0 && dl) bs_download_unref(dl);
    return refs;
}

/* ------------------------- event handlers ------------------------- */

static HRESULT STDMETHODCALLTYPE bs_nav_starting_invoke(
    ICoreWebView2NavigationStartingEventHandler *This,
    ICoreWebView2 *sender, ICoreWebView2NavigationStartingEventArgs *args) {
    bs_win_handler *h = (bs_win_handler *)This;
    bs_win_inst *inst = h->inst;
    LPWSTR uri_w = NULL;
    char *uri;
    bsw_policy_result res;
    bsw_event ev;
    (void)sender;
    if (FAILED(ICoreWebView2NavigationStartingEventArgs_get_Uri(args, &uri_w)) ||
        !uri_w)
        return S_OK;
    uri = bs_wide_to_utf8(uri_w);
    CoTaskMemFree(uri_w);
    if (!uri) return S_OK;
    bsw_policy_decide(&inst->cfg, uri, inst->fixed_active,
                      inst->fixed_current, &res);
    switch (res.decision) {
    case BSW_ALLOW:
        bsw_event_init(&ev, "navigation_starting", inst->handle);
        ev.url = uri;
        bs_win_emit(inst, &ev);
        break;
    case BSW_BLOCK:
        ICoreWebView2NavigationStartingEventArgs_put_Cancel(args, TRUE);
        bsw_event_init(&ev, "navigation_starting", inst->handle);
        ev.url = uri;
        ev.success = 0;
        ev.message = "navigation blocked by surface policy";
        bs_win_emit(inst, &ev);
        break;
    case BSW_REWRITE:
        ICoreWebView2NavigationStartingEventArgs_put_Cancel(args, TRUE);
        bs_win_navigate_raw(inst, res.manual_url);
        break;
    case BSW_CAPTURE_NXM:
        ICoreWebView2NavigationStartingEventArgs_put_Cancel(args, TRUE);
        bs_win_capture_nxm(inst, &res);
        break;
    default: /* BSW_EXTERNAL */
        ICoreWebView2NavigationStartingEventArgs_put_Cancel(args, TRUE);
        bs_win_external_scheme(inst, &res);
        break;
    }
    free(uri);
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE bs_nav_completed_invoke(
    ICoreWebView2NavigationCompletedEventHandler *This, ICoreWebView2 *sender,
    ICoreWebView2NavigationCompletedEventArgs *args) {
    bs_win_handler *h = (bs_win_handler *)This;
    bs_win_inst *inst = h->inst;
    BOOL success = FALSE;
    COREWEBVIEW2_WEB_ERROR_STATUS status = COREWEBVIEW2_WEB_ERROR_STATUS_UNKNOWN;
    LPWSTR source_w = NULL;
    char *source = NULL;
    bsw_event ev;
    ICoreWebView2NavigationCompletedEventArgs_get_IsSuccess(args, &success);
    ICoreWebView2NavigationCompletedEventArgs_get_WebErrorStatus(args,
                                                                  &status);
    if (SUCCEEDED(ICoreWebView2_get_Source(sender, &source_w)) && source_w) {
        source = bs_wide_to_utf8(source_w);
        CoTaskMemFree(source_w);
    }
    if (success && strcmp(inst->cfg.surface, "mod_page") == 0 &&
        !inst->fixed_active && source &&
        (bsw_starts_with_i(source, "http://") ||
         bsw_starts_with_i(source, "https://"))) {
        bsw_copy(inst->fixed_current, sizeof(inst->fixed_current), source);
        inst->fixed_active = 1;
    }
    bsw_event_init(&ev, "navigation_completed", inst->handle);
    ev.url = source;
    ev.success = success ? 1 : 0;
    if (!success) {
        ev.has_code = 1;
        ev.code = (long long)status;
    }
    bs_win_emit(inst, &ev);
    if (success && strcmp(inst->cfg.surface, "nexus") == 0 && source &&
        bsw_contains_i(source, "tab=files") &&
        bsw_contains_i(source, "file_id=")) {
        /* .NET auto-clicks the slow-download button here. */
        wchar_t *script_w = bs_utf8_to_wide(
            inst->cfg.slow_download_script[0]
                ? inst->cfg.slow_download_script
                : bsw_slow_download_js);
        if (script_w) {
            bs_win_handler *fire = bs_handler_new(
                &bs_vtbl_ICoreWebView2ExecuteScriptCompletedHandler,
                &IID_ICoreWebView2ExecuteScriptCompletedHandler, inst);
            if (fire) {
                fire->extra = (void *)(uintptr_t)1;
                ICoreWebView2_ExecuteScript(
                    sender, script_w,
                    (ICoreWebView2ExecuteScriptCompletedHandler *)fire);
                bs_handler_release(fire);
            }
            free(script_w);
        }
    }
    free(source);
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE bs_source_changed_invoke(
    ICoreWebView2SourceChangedEventHandler *This, ICoreWebView2 *sender,
    ICoreWebView2SourceChangedEventArgs *args) {
    bs_win_handler *h = (bs_win_handler *)This;
    LPWSTR source_w = NULL;
    char *source = NULL;
    bsw_event ev;
    (void)args;
    if (SUCCEEDED(ICoreWebView2_get_Source(sender, &source_w)) && source_w) {
        source = bs_wide_to_utf8(source_w);
        CoTaskMemFree(source_w);
    }
    bsw_event_init(&ev, "source_changed", h->inst->handle);
    ev.url = source;
    bs_win_emit(h->inst, &ev);
    free(source);
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE bs_title_changed_invoke(
    ICoreWebView2DocumentTitleChangedEventHandler *This,
    ICoreWebView2 *sender, IUnknown *args) {
    bs_win_handler *h = (bs_win_handler *)This;
    LPWSTR title_w = NULL, source_w = NULL;
    char *title = NULL, *source = NULL;
    bsw_event ev;
    (void)args;
    if (SUCCEEDED(ICoreWebView2_get_DocumentTitle(sender, &title_w)) &&
        title_w) {
        title = bs_wide_to_utf8(title_w);
        CoTaskMemFree(title_w);
    }
    if (SUCCEEDED(ICoreWebView2_get_Source(sender, &source_w)) && source_w) {
        source = bs_wide_to_utf8(source_w);
        CoTaskMemFree(source_w);
    }
    bsw_event_init(&ev, "title_changed", h->inst->handle);
    ev.title = title;
    ev.url = source;
    bs_win_emit(h->inst, &ev);
    free(title);
    free(source);
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE bs_new_window_invoke(
    ICoreWebView2NewWindowRequestedEventHandler *This, ICoreWebView2 *sender,
    ICoreWebView2NewWindowRequestedEventArgs *args) {
    bs_win_handler *h = (bs_win_handler *)This;
    bs_win_inst *inst = h->inst;
    LPWSTR uri_w = NULL;
    char *uri;
    bsw_policy_result res;
    bsw_event ev;
    (void)sender;
    /* Always handled: same panel or nothing, like every .NET panel. */
    ICoreWebView2NewWindowRequestedEventArgs_put_Handled(args, TRUE);
    if (FAILED(ICoreWebView2NewWindowRequestedEventArgs_get_Uri(args, &uri_w)) ||
        !uri_w)
        return S_OK;
    uri = bs_wide_to_utf8(uri_w);
    CoTaskMemFree(uri_w);
    if (!uri) return S_OK;
    bsw_policy_decide(&inst->cfg, uri, inst->fixed_active,
                      inst->fixed_current, &res);
    bsw_event_init(&ev, "new_window_requested", inst->handle);
    if (res.decision == BSW_ALLOW || res.decision == BSW_REWRITE ||
        res.decision == BSW_BLOCK)
        ev.url = uri; /* nxm/external URLs may carry tokens: not echoed */
    bs_win_emit(inst, &ev);
    switch (res.decision) {
    case BSW_ALLOW:
        bs_win_navigate_raw(inst, uri);
        break;
    case BSW_REWRITE:
        bs_win_navigate_raw(inst, res.manual_url);
        break;
    case BSW_CAPTURE_NXM:
        bs_win_capture_nxm(inst, &res);
        break;
    case BSW_EXTERNAL:
        bs_win_external_scheme(inst, &res);
        break;
    default:
        break;
    }
    free(uri);
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE bs_web_message_invoke(
    ICoreWebView2WebMessageReceivedEventHandler *This, ICoreWebView2 *sender,
    ICoreWebView2WebMessageReceivedEventArgs *args) {
    bs_win_handler *h = (bs_win_handler *)This;
    LPWSTR json_w = NULL, source_w = NULL;
    char *json = NULL, *source = NULL;
    bsw_event ev;
    (void)sender;
    if (SUCCEEDED(ICoreWebView2WebMessageReceivedEventArgs_get_WebMessageAsJson(
            args, &json_w)) &&
        json_w) {
        json = bs_wide_to_utf8(json_w);
        CoTaskMemFree(json_w);
    }
    if (SUCCEEDED(ICoreWebView2WebMessageReceivedEventArgs_get_Source(
            args, &source_w)) &&
        source_w) {
        source = bs_wide_to_utf8(source_w);
        CoTaskMemFree(source_w);
    }
    if (json && json[0] == '"') {
        /* Bridge postMessage(string) arrives as a JSON string literal;
         * unwrap one level so event.json holds the payload text. */
        char *inner = (char *)malloc(strlen(json) + 1);
        if (inner && bsw_json_parse_string(json, inner, strlen(json) + 1)) {
            free(json);
            json = inner;
        } else {
            free(inner);
        }
    }
    bsw_event_init(&ev, "web_message", h->inst->handle);
    ev.url = source;
    ev.json_raw = json ? json : "null";
    bs_win_emit(h->inst, &ev);
    free(json);
    free(source);
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE bs_permission_invoke(
    ICoreWebView2PermissionRequestedEventHandler *This, ICoreWebView2 *sender,
    ICoreWebView2PermissionRequestedEventArgs *args) {
    (void)This;
    (void)sender;
    ICoreWebView2PermissionRequestedEventArgs_put_State(
        args, COREWEBVIEW2_PERMISSION_STATE_DENY);
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE bs_process_failed_invoke(
    ICoreWebView2ProcessFailedEventHandler *This, ICoreWebView2 *sender,
    ICoreWebView2ProcessFailedEventArgs *args) {
    bs_win_handler *h = (bs_win_handler *)This;
    COREWEBVIEW2_PROCESS_FAILED_KIND kind;
    bsw_event ev;
    (void)sender;
    bsw_event_init(&ev, "process_failed", h->inst->handle);
    ev.success = 0;
    if (SUCCEEDED(
            ICoreWebView2ProcessFailedEventArgs_get_ProcessFailedKind(
                args, &kind))) {
        ev.has_code = 1;
        ev.code = (long long)kind;
    }
    bs_win_emit(h->inst, &ev);
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE bs_external_scheme_invoke(
    ICoreWebView2LaunchingExternalUriSchemeEventHandler *This,
    ICoreWebView2 *sender,
    ICoreWebView2LaunchingExternalUriSchemeEventArgs *args) {
    bs_win_handler *h = (bs_win_handler *)This;
    bs_win_inst *inst = h->inst;
    LPWSTR uri_w = NULL;
    char *uri;
    bsw_policy_result res;
    (void)sender;
    ICoreWebView2LaunchingExternalUriSchemeEventArgs_put_Cancel(args, TRUE);
    if (FAILED(ICoreWebView2LaunchingExternalUriSchemeEventArgs_get_Uri(
            args, &uri_w)) ||
        !uri_w)
        return S_OK;
    uri = bs_wide_to_utf8(uri_w);
    CoTaskMemFree(uri_w);
    if (!uri) return S_OK;
    bsw_policy_decide(&inst->cfg, uri, inst->fixed_active,
                      inst->fixed_current, &res);
    if (res.decision == BSW_CAPTURE_NXM)
        bs_win_capture_nxm(inst, &res);
    else
        bs_win_external_scheme(inst, &res);
    free(uri);
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE bs_resource_requested_invoke(
    ICoreWebView2WebResourceRequestedEventHandler *This,
    ICoreWebView2 *sender, ICoreWebView2WebResourceRequestedEventArgs *args) {
    bs_win_handler *h = (bs_win_handler *)This;
    ICoreWebView2WebResourceResponse *response = NULL;
    (void)sender;
    /* Filters were registered for tracker patterns only (.NET: 204). */
    if (h->inst->env &&
        SUCCEEDED(ICoreWebView2Environment_CreateWebResourceResponse(
            h->inst->env, NULL, 204, L"Blocked", L"", &response)) &&
        response) {
        ICoreWebView2WebResourceRequestedEventArgs_put_Response(args,
                                                                response);
        ICoreWebView2WebResourceResponse_Release(response);
    }
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE bs_download_starting_invoke(
    ICoreWebView2DownloadStartingEventHandler *This, ICoreWebView2 *sender,
    ICoreWebView2DownloadStartingEventArgs *args) {
    bs_win_handler *h = (bs_win_handler *)This;
    bs_win_inst *inst = h->inst;
    ICoreWebView2DownloadOperation *op = NULL;
    LPWSTR result_w = NULL, uri_w = NULL;
    char *suggested = NULL, *uri = NULL;
    char name[256];
    bsw_event ev;
    (void)sender;
    ICoreWebView2DownloadStartingEventArgs_get_DownloadOperation(args, &op);
    if (SUCCEEDED(ICoreWebView2DownloadStartingEventArgs_get_ResultFilePath(
            args, &result_w)) &&
        result_w) {
        suggested = bs_wide_to_utf8(result_w);
        CoTaskMemFree(result_w);
    }
    if (op && SUCCEEDED(ICoreWebView2DownloadOperation_get_Uri(op, &uri_w)) &&
        uri_w) {
        uri = bs_wide_to_utf8(uri_w);
        CoTaskMemFree(uri_w);
    }
    bsw_safe_filename(suggested, name, sizeof(name));

    bsw_event_init(&ev, "download_started", inst->handle);
    ev.url = uri;
    ev.title = name;

    if (strcmp(inst->cfg.download_mode, "block") == 0) {
        ICoreWebView2DownloadStartingEventArgs_put_Cancel(args, TRUE);
        ICoreWebView2DownloadStartingEventArgs_put_Handled(args, TRUE);
        ev.success = 0;
        ev.message = "download blocked by surface policy";
        bs_win_emit(inst, &ev);
        bsw_event_init(&ev, "download_interrupted", inst->handle);
        ev.success = 0;
        ev.message = "download blocked by surface policy";
        bs_win_emit(inst, &ev);
        if (op) ICoreWebView2DownloadOperation_Release(op);
        free(suggested);
        free(uri);
        return S_OK;
    }

    {
        bs_win_download *dl =
            (bs_win_download *)calloc(1, sizeof(*dl));
        bs_win_handler *bytes_h, *state_h;
        if (!dl) {
            if (op) ICoreWebView2DownloadOperation_Release(op);
            free(suggested);
            free(uri);
            return S_OK;
        }
        dl->inst = inst;
        bs_win_ref(inst);
        dl->op = op; /* takes ownership of the args ref */
        dl->refs = 1; /* the two handlers below each add one */

        if (strcmp(inst->cfg.download_mode, "handle") == 0) {
            const char *dir = inst->cfg.download_dir[0]
                                  ? inst->cfg.download_dir
                                  : inst->cfg.profile_dir;
            char stem[256], ext[64];
            const char *dot = strrchr(name, '.');
            int i;
            ICoreWebView2DownloadStartingEventArgs_put_Handled(args, TRUE);
            bs_mkdir_utf8(dir);
            if (dot && dot != name) {
                size_t sl = (size_t)(dot - name);
                if (sl + 1 > sizeof(stem)) sl = sizeof(stem) - 1;
                memcpy(stem, name, sl);
                stem[sl] = '\0';
                bsw_copy(ext, sizeof(ext), dot);
            } else {
                bsw_copy(stem, sizeof(stem), name);
                ext[0] = '\0';
            }
            for (i = 0; i < 1000; i++) {
                wchar_t *wide;
                if (i == 0)
                    snprintf(dl->path, sizeof(dl->path), "%s\\%s%s", dir, stem,
                             ext);
                else
                    snprintf(dl->path, sizeof(dl->path), "%s\\%s-%d%s", dir,
                             stem, i, ext);
                wide = bs_utf8_to_wide(dl->path);
                if (wide && !bs_file_exists_w(wide)) {
                    ICoreWebView2DownloadStartingEventArgs_put_ResultFilePath(
                        args, wide);
                    free(wide);
                    break;
                }
                free(wide);
            }
        } else {
            /* "default": Edge download UI, events still reported. */
            ICoreWebView2DownloadStartingEventArgs_put_Handled(args, FALSE);
            if (suggested)
                bsw_copy(dl->path, sizeof(dl->path), suggested);
        }
        ev.path = dl->path[0] ? dl->path : NULL;
        bs_win_emit(inst, &ev);

        if (op) {
            bytes_h = bs_handler_new(
                &bs_vtbl_ICoreWebView2BytesReceivedChangedEventHandler,
                &IID_ICoreWebView2BytesReceivedChangedEventHandler, inst);
            state_h = bs_handler_new(
                &bs_vtbl_ICoreWebView2StateChangedEventHandler,
                &IID_ICoreWebView2StateChangedEventHandler, inst);
            if (bytes_h && state_h) {
                /* Swap in the ctx-aware release. */
                static ICoreWebView2BytesReceivedChangedEventHandlerVtbl
                    bytes_vtbl;
                static ICoreWebView2StateChangedEventHandlerVtbl state_vtbl;
                static int vtbl_ready = 0;
                if (!vtbl_ready) {
                    bytes_vtbl =
                        bs_vtbl_ICoreWebView2BytesReceivedChangedEventHandler;
                    bytes_vtbl.Release =
                        (ULONG(STDMETHODCALLTYPE *)(
                            ICoreWebView2BytesReceivedChangedEventHandler *))
                            bs_download_handler_release;
                    state_vtbl =
                        bs_vtbl_ICoreWebView2StateChangedEventHandler;
                    state_vtbl.Release =
                        (ULONG(STDMETHODCALLTYPE *)(
                            ICoreWebView2StateChangedEventHandler *))
                            bs_download_handler_release;
                    vtbl_ready = 1;
                }
                bytes_h->vtable = &bytes_vtbl;
                state_h->vtable = &state_vtbl;
                bytes_h->extra = dl;
                state_h->extra = dl;
                InterlockedIncrement(&dl->refs);
                InterlockedIncrement(&dl->refs);
                ICoreWebView2DownloadOperation_add_BytesReceivedChanged(
                    op,
                    (ICoreWebView2BytesReceivedChangedEventHandler *)bytes_h,
                    &dl->tok_bytes);
                ICoreWebView2DownloadOperation_add_StateChanged(
                    op, (ICoreWebView2StateChangedEventHandler *)state_h,
                    &dl->tok_state);
            }
            if (bytes_h) bs_handler_release(bytes_h);
            if (state_h) bs_handler_release(state_h);
        }
        bs_download_unref(dl); /* drop the creator ref */
    }
    free(suggested);
    free(uri);
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE bs_script_done_invoke(
    ICoreWebView2ExecuteScriptCompletedHandler *This, HRESULT error_code,
    LPCWSTR result_json) {
    bs_win_handler *h = (bs_win_handler *)This;
    char *json;
    if (h->extra == (void *)(uintptr_t)1) return S_OK; /* fire-and-forget */
    json = result_json ? bs_wide_to_utf8(result_json) : NULL;
    bsw_event ev;
    bsw_event_init(&ev, "script_result", h->inst->handle);
    ev.request_id = h->request_id;
    ev.has_request_id = h->has_request_id;
    ev.success = SUCCEEDED(error_code) ? 1 : 0;
    if (FAILED(error_code)) {
        ev.has_code = 1;
        ev.code = (long long)error_code;
    }
    ev.json_raw = json ? json : "null";
    bs_win_emit(h->inst, &ev);
    free(json);
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE bs_add_script_done_invoke(
    ICoreWebView2AddScriptToExecuteOnDocumentCreatedCompletedHandler *This,
    HRESULT error_code, LPCWSTR id) {
    (void)This;
    (void)error_code;
    (void)id;
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE bs_get_cookies_done_invoke(
    ICoreWebView2GetCookiesCompletedHandler *This, HRESULT error_code,
    ICoreWebView2CookieList *list) {
    bs_win_handler *h = (bs_win_handler *)This;
    int present = 0;
    UINT32 count = 0, i;
    bsw_event ev;
    if (SUCCEEDED(error_code) && list &&
        SUCCEEDED(ICoreWebView2CookieList_get_Count(list, &count))) {
        for (i = 0; i < count && !present; i++) {
            ICoreWebView2Cookie *cookie = NULL;
            if (SUCCEEDED(ICoreWebView2CookieList_GetValueAtIndex(list, i,
                                                                  &cookie)) &&
                cookie) {
                LPWSTR name_w = NULL;
                if (SUCCEEDED(
                        ICoreWebView2Cookie_get_Name(cookie, &name_w)) &&
                    name_w) {
                    char *name = bs_wide_to_utf8(name_w);
                    if (name && strcmp(name, h->name) == 0) present = 1;
                    free(name);
                    CoTaskMemFree(name_w);
                }
                ICoreWebView2Cookie_Release(cookie);
            }
        }
    }
    bsw_event_init(&ev, "cookie_has", h->inst->handle);
    ev.request_id = h->request_id;
    ev.has_request_id = h->has_request_id;
    ev.title = h->name;
    ev.present = present;
    ev.success = SUCCEEDED(error_code) ? 1 : 0;
    if (FAILED(error_code)) {
        ev.has_code = 1;
        ev.code = (long long)error_code;
    }
    bs_win_emit(h->inst, &ev);
    return S_OK;
}

BS_HANDLER_VTABLE(ICoreWebView2NavigationStartingEventHandler,
                  bs_nav_starting_invoke);
BS_HANDLER_VTABLE(ICoreWebView2NavigationCompletedEventHandler,
                  bs_nav_completed_invoke);
BS_HANDLER_VTABLE(ICoreWebView2SourceChangedEventHandler,
                  bs_source_changed_invoke);
BS_HANDLER_VTABLE(ICoreWebView2DocumentTitleChangedEventHandler,
                  bs_title_changed_invoke);
BS_HANDLER_VTABLE(ICoreWebView2NewWindowRequestedEventHandler,
                  bs_new_window_invoke);
BS_HANDLER_VTABLE(ICoreWebView2WebMessageReceivedEventHandler,
                  bs_web_message_invoke);
BS_HANDLER_VTABLE(ICoreWebView2PermissionRequestedEventHandler,
                  bs_permission_invoke);
BS_HANDLER_VTABLE(ICoreWebView2ProcessFailedEventHandler,
                  bs_process_failed_invoke);
BS_HANDLER_VTABLE(ICoreWebView2LaunchingExternalUriSchemeEventHandler,
                  bs_external_scheme_invoke);
BS_HANDLER_VTABLE(ICoreWebView2WebResourceRequestedEventHandler,
                  bs_resource_requested_invoke);
BS_HANDLER_VTABLE(ICoreWebView2DownloadStartingEventHandler,
                  bs_download_starting_invoke);
BS_HANDLER_VTABLE(ICoreWebView2ExecuteScriptCompletedHandler,
                  bs_script_done_invoke);
BS_HANDLER_VTABLE(
    ICoreWebView2AddScriptToExecuteOnDocumentCreatedCompletedHandler,
    bs_add_script_done_invoke);
BS_HANDLER_VTABLE(ICoreWebView2GetCookiesCompletedHandler,
                  bs_get_cookies_done_invoke);

/* Register one event handler and drop our creator ref afterwards. */
#define BS_ADD_HANDLER(core_expr, add_fn, HandlerType, token_ptr)              \
    do {                                                                       \
        bs_win_handler *h_ = bs_handler_new(&bs_vtbl_##HandlerType,            \
                                            &IID_##HandlerType, inst);         \
        if (h_) {                                                              \
            add_fn(core_expr, (HandlerType *)h_, token_ptr);                   \
            bs_handler_release(h_);                                            \
        }                                                                      \
    } while (0)

static void bs_win_apply_bounds(bs_win_inst *inst) {
    if (inst->controller) {
        RECT bounds;
        bounds.left = 0;
        bounds.top = 0;
        bounds.right = inst->cfg.width;
        bounds.bottom = inst->cfg.height;
        if (inst->hwnd && inst->cfg.parent_handle == 0) {
            RECT client;
            if (GetClientRect(inst->hwnd, &client)) bounds = client;
        }
        ICoreWebView2Controller_put_Bounds(inst->controller, bounds);
    }
}

static void bs_win_apply_visible(bs_win_inst *inst) {
    if (inst->hwnd)
        ShowWindow(inst->hwnd, inst->cfg.visible ? SW_SHOW : SW_HIDE);
    if (inst->controller)
        ICoreWebView2Controller_put_IsVisible(
            inst->controller,
            (inst->cfg.visible && !inst->low_memory) ? TRUE : FALSE);
}

static void bs_win_apply_low_memory(bs_win_inst *inst) {
    if (inst->core) {
        ICoreWebView2_19 *core19 = NULL;
        if (SUCCEEDED(ICoreWebView2_QueryInterface(
                inst->core, &IID_ICoreWebView2_19, (void **)&core19)) &&
            core19) {
            ICoreWebView2_19_put_MemoryUsageTargetLevel(
                core19, inst->low_memory
                            ? COREWEBVIEW2_MEMORY_USAGE_TARGET_LEVEL_LOW
                            : COREWEBVIEW2_MEMORY_USAGE_TARGET_LEVEL_NORMAL);
            ICoreWebView2_19_Release(core19);
        }
        /* Older runtime without _19: visibility below is the degrade. */
    }
    bs_win_apply_visible(inst);
}

static void bs_win_configure_core(bs_win_inst *inst) {
    ICoreWebView2Settings *settings = NULL;
    bs_win_handler *h;
    wchar_t *wide;
    int a, r, g, b;

    if (SUCCEEDED(ICoreWebView2_get_Settings(inst->core, &settings)) &&
        settings) {
        ICoreWebView2Settings_put_AreDefaultContextMenusEnabled(settings,
                                                                FALSE);
        ICoreWebView2Settings_put_IsStatusBarEnabled(settings, FALSE);
        ICoreWebView2Settings_put_AreDevToolsEnabled(settings, FALSE);
        ICoreWebView2Settings_put_IsWebMessageEnabled(settings, TRUE);
        ICoreWebView2Settings_put_IsScriptEnabled(settings, TRUE);
        if (inst->cfg.user_agent[0]) {
            ICoreWebView2Settings2 *s2 = NULL;
            if (SUCCEEDED(ICoreWebView2Settings_QueryInterface(
                    settings, &IID_ICoreWebView2Settings2, (void **)&s2)) &&
                s2) {
                wide = bs_utf8_to_wide(inst->cfg.user_agent);
                if (wide) ICoreWebView2Settings2_put_UserAgent(s2, wide);
                free(wide);
                ICoreWebView2Settings2_Release(s2);
            }
        }
        {
            ICoreWebView2Settings4 *s4 = NULL;
            if (SUCCEEDED(ICoreWebView2Settings_QueryInterface(
                    settings, &IID_ICoreWebView2Settings4, (void **)&s4)) &&
                s4) {
                ICoreWebView2Settings4_put_IsGeneralAutofillEnabled(s4, FALSE);
                ICoreWebView2Settings4_Release(s4);
            }
        }
        {
            ICoreWebView2Settings5 *s5 = NULL;
            if (SUCCEEDED(ICoreWebView2Settings_QueryInterface(
                    settings, &IID_ICoreWebView2Settings5, (void **)&s5)) &&
                s5) {
                ICoreWebView2Settings5_put_IsPinchZoomEnabled(s5, FALSE);
                ICoreWebView2Settings5_Release(s5);
            }
        }
        {
            ICoreWebView2Settings6 *s6 = NULL;
            if (SUCCEEDED(ICoreWebView2Settings_QueryInterface(
                    settings, &IID_ICoreWebView2Settings6, (void **)&s6)) &&
                s6) {
                ICoreWebView2Settings6_put_IsSwipeNavigationEnabled(s6, FALSE);
                ICoreWebView2Settings6_Release(s6);
            }
        }
        ICoreWebView2Settings_Release(settings);
    }

    if (bsw_parse_color(inst->cfg.background_color, &a, &r, &g, &b)) {
        ICoreWebView2Controller2 *controller2 = NULL;
        if (SUCCEEDED(ICoreWebView2Controller_QueryInterface(
                inst->controller, &IID_ICoreWebView2Controller2,
                (void **)&controller2)) &&
            controller2) {
            COREWEBVIEW2_COLOR color;
            color.A = (BYTE)a;
            color.R = (BYTE)r;
            color.G = (BYTE)g;
            color.B = (BYTE)b;
            ICoreWebView2Controller2_put_DefaultBackgroundColor(controller2,
                                                                color);
            ICoreWebView2Controller2_Release(controller2);
        }
    }

    BS_ADD_HANDLER(inst->core, ICoreWebView2_add_NavigationStarting,
                   ICoreWebView2NavigationStartingEventHandler,
                   &inst->tok_nav_starting);
    BS_ADD_HANDLER(inst->core, ICoreWebView2_add_NavigationCompleted,
                   ICoreWebView2NavigationCompletedEventHandler,
                   &inst->tok_nav_completed);
    BS_ADD_HANDLER(inst->core, ICoreWebView2_add_SourceChanged,
                   ICoreWebView2SourceChangedEventHandler, &inst->tok_source);
    BS_ADD_HANDLER(inst->core, ICoreWebView2_add_DocumentTitleChanged,
                   ICoreWebView2DocumentTitleChangedEventHandler,
                   &inst->tok_title);
    BS_ADD_HANDLER(inst->core, ICoreWebView2_add_NewWindowRequested,
                   ICoreWebView2NewWindowRequestedEventHandler,
                   &inst->tok_new_window);
    BS_ADD_HANDLER(inst->core, ICoreWebView2_add_WebMessageReceived,
                   ICoreWebView2WebMessageReceivedEventHandler,
                   &inst->tok_web_message);
    BS_ADD_HANDLER(inst->core, ICoreWebView2_add_PermissionRequested,
                   ICoreWebView2PermissionRequestedEventHandler,
                   &inst->tok_permission);
    BS_ADD_HANDLER(inst->core, ICoreWebView2_add_ProcessFailed,
                   ICoreWebView2ProcessFailedEventHandler,
                   &inst->tok_process_failed);

    if (SUCCEEDED(ICoreWebView2_QueryInterface(
            inst->core, &IID_ICoreWebView2_4, (void **)&inst->core4)) &&
        inst->core4) {
        BS_ADD_HANDLER(inst->core4, ICoreWebView2_4_add_DownloadStarting,
                       ICoreWebView2DownloadStartingEventHandler,
                       &inst->tok_download);
        inst->has_tok_download = 1;
    }
    if (SUCCEEDED(ICoreWebView2_QueryInterface(
            inst->core, &IID_ICoreWebView2_18, (void **)&inst->core18)) &&
        inst->core18) {
        BS_ADD_HANDLER(inst->core18,
                       ICoreWebView2_18_add_LaunchingExternalUriScheme,
                       ICoreWebView2LaunchingExternalUriSchemeEventHandler,
                       &inst->tok_external);
        inst->has_tok_external = 1;
    }

    if (inst->cfg.block_trackers) {
        if (inst->cfg.tracker_patterns_raw[0]) {
            /* Pattern list Blood put in config (wider than .NET's). */
            const char *cursor = inst->cfg.tracker_patterns_raw;
            char pattern[512];
            while (bsw_next_json_string(&cursor, pattern, sizeof(pattern))) {
                wide = bs_utf8_to_wide(pattern);
                if (wide) {
                    ICoreWebView2_AddWebResourceRequestedFilter(
                        inst->core, wide,
                        COREWEBVIEW2_WEB_RESOURCE_CONTEXT_ALL);
                    free(wide);
                }
            }
        } else {
            size_t i;
            for (i = 0; i < sizeof(bsw_tracker_patterns) /
                                sizeof(bsw_tracker_patterns[0]);
                 i++) {
                wide = bs_utf8_to_wide(bsw_tracker_patterns[i]);
                if (wide) {
                    ICoreWebView2_AddWebResourceRequestedFilter(
                        inst->core, wide,
                        COREWEBVIEW2_WEB_RESOURCE_CONTEXT_ALL);
                    free(wide);
                }
            }
        }
        BS_ADD_HANDLER(inst->core, ICoreWebView2_add_WebResourceRequested,
                       ICoreWebView2WebResourceRequestedEventHandler,
                       &inst->tok_resource);
        inst->has_tok_resource = 1;
    }

    h = bs_handler_new(
        &bs_vtbl_ICoreWebView2AddScriptToExecuteOnDocumentCreatedCompletedHandler,
        &IID_ICoreWebView2AddScriptToExecuteOnDocumentCreatedCompletedHandler,
        inst);
    {
        char bridge[8192];
        snprintf(bridge, sizeof(bridge), "%s%s",
                 inst->cfg.bridge_script[0] ? inst->cfg.bridge_script
                                            : bsw_bridge_js_windows,
                 inst->cfg.bridge_script[0] ? bsw_bridge_listener_windows
                                            : "");
        wide = bs_utf8_to_wide(bridge);
    }
    if (wide) {
        ICoreWebView2_AddScriptToExecuteOnDocumentCreated(
            inst->core, wide,
            (ICoreWebView2AddScriptToExecuteOnDocumentCreatedCompletedHandler *)
                h);
        free(wide);
    }
    if (h) bs_handler_release(h);
}

static HRESULT STDMETHODCALLTYPE bs_controller_done_invoke(
    ICoreWebView2CreateCoreWebView2ControllerCompletedHandler *This,
    HRESULT error_code, ICoreWebView2Controller *controller) {
    bs_win_handler *h = (bs_win_handler *)This;
    bs_win_inst *inst = h->inst;
    bsw_event ev;
    if (inst->dead) {
        if (controller) ICoreWebView2Controller_Close(controller);
        return S_OK;
    }
    if (FAILED(error_code) || !controller) {
        inst->state = BS_WIN_FAILED;
        bsw_event_init(&ev, "error", inst->handle);
        ev.success = 0;
        ev.has_code = 1;
        ev.code = (long long)error_code;
        ev.message = "WebView2 controller creation failed";
        bs_win_emit(inst, &ev);
        return S_OK;
    }
    inst->controller = controller;
    ICoreWebView2Controller_AddRef(controller);
    if (FAILED(ICoreWebView2Controller_get_CoreWebView2(controller,
                                                        &inst->core)) ||
        !inst->core) {
        inst->state = BS_WIN_FAILED;
        bsw_event_init(&ev, "error", inst->handle);
        ev.success = 0;
        ev.message = "WebView2 core unavailable after controller creation";
        bs_win_emit(inst, &ev);
        return S_OK;
    }
    inst->state = BS_WIN_READY;
    bs_win_configure_core(inst);
    bs_win_apply_bounds(inst);
    bs_win_apply_low_memory(inst);
    bsw_event_init(&ev, "ready", inst->handle);
    bs_win_emit(inst, &ev);
    if (inst->cfg.initial_url[0])
        bs_win_navigate_internal(inst, inst->cfg.initial_url);
    return S_OK;
}

BS_HANDLER_VTABLE(ICoreWebView2CreateCoreWebView2ControllerCompletedHandler,
                  bs_controller_done_invoke);

static HRESULT STDMETHODCALLTYPE bs_env_done_invoke(
    ICoreWebView2CreateCoreWebView2EnvironmentCompletedHandler *This,
    HRESULT error_code, ICoreWebView2Environment *env) {
    bs_win_handler *h = (bs_win_handler *)This;
    bs_win_inst *inst = h->inst;
    bs_win_handler *controller_h;
    bsw_event ev;
    if (inst->dead) return S_OK;
    if (FAILED(error_code) || !env) {
        inst->state = BS_WIN_FAILED;
        bsw_event_init(&ev, "error", inst->handle);
        ev.success = 0;
        ev.has_code = 1;
        ev.code = (long long)error_code;
        ev.message = "WebView2 environment creation failed (runtime or "
                     "profile folder problem)";
        bs_win_emit(inst, &ev);
        return S_OK;
    }
    inst->env = env;
    ICoreWebView2Environment_AddRef(env);
    controller_h = bs_handler_new(
        &bs_vtbl_ICoreWebView2CreateCoreWebView2ControllerCompletedHandler,
        &IID_ICoreWebView2CreateCoreWebView2ControllerCompletedHandler, inst);
    if (!controller_h ||
        FAILED(ICoreWebView2Environment_CreateCoreWebView2Controller(
            env, inst->hwnd,
            (ICoreWebView2CreateCoreWebView2ControllerCompletedHandler *)
                controller_h))) {
        inst->state = BS_WIN_FAILED;
        bsw_event_init(&ev, "error", inst->handle);
        ev.success = 0;
        ev.message = "WebView2 controller creation could not start";
        bs_win_emit(inst, &ev);
    }
    if (controller_h) bs_handler_release(controller_h);
    return S_OK;
}

BS_HANDLER_VTABLE(ICoreWebView2CreateCoreWebView2EnvironmentCompletedHandler,
                  bs_env_done_invoke);

/* ------------------------- window ------------------------- */

static LRESULT CALLBACK bs_win_wndproc(HWND hwnd, UINT msg, WPARAM wp,
                                       LPARAM lp) {
    bs_win_inst *inst =
        (bs_win_inst *)GetWindowLongPtrW(hwnd, GWLP_USERDATA);
    switch (msg) {
    case WM_SIZE:
        if (inst && !inst->dead && inst->controller &&
            inst->cfg.parent_handle == 0) {
            RECT bounds;
            bounds.left = 0;
            bounds.top = 0;
            bounds.right = LOWORD(lp);
            bounds.bottom = HIWORD(lp);
            ICoreWebView2Controller_put_Bounds(inst->controller, bounds);
        }
        return 0;
    case WM_CLOSE:
        if (inst && !inst->dead) {
            bsw_event ev;
            bsw_event_init(&ev, "closed", inst->handle);
            bs_win_emit(inst, &ev);
            inst->cfg.visible = 0;
            bs_win_apply_visible(inst);
        }
        return 0; /* host destroys via bs_webview_destroy */
    default:
        return DefWindowProcW(hwnd, msg, wp, lp);
    }
}

static int bs_win_register_class(void) {
    static int registered = 0;
    WNDCLASSW wc;
    if (registered) return 1;
    memset(&wc, 0, sizeof(wc));
    wc.lpfnWndProc = bs_win_wndproc;
    wc.hInstance = GetModuleHandleW(NULL);
    wc.lpszClassName = L"BlueStarWebViewHost";
    wc.hCursor = LoadCursorW(NULL, IDC_ARROW);
    if (!RegisterClassW(&wc) && GetLastError() != ERROR_CLASS_ALREADY_EXISTS)
        return 0;
    registered = 1;
    return 1;
}

/* ------------------------- ABI ------------------------- */

int32_t bs_webview_available(const char *config_json) {
    bsw_config cfg;
    wchar_t *folder;
    int ok = 0;
    if (!bsw_config_parse(config_json, &cfg)) {
        bsw_errorf(bs_win_error, sizeof(bs_win_error),
                   "invalid webview config JSON");
        return -1;
    }
    folder = bs_resolve_browser_folder(&cfg, &ok);
    free(folder);
    return ok ? 1 : 0;
}

const char *bs_webview_version(void) {
    if (!bs_win_version_cache[0]) {
        bsw_config cfg;
        wchar_t *folder;
        int ok = 0;
        bsw_config_parse(NULL, &cfg);
        folder = bs_resolve_browser_folder(&cfg, &ok);
        free(folder);
        if (!ok) return "unavailable";
    }
    return bs_win_version_cache;
}

uint64_t bs_webview_create(const char *config_json, bs_webview_event_cb cb,
                           uint64_t user_data) {
    bs_win_inst *inst;
    wchar_t *browser_folder, *profile_wide, *title_wide;
    bs_env_options *options;
    bs_win_handler *env_h;
    HRESULT hr;
    int ok = 0;
    char args[4096];

    inst = (bs_win_inst *)calloc(1, sizeof(*inst));
    if (!inst) {
        bsw_errorf(bs_win_error, sizeof(bs_win_error), "out of memory");
        return 0;
    }
    if (!bsw_config_parse(config_json, &inst->cfg)) {
        bsw_errorf(bs_win_error, sizeof(bs_win_error),
                   "invalid webview config JSON");
        free(inst);
        return 0;
    }
    browser_folder = bs_resolve_browser_folder(&inst->cfg, &ok);
    if (!ok) {
        free(browser_folder);
        free(inst);
        return 0;
    }
    hr = CoInitializeEx(NULL, COINIT_APARTMENTTHREADED);
    if (FAILED(hr) && hr != RPC_E_CHANGED_MODE) {
        bsw_errorf(bs_win_error, sizeof(bs_win_error),
                   "CoInitializeEx failed (0x%08lx)", (unsigned long)hr);
        free(browser_folder);
        free(inst);
        return 0;
    }
    if (hr == RPC_E_CHANGED_MODE) {
        bsw_errorf(bs_win_error, sizeof(bs_win_error),
                   "calling thread is not STA; WebView2 needs an STA "
                   "thread that pumps messages");
        free(browser_folder);
        free(inst);
        return 0;
    }
    if (!bs_win_register_class()) {
        bsw_errorf(bs_win_error, sizeof(bs_win_error),
                   "RegisterClassW failed");
        free(browser_folder);
        free(inst);
        return 0;
    }
    inst->refs = 1;
    inst->cb = cb;
    inst->user_data = user_data;
    inst->handle = bs_win_next_handle++;
    inst->state = BS_WIN_CREATING;

    if (!inst->cfg.profile_dir[0]) {
        char appdata[MAX_PATH];
        DWORD n = GetEnvironmentVariableA("APPDATA", appdata, sizeof(appdata));
        if (n > 0 && n < sizeof(appdata))
            snprintf(inst->cfg.profile_dir, sizeof(inst->cfg.profile_dir),
                     "%s\\BlueStar\\webview", appdata);
        else
            bsw_copy(inst->cfg.profile_dir, sizeof(inst->cfg.profile_dir),
                     "BlueStar-webview-profile");
    }
    bs_mkdir_utf8(inst->cfg.profile_dir);
    if (inst->cfg.download_dir[0]) bs_mkdir_utf8(inst->cfg.download_dir);
    /* cache_dir has no WebView2 equivalent (the profile owns its
     * cache; size is capped by --disk-cache-size). Ignored. */

    title_wide = bs_utf8_to_wide(inst->cfg.title);
    if (inst->cfg.parent_handle != 0) {
        inst->hwnd = CreateWindowExW(
            0, L"BlueStarWebViewHost", title_wide,
            WS_CHILD | (inst->cfg.visible ? WS_VISIBLE : 0), inst->cfg.x,
            inst->cfg.y, inst->cfg.width, inst->cfg.height,
            (HWND)(uintptr_t)inst->cfg.parent_handle, NULL,
            GetModuleHandleW(NULL), NULL);
    } else {
        int x = (inst->cfg.x == 0 && inst->cfg.y == 0) ? CW_USEDEFAULT
                                                       : inst->cfg.x;
        int y = (inst->cfg.x == 0 && inst->cfg.y == 0) ? CW_USEDEFAULT
                                                       : inst->cfg.y;
        inst->hwnd = CreateWindowExW(
            0, L"BlueStarWebViewHost", title_wide, WS_OVERLAPPEDWINDOW, x, y,
            inst->cfg.width, inst->cfg.height, NULL, NULL,
            GetModuleHandleW(NULL), NULL);
    }
    free(title_wide);
    if (!inst->hwnd) {
        bsw_errorf(bs_win_error, sizeof(bs_win_error),
                   "CreateWindowExW failed (%lu)",
                   (unsigned long)GetLastError());
        free(browser_folder);
        free(inst);
        return 0;
    }
    SetWindowLongPtrW(inst->hwnd, GWLP_USERDATA, (LONG_PTR)inst);
    if (inst->cfg.visible) ShowWindow(inst->hwnd, SW_SHOW);

    inst->next = bs_win_list;
    bs_win_list = inst;

    options = (bs_env_options *)calloc(1, sizeof(*options));
    if (!options) {
        bs_webview_destroy(inst->handle);
        free(browser_folder);
        return 0;
    }
    options->vtable = &bs_options_vtbl;
    options->refs = 1;
    snprintf(args, sizeof(args), "%s%s%s", bsw_lightweight_args,
             inst->cfg.additional_browser_arguments[0] ? " " : "",
             inst->cfg.additional_browser_arguments);
    options->args = bs_utf8_to_wide(args);
    if (inst->cfg.language[0])
        options->language = bs_utf8_to_wide(inst->cfg.language);

    env_h = bs_handler_new(
        &bs_vtbl_ICoreWebView2CreateCoreWebView2EnvironmentCompletedHandler,
        &IID_ICoreWebView2CreateCoreWebView2EnvironmentCompletedHandler, inst);
    profile_wide = bs_utf8_to_wide(inst->cfg.profile_dir);
    hr = env_h ? bs_loader_create_env(
                     browser_folder, profile_wide,
                     (ICoreWebView2EnvironmentOptions *)options,
                     (ICoreWebView2CreateCoreWebView2EnvironmentCompletedHandler *)
                         env_h)
               : E_OUTOFMEMORY;
    free(profile_wide);
    free(browser_folder);
    if (env_h) bs_handler_release(env_h);
    bs_options_release((ICoreWebView2EnvironmentOptions *)options);
    if (FAILED(hr)) {
        bsw_errorf(bs_win_error, sizeof(bs_win_error),
                   "CreateCoreWebView2EnvironmentWithOptions failed "
                   "(0x%08lx)",
                   (unsigned long)hr);
        bs_webview_destroy(inst->handle);
        return 0;
    }
    return inst->handle;
}

int32_t bs_webview_destroy(uint64_t handle) {
    bs_win_inst *inst = bs_win_find(handle);
    bs_win_inst **link;
    bsw_event ev;
    if (!inst) {
        bsw_errorf(bs_win_error, sizeof(bs_win_error), "unknown handle %llu",
                   (unsigned long long)handle);
        return BS_WEBVIEW_INVALID;
    }
    for (link = &bs_win_list; *link; link = &(*link)->next) {
        if (*link == inst) {
            *link = inst->next;
            break;
        }
    }
    bsw_event_init(&ev, "closed", inst->handle);
    bs_win_emit(inst, &ev);
    inst->dead = 1;
    if (inst->core) {
        ICoreWebView2_remove_NavigationStarting(inst->core,
                                                inst->tok_nav_starting);
        ICoreWebView2_remove_NavigationCompleted(inst->core,
                                                 inst->tok_nav_completed);
        ICoreWebView2_remove_SourceChanged(inst->core, inst->tok_source);
        ICoreWebView2_remove_DocumentTitleChanged(inst->core, inst->tok_title);
        ICoreWebView2_remove_NewWindowRequested(inst->core,
                                                inst->tok_new_window);
        ICoreWebView2_remove_WebMessageReceived(inst->core,
                                                inst->tok_web_message);
        ICoreWebView2_remove_PermissionRequested(inst->core,
                                                 inst->tok_permission);
        ICoreWebView2_remove_ProcessFailed(inst->core,
                                           inst->tok_process_failed);
        if (inst->has_tok_resource)
            ICoreWebView2_remove_WebResourceRequested(inst->core,
                                                      inst->tok_resource);
    }
    if (inst->core4) {
        if (inst->has_tok_download)
            ICoreWebView2_4_remove_DownloadStarting(inst->core4,
                                                    inst->tok_download);
        ICoreWebView2_4_Release(inst->core4);
        inst->core4 = NULL;
    }
    if (inst->core18) {
        if (inst->has_tok_external)
            ICoreWebView2_18_remove_LaunchingExternalUriScheme(
                inst->core18, inst->tok_external);
        ICoreWebView2_18_Release(inst->core18);
        inst->core18 = NULL;
    }
    if (inst->controller) {
        ICoreWebView2Controller_Close(inst->controller);
        ICoreWebView2Controller_Release(inst->controller);
        inst->controller = NULL;
    }
    if (inst->core) {
        ICoreWebView2_Release(inst->core);
        inst->core = NULL;
    }
    if (inst->env) {
        ICoreWebView2Environment_Release(inst->env);
        inst->env = NULL;
    }
    if (inst->hwnd) {
        SetWindowLongPtrW(inst->hwnd, GWLP_USERDATA, 0);
        DestroyWindow(inst->hwnd);
        inst->hwnd = NULL;
    }
    bs_win_unref(inst);
    return BS_WEBVIEW_OK;
}

int32_t bs_webview_navigate(uint64_t handle, const char *url) {
    bs_win_inst *inst = bs_win_find(handle);
    if (!inst) {
        bsw_errorf(bs_win_error, sizeof(bs_win_error), "unknown handle %llu",
                   (unsigned long long)handle);
        return BS_WEBVIEW_INVALID;
    }
    return bs_win_navigate_internal(inst, url);
}

static ICoreWebView2CookieManager *bs_win_cookie_manager(bs_win_inst *inst) {
    ICoreWebView2_2 *core2 = NULL;
    ICoreWebView2CookieManager *manager = NULL;
    if (SUCCEEDED(ICoreWebView2_QueryInterface(inst->core, &IID_ICoreWebView2_2,
                                               (void **)&core2)) &&
        core2) {
        ICoreWebView2_2_get_CookieManager(core2, &manager);
        ICoreWebView2_2_Release(core2);
    }
    return manager;
}

int32_t bs_webview_command(uint64_t handle, const char *command_json) {
    bs_win_inst *inst = bs_win_find(handle);
    char command[64];
    if (!inst) {
        bsw_errorf(bs_win_error, sizeof(bs_win_error), "unknown handle %llu",
                   (unsigned long long)handle);
        return BS_WEBVIEW_INVALID;
    }
    if (!command_json ||
        !bsw_json_string(command_json, "command", command, sizeof(command))) {
        bsw_errorf(bs_win_error, sizeof(bs_win_error),
                   "command JSON without \"command\"");
        return BS_WEBVIEW_INVALID;
    }

    /* Window-level commands work before the controller exists. */
    if (strcmp(command, "set_visible") == 0) {
        int visible;
        if (!bsw_json_bool(command_json, "visible", &visible))
            return BS_WEBVIEW_INVALID;
        inst->cfg.visible = visible;
        bs_win_apply_visible(inst);
        return BS_WEBVIEW_OK;
    }
    if (strcmp(command, "set_bounds") == 0) {
        long long v;
        int visible, has_x = 0, has_y = 0;
        if (bsw_json_int(command_json, "x", &v)) {
            inst->cfg.x = (int)v;
            has_x = 1;
        }
        if (bsw_json_int(command_json, "y", &v)) {
            inst->cfg.y = (int)v;
            has_y = 1;
        }
        if (bsw_json_int(command_json, "width", &v) && v > 0)
            inst->cfg.width = (int)v;
        if (bsw_json_int(command_json, "height", &v) && v > 0)
            inst->cfg.height = (int)v;
        if (inst->hwnd) {
            UINT flags = SWP_NOZORDER | SWP_NOACTIVATE;
            if (!has_x && !has_y) flags |= SWP_NOMOVE;
            SetWindowPos(inst->hwnd, NULL, inst->cfg.x, inst->cfg.y,
                         inst->cfg.width, inst->cfg.height, flags);
        }
        bs_win_apply_bounds(inst);
        if (bsw_json_bool(command_json, "visible", &visible)) {
            inst->cfg.visible = visible;
            bs_win_apply_visible(inst);
        }
        return BS_WEBVIEW_OK;
    }
    if (strcmp(command, "set_low_memory") == 0) {
        int enabled;
        if (!bsw_json_bool(command_json, "enabled", &enabled))
            return BS_WEBVIEW_INVALID;
        inst->low_memory = enabled;
        if (inst->state == BS_WIN_READY) bs_win_apply_low_memory(inst);
        return BS_WEBVIEW_OK;
    }

    if (inst->state == BS_WIN_CREATING) return BS_WEBVIEW_NOT_READY;
    if (inst->state == BS_WIN_FAILED) return BS_WEBVIEW_RUNTIME;

    if (strcmp(command, "back") == 0) {
        BOOL can = FALSE;
        ICoreWebView2_get_CanGoBack(inst->core, &can);
        if (can) ICoreWebView2_GoBack(inst->core);
        return BS_WEBVIEW_OK;
    }
    if (strcmp(command, "forward") == 0) {
        BOOL can = FALSE;
        ICoreWebView2_get_CanGoForward(inst->core, &can);
        if (can) ICoreWebView2_GoForward(inst->core);
        return BS_WEBVIEW_OK;
    }
    if (strcmp(command, "reload") == 0) {
        ICoreWebView2_Reload(inst->core);
        return BS_WEBVIEW_OK;
    }
    if (strcmp(command, "stop") == 0) {
        ICoreWebView2_Stop(inst->core);
        return BS_WEBVIEW_OK;
    }
    if (strcmp(command, "focus") == 0) {
        if (inst->hwnd) SetFocus(inst->hwnd);
        ICoreWebView2Controller_MoveFocus(
            inst->controller, COREWEBVIEW2_MOVE_FOCUS_REASON_PROGRAMMATIC);
        return BS_WEBVIEW_OK;
    }
    if (strcmp(command, "clear_cookies") == 0) {
        ICoreWebView2CookieManager *manager = bs_win_cookie_manager(inst);
        if (!manager) return BS_WEBVIEW_RUNTIME;
        ICoreWebView2CookieManager_DeleteAllCookies(manager);
        ICoreWebView2CookieManager_Release(manager);
        return BS_WEBVIEW_OK;
    }
    if (strcmp(command, "execute_script") == 0) {
        size_t cap = strlen(command_json) + 1;
        char *script = (char *)malloc(cap);
        wchar_t *wide;
        bs_win_handler *h;
        HRESULT hr;
        if (!script) return BS_WEBVIEW_RUNTIME;
        if (!bsw_json_string(command_json, "script", script, cap)) {
            free(script);
            return BS_WEBVIEW_INVALID;
        }
        wide = bs_utf8_to_wide(script);
        free(script);
        h = bs_handler_new(&bs_vtbl_ICoreWebView2ExecuteScriptCompletedHandler,
                           &IID_ICoreWebView2ExecuteScriptCompletedHandler,
                           inst);
        if (!wide || !h) {
            free(wide);
            if (h) bs_handler_release(h);
            return BS_WEBVIEW_RUNTIME;
        }
        h->has_request_id = bsw_json_request_id(command_json, &h->request_id);
        hr = ICoreWebView2_ExecuteScript(
            inst->core, wide,
            (ICoreWebView2ExecuteScriptCompletedHandler *)h);
        free(wide);
        bs_handler_release(h);
        return SUCCEEDED(hr) ? BS_WEBVIEW_OK : BS_WEBVIEW_RUNTIME;
    }
    if (strcmp(command, "post_message") == 0) {
        size_t cap = strlen(command_json) + 1;
        char *raw = (char *)malloc(cap);
        wchar_t *wide;
        HRESULT hr;
        if (!raw) return BS_WEBVIEW_RUNTIME;
        if (!bsw_post_message_payload(command_json, raw, cap)) {
            free(raw);
            return BS_WEBVIEW_INVALID;
        }
        wide = bs_utf8_to_wide(raw);
        free(raw);
        if (!wide) return BS_WEBVIEW_RUNTIME;
        /* Page bridge turns this into a 'bluestar-message' event. */
        hr = ICoreWebView2_PostWebMessageAsJson(inst->core, wide);
        free(wide);
        return SUCCEEDED(hr) ? BS_WEBVIEW_OK : BS_WEBVIEW_RUNTIME;
    }
    if (strcmp(command, "set_cookie") == 0) {
        char name[256], domain[512], path[512];
        size_t vcap = strlen(command_json) + 1;
        char *value = (char *)malloc(vcap);
        int secure = 0, http_only = 0;
        long long expires = 0;
        ICoreWebView2CookieManager *manager;
        ICoreWebView2Cookie *cookie = NULL;
        wchar_t *name_w, *value_w, *domain_w, *path_w;
        HRESULT hr;
        if (!value) return BS_WEBVIEW_RUNTIME;
        path[0] = '\0';
        if (!bsw_json_string(command_json, "name", name, sizeof(name)) ||
            !bsw_json_string(command_json, "value", value, vcap) ||
            !bsw_json_string(command_json, "domain", domain, sizeof(domain)) ||
            !name[0] || !domain[0]) {
            free(value);
            return BS_WEBVIEW_INVALID;
        }
        bsw_json_string(command_json, "path", path, sizeof(path));
        if (!path[0]) bsw_copy(path, sizeof(path), "/");
        bsw_json_bool(command_json, "secure", &secure);
        bsw_json_bool(command_json, "http_only", &http_only);
        bsw_json_int(command_json, "expires_unix", &expires);
        manager = bs_win_cookie_manager(inst);
        if (!manager) {
            free(value);
            return BS_WEBVIEW_RUNTIME;
        }
        name_w = bs_utf8_to_wide(name);
        value_w = bs_utf8_to_wide(value);
        domain_w = bs_utf8_to_wide(domain);
        path_w = bs_utf8_to_wide(path);
        free(value); /* value never logged or emitted */
        hr = (name_w && value_w && domain_w && path_w)
                 ? ICoreWebView2CookieManager_CreateCookie(
                       manager, name_w, value_w, domain_w, path_w, &cookie)
                 : E_OUTOFMEMORY;
        free(name_w);
        free(value_w);
        free(domain_w);
        free(path_w);
        if (SUCCEEDED(hr) && cookie) {
            ICoreWebView2Cookie_put_IsSecure(cookie, secure ? TRUE : FALSE);
            ICoreWebView2Cookie_put_IsHttpOnly(cookie,
                                               http_only ? TRUE : FALSE);
            if (expires > 0)
                ICoreWebView2Cookie_put_Expires(cookie, (double)expires);
            hr = ICoreWebView2CookieManager_AddOrUpdateCookie(manager, cookie);
            ICoreWebView2Cookie_Release(cookie);
        }
        ICoreWebView2CookieManager_Release(manager);
        return SUCCEEDED(hr) ? BS_WEBVIEW_OK : BS_WEBVIEW_RUNTIME;
    }
    if (strcmp(command, "cookie_has") == 0) {
        char uri[2048];
        ICoreWebView2CookieManager *manager;
        bs_win_handler *h;
        wchar_t *wide;
        HRESULT hr;
        if (!bsw_json_string(command_json, "uri", uri, sizeof(uri)) || !uri[0])
            return BS_WEBVIEW_INVALID;
        manager = bs_win_cookie_manager(inst);
        if (!manager) return BS_WEBVIEW_RUNTIME;
        h = bs_handler_new(&bs_vtbl_ICoreWebView2GetCookiesCompletedHandler,
                           &IID_ICoreWebView2GetCookiesCompletedHandler, inst);
        if (!h) {
            ICoreWebView2CookieManager_Release(manager);
            return BS_WEBVIEW_RUNTIME;
        }
        h->has_request_id = bsw_json_request_id(command_json, &h->request_id);
        if (!bsw_json_string(command_json, "name", h->name, sizeof(h->name)) ||
            !h->name[0]) {
            bs_handler_release(h);
            ICoreWebView2CookieManager_Release(manager);
            return BS_WEBVIEW_INVALID;
        }
        wide = bs_utf8_to_wide(uri);
        hr = wide ? ICoreWebView2CookieManager_GetCookies(
                        manager, wide,
                        (ICoreWebView2GetCookiesCompletedHandler *)h)
                  : E_OUTOFMEMORY;
        free(wide);
        bs_handler_release(h);
        ICoreWebView2CookieManager_Release(manager);
        return SUCCEEDED(hr) ? BS_WEBVIEW_OK : BS_WEBVIEW_RUNTIME;
    }

    bsw_errorf(bs_win_error, sizeof(bs_win_error), "unknown command: %s",
               command);
    return BS_WEBVIEW_INVALID;
}

int32_t bs_webview_pump(uint64_t handle) {
    bs_win_inst *inst = bs_win_find(handle);
    MSG msg;
    int i;
    if (!inst) {
        bsw_errorf(bs_win_error, sizeof(bs_win_error), "unknown handle %llu",
                   (unsigned long long)handle);
        return BS_WEBVIEW_INVALID;
    }
    /* The message queue is per-thread; pumping one handle drains work
     * for all of them (documented). Bounded per call. */
    for (i = 0; i < 200 && PeekMessageW(&msg, NULL, 0, 0, PM_REMOVE); i++) {
        TranslateMessage(&msg);
        DispatchMessageW(&msg);
    }
    return BS_WEBVIEW_OK;
}

const char *bs_webview_last_error(void) { return bs_win_error; }

#endif /* BS_WEBVIEW_WINDOWS_REAL */
