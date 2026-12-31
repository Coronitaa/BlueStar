/* bs_webview_linux.c - WebKitGTK 6.0 + GTK4 backend.
 *
 * Compiles the real backend only when the WebKitGTK 6.0 / GTK4 /
 * JavaScriptCoreGTK 6 / libsoup3 headers are on the include path
 * (pkg-config webkitgtk-6.0 gtk4 libsoup-3.0); otherwise this TU is
 * the honest stub. See docs/WEBVIEW2_BRIDGE.md.
 *
 * The Blood `ui` package does not expose a parent GtkWidget/HWND, so
 * each handle owns a top-level GtkWindow (parent_handle is ignored on
 * Linux). Bounds therefore size that window; x/y positioning is not
 * possible under GTK4/Wayland and is ignored.
 */
#include "bs_webview_common.h"

#if defined(__has_include) && __has_include(<webkit/webkit.h>) &&              \
    __has_include(<gtk/gtk.h>) && __has_include(<jsc/jsc.h>) &&                \
    __has_include(<libsoup/soup.h>)
#define BS_WEBVIEW_LINUX_REAL 1
#endif

#ifndef BS_WEBVIEW_LINUX_REAL

#define BS_WEBVIEW_STUB_INCLUDED 1
#define BS_WEBVIEW_STUB_REASON                                                 \
    "WebKitGTK 6.0 backend not compiled in: webkit/webkit.h, gtk/gtk.h, "      \
    "jsc/jsc.h or libsoup/soup.h not found at build time (install "            \
    "libwebkitgtk-6.0-dev / gtk4 dev packages and pass pkg-config cflags)"
#include "bs_webview_stub.c"

#else

#include <gtk/gtk.h>
#include <jsc/jsc.h>
#include <libsoup/soup.h>
#include <time.h>
#include <webkit/webkit.h>

static BS_WEBVIEW_THREAD_LOCAL char bs_linux_error[512] = "";
static int bs_gtk_state = 0; /* 0 unknown, 1 ok, -1 failed */

typedef struct bs_linux_inst {
    uint64_t handle;
    bsw_config cfg;
    bs_webview_event_cb cb;
    uint64_t user_data;
    GtkWidget *window;
    WebKitWebView *view;
    WebKitNetworkSession *session;
    WebKitUserContentManager *ucm;
    WebKitUserContentFilterStore *filter_store;
    int refs;
    int dead;
    int fixed_active;
    char fixed_current[2048];
    int low_memory;
    int suppress_blank_events;
    char saved_url[2048];
    struct bs_linux_inst *next;
} bs_linux_inst;

static bs_linux_inst *bs_linux_list = NULL;
static uint64_t bs_linux_next_handle = 1;

static void bs_linux_ref(bs_linux_inst *inst) { inst->refs++; }

static void bs_linux_unref(bs_linux_inst *inst) {
    if (--inst->refs <= 0) free(inst);
}

static bs_linux_inst *bs_linux_find(uint64_t handle) {
    bs_linux_inst *inst;
    for (inst = bs_linux_list; inst; inst = inst->next)
        if (inst->handle == handle && !inst->dead) return inst;
    return NULL;
}

static void bs_linux_emit(bs_linux_inst *inst, bsw_event *ev) {
    if (!inst->dead) bsw_emit(inst->cb, inst->user_data, ev);
}

static int bs_linux_ensure_gtk(void) {
    if (bs_gtk_state == 0) bs_gtk_state = gtk_init_check() ? 1 : -1;
    if (bs_gtk_state < 0)
        bsw_errorf(bs_linux_error, sizeof(bs_linux_error),
                   "gtk_init_check failed (no display?)");
    return bs_gtk_state > 0;
}

static void bs_linux_mkdir(const char *path) {
    if (path && path[0]) g_mkdir_with_parents(path, 0700);
}

/* Host-initiated navigation (create initial_url / bs_webview_navigate).
 * Returns a BS_WEBVIEW_* code. mod_page: host navigation re-fixes the
 * page (Blood opened a different mod), user clicks stay fixed. */
static int bs_linux_navigate_internal(bs_linux_inst *inst, const char *url,
                                      int host_initiated) {
    bsw_policy_result res;
    bsw_event ev;
    if (!url || !url[0]) {
        bsw_errorf(bs_linux_error, sizeof(bs_linux_error), "empty url");
        return BS_WEBVIEW_INVALID;
    }
    if (host_initiated && strcmp(inst->cfg.surface, "mod_page") == 0) {
        inst->fixed_active = 0;
        bsw_copy(inst->fixed_current, sizeof(inst->fixed_current), url);
    }
    bsw_policy_decide(&inst->cfg, url, inst->fixed_active,
                      inst->fixed_current, &res);
    switch (res.decision) {
    case BSW_ALLOW:
        inst->low_memory = 0;
        webkit_web_view_load_uri(inst->view, url);
        return BS_WEBVIEW_OK;
    case BSW_REWRITE:
        webkit_web_view_load_uri(inst->view, res.manual_url);
        return BS_WEBVIEW_OK;
    case BSW_CAPTURE_NXM:
        bsw_event_init(&ev, "nxm_captured", inst->handle);
        ev.game_domain = res.game_domain[0] ? res.game_domain : NULL;
        ev.mod_id = res.mod_id[0] ? res.mod_id : NULL;
        ev.file_id = res.file_id[0] ? res.file_id : NULL;
        ev.manual_url = res.manual_url[0] ? res.manual_url : NULL;
        bs_linux_emit(inst, &ev);
        if (strcmp(inst->cfg.surface, "nexus") == 0 && res.manual_url[0])
            webkit_web_view_load_uri(inst->view, res.manual_url);
        return BS_WEBVIEW_OK;
    case BSW_EXTERNAL:
        bsw_event_init(&ev, "external_scheme", inst->handle);
        ev.scheme = res.scheme;
        /* Never echo the full external URL: it may carry a token. */
        bs_linux_emit(inst, &ev);
        bsw_errorf(bs_linux_error, sizeof(bs_linux_error),
                   "external scheme blocked: %s", res.scheme);
        return BS_WEBVIEW_INVALID;
    default:
        bsw_errorf(bs_linux_error, sizeof(bs_linux_error),
                   "navigation blocked by %s policy", inst->cfg.surface);
        return BS_WEBVIEW_INVALID;
    }
}

