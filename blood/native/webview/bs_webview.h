/* bs_webview.h - BlueStar native webview shim, exact C ABI (via N).
 *
 * One implementation TU is linked per OS:
 *   Windows: bs_webview_windows.c (WebView2 COM, COBJMACROS)
 *   Linux:   bs_webview_linux.c   (WebKitGTK 6.0 + GTK4)
 *   other:   bs_webview_stub.c    (compiled with BS_WEBVIEW_STUB_STANDALONE)
 * The platform TU includes the stub itself when its backend headers are
 * missing, so stub + platform must never both provide symbols; see
 * docs/WEBVIEW2_BRIDGE.md for how package.blood must declare c_sources.
 *
 * Threading: every call and every callback happens on the thread that
 * created the handle and pumps it (bs_webview_pump). The callback must
 * not destroy the handle re-entrantly; queue that for after pump returns.
 * event_json is only valid for the duration of the callback.
 *
 * Config JSON (all fields optional unless noted):
 *   version (number, currently 1), surface ("store"|"workshop"|"nexus"|
 *   "mod_page"), title, profile_dir, cache_dir, download_dir, initial_url,
 *   parent_handle (number; Win32 HWND as integer, 0 = own window),
 *   x, y, width, height, visible (bool), block_trackers (bool, default
 *   true), game_domain (Nexus), fixed_url (mod_page), download_mode
 *   ("block"|"handle"|"default"; default: mod_page=block, nexus=handle,
 *   else default), browser_executable_folder, additional_browser_arguments,
 *   language, user_agent, background_color ("#RRGGBB"/"#AARRGGBB" or
 *   numeric ARGB), plus optional tracker_patterns (string array),
 *   bridge_script and slow_download_script injected/run by the shim.
 *
 * Command JSON: {"command":"back|forward|reload|stop|focus|clear_cookies"}
 *   execute_script {script, request_id}, post_message {json},
 *   set_bounds {x,y,width,height,visible}, set_visible {visible},
 *   set_low_memory {enabled},
 *   set_cookie {name,value,domain,path,secure,http_only,expires_unix},
 *   cookie_has {uri,name,request_id}.
 *
 * Event JSON (callback): kind is one of ready, navigation_starting,
 *   navigation_completed, source_changed, title_changed,
 *   new_window_requested, external_scheme, nxm_captured, download_started,
 *   download_progress, download_completed, download_interrupted,
 *   web_message, script_result, cookie_has, process_failed, closed, error.
 *   Optional fields: handle, url, title, message, code, request_id, path,
 *   bytes_received, total_bytes, success, present, json, scheme,
 *   game_domain, mod_id, file_id, manual_url. request_id/mod_id/file_id
 *   are numbers; json is a string holding JSON text. post_message
 *   accepts json as a string of JSON text or a raw JSON value.
 *   Secrets rule: nxm tokens and cookie values are NEVER emitted; an
 *   nxm_captured event carries only game_domain/mod_id/file_id/manual_url.
 */
#ifndef BS_WEBVIEW_H
#define BS_WEBVIEW_H

#include <stdint.h>

#if defined(_MSC_VER)
#define BS_WEBVIEW_THREAD_LOCAL __declspec(thread)
#else
#define BS_WEBVIEW_THREAD_LOCAL _Thread_local
#endif

#ifdef __cplusplus
extern "C" {
#endif

typedef void (*bs_webview_event_cb)(const char *event_json, uint64_t user_data);

/* Command/navigate/destroy/pump return codes. */
#define BS_WEBVIEW_OK 0
#define BS_WEBVIEW_UNAVAILABLE 1
#define BS_WEBVIEW_INVALID 2
#define BS_WEBVIEW_RUNTIME 3
#define BS_WEBVIEW_NOT_READY 4

/* 1 = backend usable, 0 = not available, -1 = error (see last_error).
 * config_json may be NULL; when given, browser_executable_folder /
 * profile_dir from it are honoured for the probe where applicable. */
int32_t bs_webview_available(const char *config_json);

/* Static string, never NULL: runtime version, "webkitgtk-x.y.z", or
 * "stub" / "unavailable" when no backend is compiled in / found. */
const char *bs_webview_version(void);

/* 0 on failure (see last_error). Creation is asynchronous on Windows:
 * the handle exists immediately, commands return BS_WEBVIEW_NOT_READY
 * until the "ready" event, and an "error" event + closed handle state
 * follows if environment/controller creation fails. On Linux creation
 * is synchronous and "ready" fires before create returns... except the
 * callback only runs inside create/pump on the caller's thread. */
uint64_t bs_webview_create(const char *config_json, bs_webview_event_cb cb,
                           uint64_t user_data);

int32_t bs_webview_destroy(uint64_t handle);
int32_t bs_webview_navigate(uint64_t handle, const char *url);
int32_t bs_webview_command(uint64_t handle, const char *command_json);

/* Drain pending OS messages / GLib main-context work for this handle.
 * Call regularly from the host UI loop; returns BS_WEBVIEW_* codes. */
int32_t bs_webview_pump(uint64_t handle);

/* Static buffer, overwritten by the next failing call on this thread. */
const char *bs_webview_last_error(void);

#ifdef __cplusplus
}
#endif

#endif /* BS_WEBVIEW_H */
