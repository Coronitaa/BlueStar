/* bs_webview_stub.c - honest no-backend implementation.
 *
 * Symbol ownership (exactly one TU provides the bs_webview_* symbols):
 *   - Standalone (macOS / unknown OS / verification builds): compile
 *     this file with -DBS_WEBVIEW_STUB_STANDALONE.
 *   - Windows/Linux without backend headers: bs_webview_windows.c /
 *     bs_webview_linux.c define BS_WEBVIEW_STUB_INCLUDED (and a reason)
 *     and #include this file, so the platform TU itself is the stub.
 *   - Compiled with neither macro this file is an empty TU, so listing
 *     it next to a real platform TU can never duplicate symbols.
 * package.blood should therefore list ONLY the platform .c per OS
 * (plus this file only for other OSes); see docs/WEBVIEW2_BRIDGE.md.
 */
#include "bs_webview_common.h"

#if defined(BS_WEBVIEW_STUB_STANDALONE) || defined(BS_WEBVIEW_STUB_INCLUDED)

#ifndef BS_WEBVIEW_STUB_REASON
#define BS_WEBVIEW_STUB_REASON                                                 \
    "webview backend not compiled in (stub): no WebView2/WebKitGTK headers "   \
    "were available at build time"
#endif

static BS_WEBVIEW_THREAD_LOCAL char bs_stub_error[512] = BS_WEBVIEW_STUB_REASON;

int32_t bs_webview_available(const char *config_json) {
    bsw_config cfg;
    if (config_json && config_json[0] &&
        !bsw_config_parse(config_json, &cfg)) {
        bsw_errorf(bs_stub_error, sizeof(bs_stub_error),
                   "invalid webview config JSON");
        return -1;
    }
    bsw_errorf(bs_stub_error, sizeof(bs_stub_error), "%s",
               BS_WEBVIEW_STUB_REASON);
    return 0;
}

const char *bs_webview_version(void) { return "stub"; }

uint64_t bs_webview_create(const char *config_json, bs_webview_event_cb cb,
                           uint64_t user_data) {
    bsw_config cfg;
    (void)cb;
    (void)user_data;
    if (!bsw_config_parse(config_json, &cfg)) {
        bsw_errorf(bs_stub_error, sizeof(bs_stub_error),
                   "invalid webview config JSON");
        return 0;
    }
    bsw_errorf(bs_stub_error, sizeof(bs_stub_error), "%s",
               BS_WEBVIEW_STUB_REASON);
    return 0;
}

static int32_t bs_stub_unavailable(uint64_t handle) {
    if (handle == 0) {
        bsw_errorf(bs_stub_error, sizeof(bs_stub_error), "invalid handle 0");
        return BS_WEBVIEW_INVALID;
    }
    bsw_errorf(bs_stub_error, sizeof(bs_stub_error), "%s",
               BS_WEBVIEW_STUB_REASON);
    return BS_WEBVIEW_UNAVAILABLE;
}

int32_t bs_webview_destroy(uint64_t handle) {
    return bs_stub_unavailable(handle);
}

int32_t bs_webview_navigate(uint64_t handle, const char *url) {
    if (!url || !url[0]) {
        bsw_errorf(bs_stub_error, sizeof(bs_stub_error), "empty url");
        return BS_WEBVIEW_INVALID;
    }
    return bs_stub_unavailable(handle);
}

int32_t bs_webview_command(uint64_t handle, const char *command_json) {
    if (!command_json || !command_json[0]) {
        bsw_errorf(bs_stub_error, sizeof(bs_stub_error), "empty command");
        return BS_WEBVIEW_INVALID;
    }
    return bs_stub_unavailable(handle);
}

int32_t bs_webview_pump(uint64_t handle) {
    return bs_stub_unavailable(handle);
}

const char *bs_webview_last_error(void) { return bs_stub_error; }

#endif /* BS_WEBVIEW_STUB_STANDALONE || BS_WEBVIEW_STUB_INCLUDED */