/* Policy for page-initiated navigations / new windows. Returns 1 when
 * the caller should let WebKit proceed (decision use), 0 when handled
 * here (decision ignore). */
static int bs_linux_page_navigation(bs_linux_inst *inst, const char *url,
                                    int new_window) {
    bsw_policy_result res;
    bsw_event ev;
    if (new_window) {
        bsw_event_init(&ev, "new_window_requested", inst->handle);
        /* nxm/external URLs are not echoed (possible token). */
        bsw_policy_decide(&inst->cfg, url, inst->fixed_active,
                          inst->fixed_current, &res);
        if (res.decision == BSW_ALLOW || res.decision == BSW_REWRITE ||
            res.decision == BSW_BLOCK)
            ev.url = url;
        bs_linux_emit(inst, &ev);
    } else {
        bsw_policy_decide(&inst->cfg, url, inst->fixed_active,
                          inst->fixed_current, &res);
    }
    switch (res.decision) {
    case BSW_ALLOW:
        if (new_window) {
            /* Same panel, like every .NET panel. */
            webkit_web_view_load_uri(inst->view, url);
            return 0;
        }
        return 1;
    case BSW_REWRITE:
        webkit_web_view_load_uri(inst->view, res.manual_url);
        return 0;
    case BSW_CAPTURE_NXM:
        bsw_event_init(&ev, "nxm_captured", inst->handle);
        ev.game_domain = res.game_domain[0] ? res.game_domain : NULL;
        ev.mod_id = res.mod_id[0] ? res.mod_id : NULL;
        ev.file_id = res.file_id[0] ? res.file_id : NULL;
        ev.manual_url = res.manual_url[0] ? res.manual_url : NULL;
        bs_linux_emit(inst, &ev);
        if (strcmp(inst->cfg.surface, "nexus") == 0 && res.manual_url[0])
            webkit_web_view_load_uri(inst->view, res.manual_url);
        return 0;
    case BSW_EXTERNAL:
        bsw_event_init(&ev, "external_scheme", inst->handle);
        ev.scheme = res.scheme;
        bs_linux_emit(inst, &ev);
        return 0;
    default:
        return 0;
    }
}

/* ------------------------- downloads ------------------------- */

typedef struct {
    bs_linux_inst *inst;
    char path[4096];
    int failed;
    guint64 last_progress;
} bs_linux_download;

static void bs_linux_download_progress(WebKitDownload *download,
                                       guint64 data_length, gpointer data) {
    bs_linux_download *dl = (bs_linux_download *)data;
    WebKitURIResponse *response;
    guint64 received;
    bsw_event ev;
    (void)data_length;
    received = webkit_download_get_received_data_length(download);
    if (received - dl->last_progress < 256 * 1024 && dl->last_progress != 0)
        return;
    dl->last_progress = received;
    bsw_event_init(&ev, "download_progress", dl->inst->handle);
    ev.path = dl->path[0] ? dl->path : NULL;
    ev.has_bytes = 1;
    ev.bytes_received = (long long)received;
    response = webkit_download_get_response(download);
    if (response) {
        guint64 total = webkit_uri_response_get_content_length(response);
        if (total > 0) {
            ev.has_total = 1;
            ev.total_bytes = (long long)total;
        }
    }
    bs_linux_emit(dl->inst, &ev);
}

static void bs_linux_download_failed(WebKitDownload *download, GError *error,
                                     gpointer data) {
    bs_linux_download *dl = (bs_linux_download *)data;
    bsw_event ev;
    (void)download;
    dl->failed = 1;
    bsw_event_init(&ev, "download_interrupted", dl->inst->handle);
    ev.path = dl->path[0] ? dl->path : NULL;
    ev.success = 0;
    if (error) {
        ev.has_code = 1;
        ev.code = error->code;
        ev.message = error->message;
    }
    bs_linux_emit(dl->inst, &ev);
}

static void bs_linux_download_finished(WebKitDownload *download,
                                       gpointer data) {
    bs_linux_download *dl = (bs_linux_download *)data;
    if (!dl->failed) {
        bsw_event ev;
        bsw_event_init(&ev, "download_completed", dl->inst->handle);
        ev.path = dl->path[0] ? dl->path : NULL;
        ev.success = 1;
        ev.has_bytes = 1;
        ev.bytes_received =
            (long long)webkit_download_get_received_data_length(download);
        bs_linux_emit(dl->inst, &ev);
    }
    g_signal_handlers_disconnect_by_data(download, dl);
    bs_linux_unref(dl->inst);
    free(dl);
}

static void bs_linux_download_started(WebKitNetworkSession *session,
                                      WebKitDownload *download, gpointer data) {
    bs_linux_inst *inst = (bs_linux_inst *)data;
    WebKitURIResponse *response = webkit_download_get_response(download);
    WebKitURIRequest *request = webkit_download_get_request(download);
    const char *suggested =
        response ? webkit_uri_response_get_suggested_filename(response) : NULL;
    const char *uri = request ? webkit_uri_request_get_uri(request) : NULL;
    char name[256];
    bs_linux_download *dl;
    bsw_event ev;
    (void)session;
    if (inst->dead) {
        webkit_download_cancel(download);
        return;
    }
    bsw_safe_filename(suggested, name, sizeof(name));
    dl = (bs_linux_download *)calloc(1, sizeof(*dl));
    if (!dl) {
        webkit_download_cancel(download);
        return;
    }
    dl->inst = inst;
    bs_linux_ref(inst);

    bsw_event_init(&ev, "download_started", inst->handle);
    ev.url = uri;
    ev.title = name;

    if (strcmp(inst->cfg.download_mode, "block") == 0) {
        ev.success = 0;
        ev.message = "download blocked by surface policy";
        bs_linux_emit(inst, &ev);
        bsw_event_init(&ev, "download_interrupted", inst->handle);
        ev.success = 0;
        ev.message = "download blocked by surface policy";
        bs_linux_emit(inst, &ev);
        webkit_download_cancel(download);
        bs_linux_unref(inst);
        free(dl);
        return;
    }
    /* "handle" and "default": WebKitGTK has no browser-chrome download
     * UI to defer to, so both land in download_dir with a safe unique
     * name (documented difference from Windows "default"). */
    {
        const char *dir = inst->cfg.download_dir[0]
                              ? inst->cfg.download_dir
                              : g_get_user_special_dir(G_USER_DIRECTORY_DOWNLOAD);
        char stem[256], ext[64];
        const char *dot = strrchr(name, '.');
        int i;
        if (!dir) dir = inst->cfg.profile_dir;
        bs_linux_mkdir(dir);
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
            if (i == 0)
                snprintf(dl->path, sizeof(dl->path), "%s/%s%s", dir, stem, ext);
            else
                snprintf(dl->path, sizeof(dl->path), "%s/%s-%d%s", dir, stem,
                         i, ext);
            if (!g_file_test(dl->path, G_FILE_TEST_EXISTS)) break;
        }
        {
            gchar *file_uri = g_filename_to_uri(dl->path, NULL, NULL);
            if (file_uri) {
                webkit_download_set_destination(download, file_uri);
                g_free(file_uri);
            }
        }
    }
    ev.path = dl->path;
    bs_linux_emit(inst, &ev);
    g_signal_connect(download, "received-data",
                     G_CALLBACK(bs_linux_download_progress), dl);
    g_signal_connect(download, "failed", G_CALLBACK(bs_linux_download_failed),
                     dl);
    g_signal_connect(download, "finished",
                     G_CALLBACK(bs_linux_download_finished), dl);
}

/* ------------------------- view signals ------------------------- */

static gboolean bs_linux_decide_policy(WebKitWebView *view,
                                       WebKitPolicyDecision *decision,
                                       WebKitPolicyDecisionType type,
                                       gpointer data) {
    bs_linux_inst *inst = (bs_linux_inst *)data;
    (void)view;
    if (inst->dead) {
        webkit_policy_decision_ignore(decision);
        return TRUE;
    }
    if (type == WEBKIT_POLICY_DECISION_TYPE_RESPONSE) {
        WebKitResponsePolicyDecision *rd =
            WEBKIT_RESPONSE_POLICY_DECISION(decision);
        WebKitURIRequest *request =
            webkit_response_policy_decision_get_request(rd);
        const char *uri = request ? webkit_uri_request_get_uri(request) : NULL;
        if (inst->cfg.block_trackers && uri && bsw_is_tracker_url(uri)) {
            webkit_policy_decision_ignore(decision);
            return TRUE;
        }
        if (!webkit_response_policy_decision_is_mime_type_supported(rd)) {
            webkit_policy_decision_download(decision);
            return TRUE;
        }
        webkit_policy_decision_use(decision);
        return TRUE;
    }
    {
        WebKitNavigationPolicyDecision *nd =
            WEBKIT_NAVIGATION_POLICY_DECISION(decision);
        WebKitNavigationAction *action =
            webkit_navigation_policy_decision_get_navigation_action(nd);
        WebKitURIRequest *request =
            action ? webkit_navigation_action_get_request(action) : NULL;
        const char *uri = request ? webkit_uri_request_get_uri(request) : NULL;
        int new_window = (type == WEBKIT_POLICY_DECISION_TYPE_NEW_WINDOW_ACTION);
        if (!uri) {
            webkit_policy_decision_ignore(decision);
            return TRUE;
        }
        if (bs_linux_page_navigation(inst, uri, new_window))
            webkit_policy_decision_use(decision);
        else
            webkit_policy_decision_ignore(decision);
        return TRUE;
    }
}

static GtkWidget *bs_linux_create_window(WebKitWebView *view,
                                         WebKitNavigationAction *action,
                                         gpointer data) {
    bs_linux_inst *inst = (bs_linux_inst *)data;
    WebKitURIRequest *request =
        action ? webkit_navigation_action_get_request(action) : NULL;
    const char *uri = request ? webkit_uri_request_get_uri(request) : NULL;
    (void)view;
    /* Fallback path: decide-policy normally intercepts new windows
     * first. Never create a second window; same panel or nothing. */
    if (uri && !inst->dead) bs_linux_page_navigation(inst, uri, 1);
    return NULL;
}

static void bs_linux_load_changed(WebKitWebView *view, WebKitLoadEvent event,
                                  gpointer data) {
    bs_linux_inst *inst = (bs_linux_inst *)data;
    const char *uri = webkit_web_view_get_uri(view);
    bsw_event ev;
    if (inst->dead) return;
    if (inst->suppress_blank_events && uri &&
        strcmp(uri, "about:blank") == 0) {
        if (event == WEBKIT_LOAD_FINISHED) inst->suppress_blank_events = 0;
        return;
    }
    switch (event) {
    case WEBKIT_LOAD_STARTED:
        bsw_event_init(&ev, "navigation_starting", inst->handle);
        ev.url = uri;
        bs_linux_emit(inst, &ev);
        break;
    case WEBKIT_LOAD_REDIRECTED:
    case WEBKIT_LOAD_COMMITTED:
        bsw_event_init(&ev, "source_changed", inst->handle);
        ev.url = uri;
        bs_linux_emit(inst, &ev);
        break;
    case WEBKIT_LOAD_FINISHED:
        if (strcmp(inst->cfg.surface, "mod_page") == 0 &&
            !inst->fixed_active && uri &&
            (bsw_starts_with_i(uri, "http://") ||
             bsw_starts_with_i(uri, "https://"))) {
            /* .NET: after the initial load completes, the final URL
             * becomes the fixed page. */
            bsw_copy(inst->fixed_current, sizeof(inst->fixed_current), uri);
            inst->fixed_active = 1;
        }
        bsw_event_init(&ev, "navigation_completed", inst->handle);
        ev.url = uri;
        ev.success = 1;
        bs_linux_emit(inst, &ev);
        if (strcmp(inst->cfg.surface, "nexus") == 0 && uri &&
            bsw_contains_i(uri, "tab=files") &&
            bsw_contains_i(uri, "file_id=")) {
            /* .NET auto-clicks the slow-download button here. */
            webkit_web_view_evaluate_javascript(
                view,
                inst->cfg.slow_download_script[0]
                    ? inst->cfg.slow_download_script
                    : bsw_slow_download_js,
                -1, NULL, NULL, NULL, NULL, NULL);
        }
        break;
    }
}

static gboolean bs_linux_load_failed(WebKitWebView *view, WebKitLoadEvent event,
                                     const char *failing_uri, GError *error,
                                     gpointer data) {
    bs_linux_inst *inst = (bs_linux_inst *)data;
    bsw_event ev;
    (void)view;
    (void)event;
    if (inst->dead) return FALSE;
    if (error && error->domain == WEBKIT_NETWORK_ERROR &&
        error->code == WEBKIT_NETWORK_ERROR_CANCELLED)
        return FALSE; /* policy cancels land here; not a failure */
    bsw_event_init(&ev, "navigation_completed", inst->handle);
    ev.url = failing_uri;
    ev.success = 0;
    if (error) {
        ev.has_code = 1;
        ev.code = error->code;
        ev.message = error->message;
    }
    bs_linux_emit(inst, &ev);
    return FALSE;
}

static void bs_linux_notify_uri(WebKitWebView *view, GParamSpec *pspec,
                                gpointer data) {
    bs_linux_inst *inst = (bs_linux_inst *)data;
    bsw_event ev;
    (void)pspec;
    if (inst->dead || inst->suppress_blank_events) return;
    bsw_event_init(&ev, "source_changed", inst->handle);
    ev.url = webkit_web_view_get_uri(view);
    bs_linux_emit(inst, &ev);
}

static void bs_linux_notify_title(WebKitWebView *view, GParamSpec *pspec,
                                  gpointer data) {
    bs_linux_inst *inst = (bs_linux_inst *)data;
    bsw_event ev;
    (void)pspec;
    if (inst->dead) return;
    bsw_event_init(&ev, "title_changed", inst->handle);
    ev.title = webkit_web_view_get_title(view);
    ev.url = webkit_web_view_get_uri(view);
    bs_linux_emit(inst, &ev);
}

static gboolean bs_linux_context_menu(WebKitWebView *view,
                                      WebKitContextMenu *menu,
                                      WebKitHitTestResult *hit, gpointer data) {
    (void)view;
    (void)menu;
    (void)hit;
    (void)data;
    return TRUE; /* .NET: AreDefaultContextMenusEnabled = false */
}

static gboolean bs_linux_permission(WebKitWebView *view,
                                    WebKitPermissionRequest *request,
                                    gpointer data) {
    (void)view;
    (void)data;
    webkit_permission_request_deny(request);
    return TRUE;
}

static void bs_linux_process_terminated(WebKitWebView *view,
                                        WebKitWebProcessTerminationReason reason,
                                        gpointer data) {
    bs_linux_inst *inst = (bs_linux_inst *)data;
    bsw_event ev;
    (void)view;
    if (inst->dead) return;
    bsw_event_init(&ev, "process_failed", inst->handle);
    ev.has_code = 1;
    ev.code = (long long)reason;
    ev.success = 0;
    bs_linux_emit(inst, &ev);
}

static void bs_linux_script_message(WebKitUserContentManager *ucm,
                                    JSCValue *value, gpointer data) {
    bs_linux_inst *inst = (bs_linux_inst *)data;
    gchar *text;
    bsw_event ev;
    (void)ucm;
    if (inst->dead || !value) return;
    text = jsc_value_to_string(value);
    if (!text) return;
    bsw_event_init(&ev, "web_message", inst->handle);
    if (text[0] == '{' || text[0] == '[')
        ev.json_raw = text;
    else
        ev.message = text;
    bs_linux_emit(inst, &ev);
    g_free(text);
}

static gboolean bs_linux_close_request(GtkWindow *window, gpointer data) {
    bs_linux_inst *inst = (bs_linux_inst *)data;
    bsw_event ev;
    (void)window;
    if (!inst->dead) {
        bsw_event_init(&ev, "closed", inst->handle);
        bs_linux_emit(inst, &ev);
        gtk_widget_set_visible(inst->window, FALSE);
    }
    return TRUE; /* host owns destruction via bs_webview_destroy */
}

/* Tracker content filter (subresource blocking; the response-policy
 * check alone only sees navigations). Rules are url-filter regexes
 * over the same domain list as .NET. */
static void bs_linux_filter_saved(GObject *source, GAsyncResult *result,
                                  gpointer data) {
    bs_linux_inst *inst = (bs_linux_inst *)data;
    GError *error = NULL;
    WebKitUserContentFilter *filter =
        webkit_user_content_filter_store_save_finish(
            WEBKIT_USER_CONTENT_FILTER_STORE(source), result, &error);
    if (filter) {
        if (!inst->dead && inst->ucm)
            webkit_user_content_manager_add_filter(inst->ucm, filter);
        g_object_unref(filter);
    } else if (error) {
        if (!inst->dead) {
            bsw_event ev;
            bsw_event_init(&ev, "error", inst->handle);
            ev.message = error->message;
            ev.has_code = 1;
            ev.code = error->code;
            bs_linux_emit(inst, &ev);
        }
        g_error_free(error);
    }
    bs_linux_unref(inst);
}

static void bs_linux_install_tracker_filter(bs_linux_inst *inst) {
    GString *rules = g_string_new("[");
    size_t i;
    GBytes *bytes;
    char *store_path;
    /* Prefer the pattern list Blood put in config (it is wider than
     * the built-in .NET list); fall back to the built-in domains. */
    if (inst->cfg.tracker_patterns_raw[0]) {
        const char *cursor = inst->cfg.tracker_patterns_raw;
        char pattern[512];
        int first = 1;
        while (bsw_next_json_string(&cursor, pattern, sizeof(pattern))) {
            char host[256];
            int exact = 1;
            GString *re;
            const char *p;
            if (!bsw_pattern_host(pattern, host, sizeof(host), &exact))
                continue;
            re = g_string_new("^https?://");
            if (!exact) g_string_append(re, "([^/]+\\\\.)?");
            for (p = host; *p; p++) {
                if (*p == '.') g_string_append(re, "\\\\.");
                else g_string_append_c(re, *p);
            }
            g_string_append(re, "(/.*)?$");
            g_string_append_printf(
                rules,
                "%s{\"trigger\":{\"url-filter\":\"%s\"},"
                "\"action\":{\"type\":\"block\"}}",
                first ? "" : ",", re->str);
            first = 0;
            g_string_free(re, TRUE);
        }
        g_string_append(rules, "]");
        store_path = g_build_filename(inst->cfg.cache_dir[0]
                                          ? inst->cfg.cache_dir
                                          : inst->cfg.profile_dir,
                                      "content-filters", NULL);
        bs_linux_mkdir(store_path);
        inst->filter_store = webkit_user_content_filter_store_new(store_path);
        g_free(store_path);
        bytes = g_bytes_new(rules->str, rules->len);
        g_string_free(rules, TRUE);
        bs_linux_ref(inst);
        webkit_user_content_filter_store_save(inst->filter_store,
                                              "bluestar-trackers-v1", bytes,
                                              NULL, bs_linux_filter_saved,
                                              inst);
        g_bytes_unref(bytes);
        return;
    }
    for (i = 0;
         i < sizeof(bsw_tracker_domains) / sizeof(bsw_tracker_domains[0]);
         i++) {
        const char *d = bsw_tracker_domains[i];
        int exact = (d[0] == '=');
        GString *re = g_string_new("^https?://");
        const char *p;
        if (exact) d++;
        else g_string_append(re, "([^/]+\\\\.)?");
        for (p = d; *p; p++) {
            if (*p == '.') g_string_append(re, "\\\\.");
            else g_string_append_c(re, *p);
        }
        g_string_append(re, "(/.*)?$");
        g_string_append_printf(
            rules,
            "%s{\"trigger\":{\"url-filter\":\"%s\"},"
            "\"action\":{\"type\":\"block\"}}",
            i ? "," : "", re->str);
        g_string_free(re, TRUE);
    }
    g_string_append(rules, "]");
    store_path = g_build_filename(inst->cfg.cache_dir[0]
                                      ? inst->cfg.cache_dir
                                      : inst->cfg.profile_dir,
                                  "content-filters", NULL);
    bs_linux_mkdir(store_path);
    inst->filter_store = webkit_user_content_filter_store_new(store_path);
    g_free(store_path);
    bytes = g_bytes_new(rules->str, rules->len);
    g_string_free(rules, TRUE);
    bs_linux_ref(inst);
    webkit_user_content_filter_store_save(inst->filter_store,
                                          "bluestar-trackers-v1", bytes, NULL,
                                          bs_linux_filter_saved, inst);
    g_bytes_unref(bytes);
}

/* ------------------------- async command ctx ------------------------- */

typedef struct {
    bs_linux_inst *inst;
    unsigned long long request_id;
    int has_request_id;
    char name[256];
} bs_linux_async;

static void bs_linux_script_done(GObject *source, GAsyncResult *result,
                                 gpointer data) {
    bs_linux_async *ctx = (bs_linux_async *)data;
    GError *error = NULL;
    JSCValue *value = webkit_web_view_evaluate_javascript_finish(
        WEBKIT_WEB_VIEW(source), result, &error);
    bsw_event ev;
    bsw_event_init(&ev, "script_result", ctx->inst->handle);
    ev.request_id = ctx->request_id;
    ev.has_request_id = ctx->has_request_id;
    if (error) {
        ev.success = 0;
        ev.message = error->message;
        ev.has_code = 1;
        ev.code = error->code;
        ev.json_raw = "null";
        g_error_free(error);
    } else {
        gchar *json = value ? jsc_value_to_json(value, 0) : NULL;
        ev.success = 1;
        ev.json_raw = json ? json : "null";
        bs_linux_emit(ctx->inst, &ev);
        g_free(json);
        if (value) g_object_unref(value);
        bs_linux_unref(ctx->inst);
        free(ctx);
        return;
    }
    bs_linux_emit(ctx->inst, &ev);
    if (value) g_object_unref(value);
    bs_linux_unref(ctx->inst);
    free(ctx);
}

static void bs_linux_cookie_has_done(GObject *source, GAsyncResult *result,
                                     gpointer data) {
    bs_linux_async *ctx = (bs_linux_async *)data;
    GError *error = NULL;
    GList *cookies = webkit_cookie_manager_get_cookies_finish(
        WEBKIT_COOKIE_MANAGER(source), result, &error);
    bsw_event ev;
    int present = 0;
    GList *it;
    for (it = cookies; it; it = it->next) {
        SoupCookie *cookie = (SoupCookie *)it->data;
        if (cookie && soup_cookie_get_name(cookie) &&
            strcmp(soup_cookie_get_name(cookie), ctx->name) == 0)
            present = 1; /* value deliberately never read out */
    }
    if (cookies) soup_cookies_free(cookies);
    bsw_event_init(&ev, "cookie_has", ctx->inst->handle);
    ev.request_id = ctx->request_id;
    ev.has_request_id = ctx->has_request_id;
    ev.title = ctx->name;
    ev.present = present;
    ev.success = error ? 0 : 1;
    if (error) {
        ev.message = error->message;
        g_error_free(error);
    }
    bs_linux_emit(ctx->inst, &ev);
    bs_linux_unref(ctx->inst);
    free(ctx);
}

static void bs_linux_cookie_set_done(GObject *source, GAsyncResult *result,
                                     gpointer data) {
    bs_linux_async *ctx = (bs_linux_async *)data;
    GError *error = NULL;
    gboolean ok = webkit_cookie_manager_add_cookie_finish(
        WEBKIT_COOKIE_MANAGER(source), result, &error);
    if (!ok && error) {
        bsw_event ev;
        bsw_event_init(&ev, "error", ctx->inst->handle);
        ev.message = error->message;
        ev.has_code = 1;
        ev.code = error->code;
        bs_linux_emit(ctx->inst, &ev);
        g_error_free(error);
    }
    bs_linux_unref(ctx->inst);
    free(ctx);
}

/* ------------------------- ABI ------------------------- */

int32_t bs_webview_available(const char *config_json) {
    bsw_config cfg;
    if (config_json && config_json[0] &&
        !bsw_config_parse(config_json, &cfg)) {
        bsw_errorf(bs_linux_error, sizeof(bs_linux_error),
                   "invalid webview config JSON");
        return -1;
    }
    if (!bs_linux_ensure_gtk()) return 0;
    return 1;
}

const char *bs_webview_version(void) {
    static char version[64];
    snprintf(version, sizeof(version), "webkitgtk-%u.%u.%u",
             webkit_get_major_version(), webkit_get_minor_version(),
             webkit_get_micro_version());
    return version;
}

uint64_t bs_webview_create(const char *config_json, bs_webview_event_cb cb,
                           uint64_t user_data) {
    bs_linux_inst *inst;
    WebKitSettings *settings;
    WebKitUserScript *script;
    WebKitCookieManager *cookies;
    char cookie_file[4096];
    bsw_event ev;
    int a, r, g, b;

    inst = (bs_linux_inst *)calloc(1, sizeof(*inst));
    if (!inst) {
        bsw_errorf(bs_linux_error, sizeof(bs_linux_error), "out of memory");
        return 0;
    }
    if (!bsw_config_parse(config_json, &inst->cfg)) {
        bsw_errorf(bs_linux_error, sizeof(bs_linux_error),
                   "invalid webview config JSON");
        free(inst);
        return 0;
    }
    if (!bs_linux_ensure_gtk()) {
        free(inst);
        return 0;
    }
    inst->refs = 1;
    inst->cb = cb;
    inst->user_data = user_data;
    inst->handle = bs_linux_next_handle++;

    if (!inst->cfg.profile_dir[0]) {
        snprintf(inst->cfg.profile_dir, sizeof(inst->cfg.profile_dir),
                 "%s/bluestar/webview-profile", g_get_user_data_dir());
    }
    if (!inst->cfg.cache_dir[0]) {
        snprintf(inst->cfg.cache_dir, sizeof(inst->cfg.cache_dir), "%s/cache",
                 inst->cfg.profile_dir);
    }
    bs_linux_mkdir(inst->cfg.profile_dir);
    bs_linux_mkdir(inst->cfg.cache_dir);
    if (inst->cfg.download_dir[0]) bs_linux_mkdir(inst->cfg.download_dir);

    inst->session = webkit_network_session_new(inst->cfg.profile_dir,
                                               inst->cfg.cache_dir);
    cookies = webkit_network_session_get_cookie_manager(inst->session);
    snprintf(cookie_file, sizeof(cookie_file), "%s/cookies.sqlite",
             inst->cfg.profile_dir);
    webkit_cookie_manager_set_persistent_storage(
        cookies, cookie_file, WEBKIT_COOKIE_PERSISTENT_STORAGE_SQLITE);
    webkit_cookie_manager_set_accept_policy(
        cookies, WEBKIT_COOKIE_POLICY_ACCEPT_ALWAYS);
    g_signal_connect(inst->session, "download-started",
                     G_CALLBACK(bs_linux_download_started), inst);

    inst->ucm = webkit_user_content_manager_new();
    webkit_user_content_manager_register_script_message_handler(
        inst->ucm, "bluestar", NULL);
    g_signal_connect(inst->ucm, "script-message-received::bluestar",
                     G_CALLBACK(bs_linux_script_message), inst);
    script = webkit_user_script_new(
        inst->cfg.bridge_script[0] ? inst->cfg.bridge_script
                                   : bsw_bridge_js_linux,
        WEBKIT_USER_CONTENT_INJECT_TOP_FRAME,
        WEBKIT_USER_SCRIPT_INJECT_AT_DOCUMENT_START, NULL, NULL);
    webkit_user_content_manager_add_script(inst->ucm, script);
    webkit_user_script_unref(script);
    if (inst->cfg.block_trackers) bs_linux_install_tracker_filter(inst);

    inst->view = WEBKIT_WEB_VIEW(g_object_new(
        WEBKIT_TYPE_WEB_VIEW, "network-session", inst->session,
        "user-content-manager", inst->ucm, NULL));
    settings = webkit_web_view_get_settings(inst->view);
    webkit_settings_set_enable_developer_extras(settings, FALSE);
    webkit_settings_set_enable_javascript(settings, TRUE);
    webkit_settings_set_javascript_can_open_windows_automatically(settings,
                                                                  FALSE);
    webkit_settings_set_hardware_acceleration_policy(
        settings, WEBKIT_HARDWARE_ACCELERATION_POLICY_ON_DEMAND);
    if (inst->cfg.user_agent[0])
        webkit_settings_set_user_agent(settings, inst->cfg.user_agent);
    if (bsw_parse_color(inst->cfg.background_color, &a, &r, &g, &b)) {
        GdkRGBA color = {r / 255.0, g / 255.0, b / 255.0, a / 255.0};
        webkit_web_view_set_background_color(inst->view, &color);
    }
    g_signal_connect(inst->view, "decide-policy",
                     G_CALLBACK(bs_linux_decide_policy), inst);
    g_signal_connect(inst->view, "create", G_CALLBACK(bs_linux_create_window),
                     inst);
    g_signal_connect(inst->view, "load-changed",
                     G_CALLBACK(bs_linux_load_changed), inst);
    g_signal_connect(inst->view, "load-failed",
                     G_CALLBACK(bs_linux_load_failed), inst);
    g_signal_connect(inst->view, "notify::uri",
                     G_CALLBACK(bs_linux_notify_uri), inst);
    g_signal_connect(inst->view, "notify::title",
                     G_CALLBACK(bs_linux_notify_title), inst);
    g_signal_connect(inst->view, "context-menu",
                     G_CALLBACK(bs_linux_context_menu), inst);
    g_signal_connect(inst->view, "permission-request",
                     G_CALLBACK(bs_linux_permission), inst);
    g_signal_connect(inst->view, "web-process-terminated",
                     G_CALLBACK(bs_linux_process_terminated), inst);

    inst->window = gtk_window_new();
    gtk_window_set_title(GTK_WINDOW(inst->window), inst->cfg.title);
    gtk_window_set_default_size(GTK_WINDOW(inst->window), inst->cfg.width,
                                inst->cfg.height);
    gtk_widget_set_size_request(GTK_WIDGET(inst->view), inst->cfg.width,
                                inst->cfg.height);
    gtk_window_set_child(GTK_WINDOW(inst->window), GTK_WIDGET(inst->view));
    g_signal_connect(inst->window, "close-request",
                     G_CALLBACK(bs_linux_close_request), inst);

    inst->next = bs_linux_list;
    bs_linux_list = inst;

    if (inst->cfg.visible) gtk_window_present(GTK_WINDOW(inst->window));

    bsw_event_init(&ev, "ready", inst->handle);
    bs_linux_emit(inst, &ev);

    if (inst->cfg.initial_url[0])
        bs_linux_navigate_internal(inst, inst->cfg.initial_url, 1);
    return inst->handle;
}

int32_t bs_webview_destroy(uint64_t handle) {
    bs_linux_inst *inst = bs_linux_find(handle);
    bs_linux_inst **link;
    bsw_event ev;
    if (!inst) {
        bsw_errorf(bs_linux_error, sizeof(bs_linux_error),
                   "unknown handle %llu", (unsigned long long)handle);
        return BS_WEBVIEW_INVALID;
    }
    for (link = &bs_linux_list; *link; link = &(*link)->next) {
        if (*link == inst) {
            *link = inst->next;
            break;
        }
    }
    bsw_event_init(&ev, "closed", inst->handle);
    bs_linux_emit(inst, &ev);
    inst->dead = 1;
    if (inst->window) {
        g_signal_handlers_disconnect_by_data(inst->window, inst);
        gtk_window_destroy(GTK_WINDOW(inst->window));
        inst->window = NULL;
        inst->view = NULL; /* owned by the window */
    }
    if (inst->session) {
        g_signal_handlers_disconnect_by_data(inst->session, inst);
        g_object_unref(inst->session);
        inst->session = NULL;
    }
    if (inst->ucm) {
        g_signal_handlers_disconnect_by_data(inst->ucm, inst);
        g_object_unref(inst->ucm);
        inst->ucm = NULL;
    }
    if (inst->filter_store) {
        g_object_unref(inst->filter_store);
        inst->filter_store = NULL;
    }
    bs_linux_unref(inst);
    return BS_WEBVIEW_OK;
}

int32_t bs_webview_navigate(uint64_t handle, const char *url) {
    bs_linux_inst *inst = bs_linux_find(handle);
    if (!inst) {
        bsw_errorf(bs_linux_error, sizeof(bs_linux_error),
                   "unknown handle %llu", (unsigned long long)handle);
        return BS_WEBVIEW_INVALID;
    }
    return bs_linux_navigate_internal(inst, url, 1);
}

int32_t bs_webview_command(uint64_t handle, const char *command_json) {
    bs_linux_inst *inst = bs_linux_find(handle);
    char command[64];
    if (!inst) {
        bsw_errorf(bs_linux_error, sizeof(bs_linux_error),
                   "unknown handle %llu", (unsigned long long)handle);
        return BS_WEBVIEW_INVALID;
    }
    if (!command_json ||
        !bsw_json_string(command_json, "command", command, sizeof(command))) {
        bsw_errorf(bs_linux_error, sizeof(bs_linux_error),
                   "command JSON without \"command\"");
        return BS_WEBVIEW_INVALID;
    }

    if (strcmp(command, "back") == 0) {
        if (webkit_web_view_can_go_back(inst->view))
            webkit_web_view_go_back(inst->view);
        return BS_WEBVIEW_OK;
    }
    if (strcmp(command, "forward") == 0) {
        if (webkit_web_view_can_go_forward(inst->view))
            webkit_web_view_go_forward(inst->view);
        return BS_WEBVIEW_OK;
    }
    if (strcmp(command, "reload") == 0) {
        webkit_web_view_reload(inst->view);
        return BS_WEBVIEW_OK;
    }
    if (strcmp(command, "stop") == 0) {
        webkit_web_view_stop_loading(inst->view);
        return BS_WEBVIEW_OK;
    }
    if (strcmp(command, "focus") == 0) {
        gtk_window_present(GTK_WINDOW(inst->window));
        gtk_widget_grab_focus(GTK_WIDGET(inst->view));
        return BS_WEBVIEW_OK;
    }
    if (strcmp(command, "clear_cookies") == 0) {
        WebKitCookieManager *cookies =
            webkit_network_session_get_cookie_manager(inst->session);
        webkit_cookie_manager_delete_all_cookies(cookies);
        return BS_WEBVIEW_OK;
    }
    if (strcmp(command, "set_visible") == 0) {
        int visible;
        if (!bsw_json_bool(command_json, "visible", &visible))
            return BS_WEBVIEW_INVALID;
        inst->cfg.visible = visible;
        if (visible) gtk_window_present(GTK_WINDOW(inst->window));
        else gtk_widget_set_visible(inst->window, FALSE);
        return BS_WEBVIEW_OK;
    }
    if (strcmp(command, "set_bounds") == 0) {
        long long v;
        int visible;
        if (bsw_json_int(command_json, "width", &v) && v > 0)
            inst->cfg.width = (int)v;
        if (bsw_json_int(command_json, "height", &v) && v > 0)
            inst->cfg.height = (int)v;
        /* x/y: GTK4 top-levels cannot be positioned (Wayland). */
        gtk_window_set_default_size(GTK_WINDOW(inst->window), inst->cfg.width,
                                    inst->cfg.height);
        gtk_widget_set_size_request(GTK_WIDGET(inst->view), inst->cfg.width,
                                    inst->cfg.height);
        if (bsw_json_bool(command_json, "visible", &visible)) {
            inst->cfg.visible = visible;
            if (visible) gtk_window_present(GTK_WINDOW(inst->window));
            else gtk_widget_set_visible(inst->window, FALSE);
        }
        return BS_WEBVIEW_OK;
    }
    if (strcmp(command, "set_low_memory") == 0) {
        int enabled;
        if (!bsw_json_bool(command_json, "enabled", &enabled))
            return BS_WEBVIEW_INVALID;
        if (enabled && !inst->low_memory) {
            const char *uri = webkit_web_view_get_uri(inst->view);
            /* WebKitGTK has no MemoryUsageTargetLevel: hide + blank,
             * restoring the URL on disable. Page state is lost. */
            if (uri && strcmp(uri, "about:blank") != 0)
                bsw_copy(inst->saved_url, sizeof(inst->saved_url), uri);
            inst->low_memory = 1;
            inst->suppress_blank_events = 1;
            gtk_widget_set_visible(inst->window, FALSE);
            webkit_web_view_load_uri(inst->view, "about:blank");
        } else if (!enabled && inst->low_memory) {
            inst->low_memory = 0;
            if (inst->cfg.visible)
                gtk_window_present(GTK_WINDOW(inst->window));
            if (inst->saved_url[0]) {
                /* Reloading the fixed mod page stays within policy;
                 * bypass fixed check for our own saved URL. */
                int was_fixed = inst->fixed_active;
                inst->fixed_active = 0;
                webkit_web_view_load_uri(inst->view, inst->saved_url);
                inst->fixed_active = was_fixed;
                inst->saved_url[0] = '\0';
            }
        }
        return BS_WEBVIEW_OK;
    }
    if (strcmp(command, "execute_script") == 0) {
        size_t cap = strlen(command_json) + 1;
        char *script = (char *)malloc(cap);
        bs_linux_async *ctx;
        int ok;
        if (!script) return BS_WEBVIEW_RUNTIME;
        ok = bsw_json_string(command_json, "script", script, cap);
        if (!ok) {
            free(script);
            return BS_WEBVIEW_INVALID;
        }
        ctx = (bs_linux_async *)calloc(1, sizeof(*ctx));
        if (!ctx) {
            free(script);
            return BS_WEBVIEW_RUNTIME;
        }
        ctx->inst = inst;
        bs_linux_ref(inst);
        ctx->has_request_id =
            bsw_json_request_id(command_json, &ctx->request_id);
        webkit_web_view_evaluate_javascript(inst->view, script, -1, NULL, NULL,
                                            NULL, bs_linux_script_done, ctx);
        free(script);
        return BS_WEBVIEW_OK;
    }
    if (strcmp(command, "post_message") == 0) {
        size_t cap = strlen(command_json) + 256;
        char *raw = (char *)malloc(cap);
        char *script = (char *)malloc(cap + 256);
        int rc = BS_WEBVIEW_INVALID;
        if (!raw || !script) {
            free(raw);
            free(script);
            return BS_WEBVIEW_RUNTIME;
        }
        if (bsw_post_message_payload(command_json, raw, cap) &&
            bsw_post_message_script(raw, script, cap + 256)) {
            webkit_web_view_evaluate_javascript(inst->view, script, -1, NULL,
                                                NULL, NULL, NULL, NULL);
            rc = BS_WEBVIEW_OK;
        }
        free(raw);
        free(script);
        return rc;
    }
    if (strcmp(command, "set_cookie") == 0) {
        char name[256], domain[512], path[512];
        size_t vcap = strlen(command_json) + 1;
        char *value = (char *)malloc(vcap);
        int secure = 0, http_only = 0;
        long long expires = 0;
        SoupCookie *cookie;
        bs_linux_async *ctx;
        WebKitCookieManager *cookies;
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
        cookie = soup_cookie_new(
            name, value, domain, path,
            expires > 0 ? (int)(expires - (long long)time(NULL)) : -1);
        free(value); /* value never logged or emitted */
        if (!cookie) return BS_WEBVIEW_RUNTIME;
        soup_cookie_set_secure(cookie, secure ? TRUE : FALSE);
        soup_cookie_set_http_only(cookie, http_only ? TRUE : FALSE);
        ctx = (bs_linux_async *)calloc(1, sizeof(*ctx));
        if (!ctx) {
            soup_cookie_free(cookie);
            return BS_WEBVIEW_RUNTIME;
        }
        ctx->inst = inst;
        bs_linux_ref(inst);
        cookies = webkit_network_session_get_cookie_manager(inst->session);
        webkit_cookie_manager_add_cookie(cookies, cookie, NULL,
                                         bs_linux_cookie_set_done, ctx);
        soup_cookie_free(cookie);
        return BS_WEBVIEW_OK;
    }
    if (strcmp(command, "cookie_has") == 0) {
        char uri[2048];
        bs_linux_async *ctx;
        WebKitCookieManager *cookies;
        if (!bsw_json_string(command_json, "uri", uri, sizeof(uri)) ||
            !uri[0])
            return BS_WEBVIEW_INVALID;
        ctx = (bs_linux_async *)calloc(1, sizeof(*ctx));
        if (!ctx) return BS_WEBVIEW_RUNTIME;
        ctx->inst = inst;
        bs_linux_ref(inst);
        ctx->has_request_id =
            bsw_json_request_id(command_json, &ctx->request_id);
        if (!bsw_json_string(command_json, "name", ctx->name,
                             sizeof(ctx->name)) ||
            !ctx->name[0]) {
            bs_linux_unref(inst);
            free(ctx);
            return BS_WEBVIEW_INVALID;
        }
        cookies = webkit_network_session_get_cookie_manager(inst->session);
        webkit_cookie_manager_get_cookies(cookies, uri, NULL,
                                          bs_linux_cookie_has_done, ctx);
        return BS_WEBVIEW_OK;
    }

    bsw_errorf(bs_linux_error, sizeof(bs_linux_error), "unknown command: %s",
               command);
    return BS_WEBVIEW_INVALID;
}

int32_t bs_webview_pump(uint64_t handle) {
    bs_linux_inst *inst = bs_linux_find(handle);
    int i;
    if (!inst) {
        bsw_errorf(bs_linux_error, sizeof(bs_linux_error),
                   "unknown handle %llu", (unsigned long long)handle);
        return BS_WEBVIEW_INVALID;
    }
    /* The GLib default main context is process-wide; pumping one
     * handle drains work for all of them (documented). Bounded so a
     * busy page cannot starve the host loop forever. */
    for (i = 0; i < 200 && g_main_context_pending(NULL); i++)
        g_main_context_iteration(NULL, FALSE);
    return BS_WEBVIEW_OK;
}

const char *bs_webview_last_error(void) { return bs_linux_error; }

#endif /* BS_WEBVIEW_LINUX_REAL */
