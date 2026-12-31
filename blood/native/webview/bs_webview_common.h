/* bs_webview_common.h - header-only C11 helpers shared by every backend.
 *
 * Minimal JSON extraction (flat objects produced by our own Blood host,
 * not a general parser: keys are found by scanning for "key" then ':',
 * so a string *value* containing the quoted key text could shadow the
 * real field; Blood generates config/command JSON, never the page),
 * JSON escaping / event building, and the navigation policy mirrored
 * from the .NET app (NexusBrowserPanel.IsAllowedNexusUrl, nxm capture,
 * nmm=1 -> nmm=0 rewrite, mod_page fixed page, tracker host list from
 * WebView2AvailabilityService.TrackerFilterPatterns).
 *
 * Everything is static inline: including this in several TUs is safe,
 * but each backend is still a single TU by design.
 */
#ifndef BS_WEBVIEW_COMMON_H
#define BS_WEBVIEW_COMMON_H

#include "bs_webview.h"

#include <stdarg.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

/* ------------------------------------------------------------------ */
/* Small string helpers                                               */
/* ------------------------------------------------------------------ */

static inline int bsw_ascii_lower(int c) {
    return (c >= 'A' && c <= 'Z') ? c + ('a' - 'A') : c;
}

static inline int bsw_str_ieq(const char *a, const char *b) {
    if (!a || !b) return 0;
    while (*a && *b) {
        if (bsw_ascii_lower((unsigned char)*a) !=
            bsw_ascii_lower((unsigned char)*b))
            return 0;
        a++;
        b++;
    }
    return *a == *b;
}

static inline int bsw_starts_with_i(const char *s, const char *prefix) {
    if (!s || !prefix) return 0;
    while (*prefix) {
        if (bsw_ascii_lower((unsigned char)*s) !=
            bsw_ascii_lower((unsigned char)*prefix))
            return 0;
        s++;
        prefix++;
    }
    return 1;
}

static inline int bsw_contains_i(const char *haystack, const char *needle) {
    size_t n;
    if (!haystack || !needle) return 0;
    n = strlen(needle);
    if (n == 0) return 1;
    for (; *haystack; haystack++) {
        size_t i = 0;
        while (i < n && haystack[i] &&
               bsw_ascii_lower((unsigned char)haystack[i]) ==
                   bsw_ascii_lower((unsigned char)needle[i]))
            i++;
        if (i == n) return 1;
    }
    return 0;
}

static inline void bsw_copy(char *dst, size_t cap, const char *src) {
    size_t i = 0;
    if (!dst || cap == 0) return;
    if (src) {
        while (src[i] && i + 1 < cap) {
            dst[i] = src[i];
            i++;
        }
    }
    dst[i] = '\0';
}

static inline void bsw_lower(char *s) {
    for (; s && *s; s++) *s = (char)bsw_ascii_lower((unsigned char)*s);
}

/* ------------------------------------------------------------------ */
/* Minimal JSON extraction                                            */
/* ------------------------------------------------------------------ */

/* Pointer just past ':' for "key", or NULL. */
static inline const char *bsw_json_find(const char *json, const char *key) {
    char pat[96];
    size_t klen;
    const char *p;
    if (!json || !key) return NULL;
    klen = strlen(key);
    if (klen + 3 > sizeof(pat)) return NULL;
    pat[0] = '"';
    memcpy(pat + 1, key, klen);
    pat[klen + 1] = '"';
    pat[klen + 2] = '\0';
    p = json;
    while ((p = strstr(p, pat)) != NULL) {
        const char *q = p + klen + 2;
        while (*q == ' ' || *q == '\t' || *q == '\n' || *q == '\r') q++;
        if (*q == ':') {
            q++;
            while (*q == ' ' || *q == '\t' || *q == '\n' || *q == '\r') q++;
            return q;
        }
        p += klen + 2;
    }
    return NULL;
}

static inline void bsw_utf8_encode(char *dst, size_t cap, size_t *len,
                                   unsigned cp) {
    char tmp[4];
    int n = 0, i;
    if (cp < 0x80) {
        tmp[n++] = (char)cp;
    } else if (cp < 0x800) {
        tmp[n++] = (char)(0xC0 | (cp >> 6));
        tmp[n++] = (char)(0x80 | (cp & 0x3F));
    } else if (cp < 0x10000) {
        tmp[n++] = (char)(0xE0 | (cp >> 12));
        tmp[n++] = (char)(0x80 | ((cp >> 6) & 0x3F));
        tmp[n++] = (char)(0x80 | (cp & 0x3F));
    } else {
        tmp[n++] = (char)(0xF0 | (cp >> 18));
        tmp[n++] = (char)(0x80 | ((cp >> 12) & 0x3F));
        tmp[n++] = (char)(0x80 | ((cp >> 6) & 0x3F));
        tmp[n++] = (char)(0x80 | (cp & 0x3F));
    }
    for (i = 0; i < n; i++) {
        if (*len + 1 < cap) dst[*len] = tmp[i];
        (*len)++;
    }
}

static inline int bsw_hex4(const char *p, unsigned *out) {
    unsigned v = 0;
    int i;
    for (i = 0; i < 4; i++) {
        char c = p[i];
        v <<= 4;
        if (c >= '0' && c <= '9') v |= (unsigned)(c - '0');
        else if (c >= 'a' && c <= 'f') v |= (unsigned)(c - 'a' + 10);
        else if (c >= 'A' && c <= 'F') v |= (unsigned)(c - 'A' + 10);
        else return 0;
    }
    *out = v;
    return 1;
}

/* Parse a JSON string at p (must point at '"') into dst (UTF-8).
 * Returns 1 on success. Truncates silently at cap-1. */
static inline int bsw_json_parse_string(const char *p, char *dst, size_t cap) {
    size_t len = 0;
    if (!p || *p != '"' || !dst || cap == 0) return 0;
    p++;
    while (*p && *p != '"') {
        unsigned char c = (unsigned char)*p++;
        if (c == '\\' && *p) {
            char e = *p++;
            switch (e) {
            case '"': c = '"'; break;
            case '\\': c = '\\'; break;
            case '/': c = '/'; break;
            case 'b': c = '\b'; break;
            case 'f': c = '\f'; break;
            case 'n': c = '\n'; break;
            case 'r': c = '\r'; break;
            case 't': c = '\t'; break;
            case 'u': {
                unsigned cp;
                if (!bsw_hex4(p, &cp)) return 0;
                p += 4;
                if (cp >= 0xD800 && cp <= 0xDBFF && p[0] == '\\' &&
                    p[1] == 'u') {
                    unsigned lo;
                    if (bsw_hex4(p + 2, &lo) && lo >= 0xDC00 && lo <= 0xDFFF) {
                        cp = 0x10000 + ((cp - 0xD800) << 10) + (lo - 0xDC00);
                        p += 6;
                    }
                }
                bsw_utf8_encode(dst, cap, &len, cp);
                continue;
            }
            default: c = (unsigned char)e; break;
            }
        }
        if (len + 1 < cap) dst[len] = (char)c;
        len++;
    }
    if (*p != '"') return 0;
    dst[len < cap ? len : cap - 1] = '\0';
    return 1;
}

static inline int bsw_json_string(const char *json, const char *key, char *dst,
                                  size_t cap) {
    const char *p = bsw_json_find(json, key);
    if (!p) return 0;
    return bsw_json_parse_string(p, dst, cap);
}

static inline int bsw_json_number(const char *json, const char *key,
                                  double *out) {
    const char *p = bsw_json_find(json, key);
    char *end = NULL;
    double v;
    if (!p || !out) return 0;
    v = strtod(p, &end);
    if (end == p) return 0;
    *out = v;
    return 1;
}

static inline int bsw_json_int(const char *json, const char *key,
                               long long *out) {
    double v;
    if (!bsw_json_number(json, key, &v)) return 0;
    *out = (long long)v;
    return 1;
}

static inline int bsw_json_bool(const char *json, const char *key, int *out) {
    const char *p = bsw_json_find(json, key);
    if (!p || !out) return 0;
    if (strncmp(p, "true", 4) == 0) { *out = 1; return 1; }
    if (strncmp(p, "false", 5) == 0) { *out = 0; return 1; }
    return 0;
}

/* Copy the raw JSON value for key verbatim (object/array/string/number/
 * bool/null), balancing brackets and honouring strings. Used for
 * post_message {json} so the page receives exactly what Blood sent. */
static inline int bsw_json_raw(const char *json, const char *key, char *dst,
                               size_t cap) {
    const char *p = bsw_json_find(json, key);
    const char *start;
    int depth = 0, in_str = 0, esc = 0;
    size_t len;
    if (!p || !dst || cap == 0) return 0;
    start = p;
    if (*p == '"') {
        p++;
        while (*p && (*p != '"' || esc)) {
            esc = (!esc && *p == '\\');
            p++;
        }
        if (*p == '"') p++;
    } else if (*p == '{' || *p == '[') {
        while (*p) {
            char c = *p++;
            if (in_str) {
                if (esc) esc = 0;
                else if (c == '\\') esc = 1;
                else if (c == '"') in_str = 0;
            } else if (c == '"') in_str = 1;
            else if (c == '{' || c == '[') depth++;
            else if (c == '}' || c == ']') {
                depth--;
                if (depth == 0) break;
            }
        }
        if (depth != 0) return 0;
    } else {
        while (*p && *p != ',' && *p != '}' && *p != ']' && *p != ' ' &&
               *p != '\t' && *p != '\n' && *p != '\r')
            p++;
    }
    len = (size_t)(p - start);
    if (len == 0 || len + 1 > cap) return 0;
    memcpy(dst, start, len);
    dst[len] = '\0';
    return 1;
}

/* request_id travels as a JSON number (Blood u64); accept a numeric
 * string too so hand-written commands keep working. */
static inline int bsw_json_request_id(const char *json,
                                      unsigned long long *out) {
    long long v;
    char buf[32];
    if (bsw_json_int(json, "request_id", &v) && v >= 0) {
        *out = (unsigned long long)v;
        return 1;
    }
    if (bsw_json_string(json, "request_id", buf, sizeof(buf)) && buf[0]) {
        *out = strtoull(buf, NULL, 10);
        return 1;
    }
    return 0;
}

/* Iterate the string elements of a raw JSON array (config
 * tracker_patterns). *cursor starts at the array text; each call
 * fills dst and advances, returning 0 at the end. */
static inline int bsw_next_json_string(const char **cursor, char *dst,
                                       size_t cap) {
    const char *p = *cursor;
    if (!p) return 0;
    while (*p && *p != '"' && *p != ']') p++;
    if (*p != '"') {
        *cursor = p;
        return 0;
    }
    if (!bsw_json_parse_string(p, dst, cap)) return 0;
    p++;
    while (*p && *p != '"') {
        if (*p == '\\' && p[1]) p++;
        p++;
    }
    if (*p == '"') p++;
    *cursor = p;
    return 1;
}

/* Host part of a WebView2-style filter pattern: wildcard-host
 * patterns give the domain (subdomain match), plain-host patterns
 * give the host (exact match). */
static inline int bsw_pattern_host(const char *pattern, char *host, size_t cap,
                                   int *exact) {
    const char *p = strstr(pattern, "://");
    const char *end;
    size_t n;
    if (!p) return 0;
    p += 3;
    *exact = 1;
    if (p[0] == '*' && p[1] == '.') {
        *exact = 0;
        p += 2;
    }
    end = p;
    while (*end && *end != '/' && *end != ':') end++;
    n = (size_t)(end - p);
    if (n == 0 || n + 1 > cap) return 0;
    memcpy(host, p, n);
    host[n] = '\0';
    bsw_lower(host);
    return 1;
}

/* ------------------------------------------------------------------ */
/* JSON building / events                                             */
/* ------------------------------------------------------------------ */

typedef struct {
    char *p;
    size_t cap;
    size_t len;
    int overflow;
} bsw_buf;

static inline void bsw_buf_putn(bsw_buf *b, const char *s, size_t n) {
    if (b->len + n + 1 > b->cap) {
        b->overflow = 1;
        n = (b->cap > b->len + 1) ? (b->cap - b->len - 1) : 0;
    }
    if (n) memcpy(b->p + b->len, s, n);
    b->len += n;
    if (b->cap) b->p[b->len] = '\0';
}

static inline void bsw_buf_puts(bsw_buf *b, const char *s) {
    if (s) bsw_buf_putn(b, s, strlen(s));
}

static inline void bsw_buf_escaped(bsw_buf *b, const char *s) {
    const unsigned char *p = (const unsigned char *)(s ? s : "");
    bsw_buf_puts(b, "\"");
    for (; *p; p++) {
        char tmp[8];
        switch (*p) {
        case '"': bsw_buf_puts(b, "\\\""); break;
        case '\\': bsw_buf_puts(b, "\\\\"); break;
        case '\b': bsw_buf_puts(b, "\\b"); break;
        case '\f': bsw_buf_puts(b, "\\f"); break;
        case '\n': bsw_buf_puts(b, "\\n"); break;
        case '\r': bsw_buf_puts(b, "\\r"); break;
        case '\t': bsw_buf_puts(b, "\\t"); break;
        default:
            if (*p < 0x20) {
                snprintf(tmp, sizeof(tmp), "\\u%04x", *p);
                bsw_buf_puts(b, tmp);
            } else {
                bsw_buf_putn(b, (const char *)p, 1);
            }
            break;
        }
    }
    bsw_buf_puts(b, "\"");
}

static inline void bsw_buf_printf(bsw_buf *b, const char *fmt, ...) {
    char tmp[128];
    va_list ap;
    va_start(ap, fmt);
    vsnprintf(tmp, sizeof(tmp), fmt, ap);
    va_end(ap);
    bsw_buf_puts(b, tmp);
}

typedef struct {
    const char *kind;
    uint64_t handle;
    const char *url;
    const char *title;
    const char *message;
    unsigned long long request_id; /* numeric on the wire (Blood u64) */
    int has_request_id;
    const char *path;
    const char *json_raw; /* embedded verbatim as "json":<raw> */
    const char *scheme;
    const char *game_domain;
    const char *mod_id;
    const char *file_id;
    const char *manual_url;
    long long code;
    long long bytes_received;
    long long total_bytes;
    int has_code;
    int has_bytes;
    int has_total;
    int success; /* -1 omit, 0/1 bool */
    int present; /* -1 omit, 0/1 bool */
} bsw_event;

static inline void bsw_event_init(bsw_event *ev, const char *kind,
                                  uint64_t handle) {
    memset(ev, 0, sizeof(*ev));
    ev->kind = kind;
    ev->handle = handle;
    ev->success = -1;
    ev->present = -1;
}

/* Build + deliver one event. Heap buffer so long URLs/titles survive;
 * freed right after the callback returns. No-op without a callback. */
static inline void bsw_emit(bs_webview_event_cb cb, uint64_t user_data,
                            const bsw_event *ev) {
    size_t cap = 4096;
    char *mem;
    bsw_buf b;
    int first = 1;
    if (!cb || !ev || !ev->kind) return;
    if (ev->url) cap += strlen(ev->url) * 2;
    if (ev->title) cap += strlen(ev->title) * 2;
    if (ev->message) cap += strlen(ev->message) * 2;
    if (ev->path) cap += strlen(ev->path) * 2;
    if (ev->json_raw) cap += strlen(ev->json_raw);
    if (ev->manual_url) cap += strlen(ev->manual_url) * 2;
    mem = (char *)malloc(cap);
    if (!mem) return;
    b.p = mem;
    b.cap = cap;
    b.len = 0;
    b.overflow = 0;
    mem[0] = '\0';
#define BSW_FIELD_STR(name, val)                                               \
    do {                                                                       \
        if (val) {                                                             \
            if (!first) bsw_buf_puts(&b, ",");                                 \
            first = 0;                                                         \
            bsw_buf_puts(&b, "\"" name "\":");                                 \
            bsw_buf_escaped(&b, val);                                          \
        }                                                                      \
    } while (0)
    bsw_buf_puts(&b, "{");
    BSW_FIELD_STR("kind", ev->kind);
    if (!first) bsw_buf_puts(&b, ",");
    first = 0;
    bsw_buf_printf(&b, "\"handle\":%llu", (unsigned long long)ev->handle);
    BSW_FIELD_STR("url", ev->url);
    BSW_FIELD_STR("title", ev->title);
    BSW_FIELD_STR("message", ev->message);
    if (ev->has_request_id)
        bsw_buf_printf(&b, ",\"request_id\":%llu", ev->request_id);
    BSW_FIELD_STR("path", ev->path);
    BSW_FIELD_STR("scheme", ev->scheme);
    BSW_FIELD_STR("game_domain", ev->game_domain);
    if (ev->mod_id && ev->mod_id[0])
        bsw_buf_printf(&b, ",\"mod_id\":%llu",
                       strtoull(ev->mod_id, NULL, 10));
    if (ev->file_id && ev->file_id[0])
        bsw_buf_printf(&b, ",\"file_id\":%llu",
                       strtoull(ev->file_id, NULL, 10));
    BSW_FIELD_STR("manual_url", ev->manual_url);
    if (ev->has_code) bsw_buf_printf(&b, ",\"code\":%lld", ev->code);
    if (ev->has_bytes)
        bsw_buf_printf(&b, ",\"bytes_received\":%lld", ev->bytes_received);
    if (ev->has_total)
        bsw_buf_printf(&b, ",\"total_bytes\":%lld", ev->total_bytes);
    if (ev->success >= 0)
        bsw_buf_printf(&b, ",\"success\":%s", ev->success ? "true" : "false");
    if (ev->present >= 0)
        bsw_buf_printf(&b, ",\"present\":%s", ev->present ? "true" : "false");
    if (ev->json_raw) {
        /* Wire format: json travels as a string holding JSON text
         * (Blood Event.json is a str; a raw object would be dropped). */
        bsw_buf_puts(&b, ",\"json\":");
        bsw_buf_escaped(&b, ev->json_raw[0] ? ev->json_raw : "null");
    }
    bsw_buf_puts(&b, "}");
#undef BSW_FIELD_STR
    if (!b.overflow) cb(mem, user_data);
    free(mem);
}

static inline void bsw_errorf(char *dst, size_t cap, const char *fmt, ...) {
    va_list ap;
    if (!dst || cap == 0) return;
    va_start(ap, fmt);
    vsnprintf(dst, cap, fmt, ap);
    va_end(ap);
}

/* ------------------------------------------------------------------ */
/* Config                                                             */
/* ------------------------------------------------------------------ */

typedef struct {
    int version;
    char surface[32]; /* store | workshop | nexus | mod_page */
    char title[256];
    char profile_dir[1024];
    char cache_dir[1024];
    char download_dir[1024];
    char initial_url[2048];
    char fixed_url[2048];
    char game_domain[128];
    char download_mode[16]; /* block | handle | default */
    char browser_executable_folder[1024];
    char additional_browser_arguments[1024];
    char language[64];
    char user_agent[512];
    char background_color[32];
    char bridge_script[4096];      /* optional, from Blood config */
    char slow_download_script[2048];
    char tracker_patterns_raw[8192]; /* optional JSON string array */
    long long parent_handle;
    int x, y, width, height;
    int visible;
    int block_trackers;
} bsw_config;

/* Returns 1 when config_json is NULL/empty or a JSON object; fills
 * defaults mirroring the .NET panels. Unknown surface -> invalid (0). */
static inline int bsw_config_parse(const char *json, bsw_config *cfg) {
    long long v;
    int flag;
    memset(cfg, 0, sizeof(*cfg));
    cfg->version = 1;
    bsw_copy(cfg->surface, sizeof(cfg->surface), "store");
    bsw_copy(cfg->title, sizeof(cfg->title), "BlueStar");
    cfg->width = 1024;
    cfg->height = 700;
    cfg->visible = 1;
    cfg->block_trackers = 1;
    if (!json || !json[0]) {
        bsw_copy(cfg->download_mode, sizeof(cfg->download_mode), "default");
        return 1;
    }
    while (*json == ' ' || *json == '\t' || *json == '\n' || *json == '\r')
        json++;
    if (*json != '{') return 0;
    if (bsw_json_int(json, "version", &v)) cfg->version = (int)v;
    bsw_json_string(json, "surface", cfg->surface, sizeof(cfg->surface));
    bsw_lower(cfg->surface);
    if (strcmp(cfg->surface, "store") != 0 &&
        strcmp(cfg->surface, "workshop") != 0 &&
        strcmp(cfg->surface, "nexus") != 0 &&
        strcmp(cfg->surface, "mod_page") != 0)
        return 0;
    bsw_json_string(json, "title", cfg->title, sizeof(cfg->title));
    bsw_json_string(json, "profile_dir", cfg->profile_dir,
                    sizeof(cfg->profile_dir));
    bsw_json_string(json, "cache_dir", cfg->cache_dir, sizeof(cfg->cache_dir));
    bsw_json_string(json, "download_dir", cfg->download_dir,
                    sizeof(cfg->download_dir));
    bsw_json_string(json, "initial_url", cfg->initial_url,
                    sizeof(cfg->initial_url));
    bsw_json_string(json, "fixed_url", cfg->fixed_url, sizeof(cfg->fixed_url));
    bsw_json_string(json, "game_domain", cfg->game_domain,
                    sizeof(cfg->game_domain));
    bsw_lower(cfg->game_domain);
    bsw_json_string(json, "browser_executable_folder",
                    cfg->browser_executable_folder,
                    sizeof(cfg->browser_executable_folder));
    bsw_json_string(json, "additional_browser_arguments",
                    cfg->additional_browser_arguments,
                    sizeof(cfg->additional_browser_arguments));
    bsw_json_string(json, "language", cfg->language, sizeof(cfg->language));
    bsw_json_string(json, "user_agent", cfg->user_agent,
                    sizeof(cfg->user_agent));
    if (!bsw_json_string(json, "background_color", cfg->background_color,
                         sizeof(cfg->background_color))) {
        /* Blood sends ARGB as a number (0xAARRGGBB). */
        double argb;
        if (bsw_json_number(json, "background_color", &argb) && argb >= 0)
            snprintf(cfg->background_color, sizeof(cfg->background_color),
                     "#%08llX", (unsigned long long)argb);
    }
    bsw_json_string(json, "bridge_script", cfg->bridge_script,
                    sizeof(cfg->bridge_script));
    bsw_json_string(json, "slow_download_script", cfg->slow_download_script,
                    sizeof(cfg->slow_download_script));
    bsw_json_raw(json, "tracker_patterns", cfg->tracker_patterns_raw,
                 sizeof(cfg->tracker_patterns_raw));
    if (bsw_json_int(json, "parent_handle", &v)) cfg->parent_handle = v;
    if (bsw_json_int(json, "x", &v)) cfg->x = (int)v;
    if (bsw_json_int(json, "y", &v)) cfg->y = (int)v;
    if (bsw_json_int(json, "width", &v) && v > 0) cfg->width = (int)v;
    if (bsw_json_int(json, "height", &v) && v > 0) cfg->height = (int)v;
    if (bsw_json_bool(json, "visible", &flag)) cfg->visible = flag;
    if (bsw_json_bool(json, "block_trackers", &flag))
        cfg->block_trackers = flag;
    if (!bsw_json_string(json, "download_mode", cfg->download_mode,
                         sizeof(cfg->download_mode)) ||
        !cfg->download_mode[0]) {
        /* .NET defaults: mod preview blocks downloads, Nexus panel
         * handles them into its temp dir, store/workshop default UI. */
        bsw_copy(cfg->download_mode, sizeof(cfg->download_mode),
                 strcmp(cfg->surface, "mod_page") == 0 ? "block"
                 : strcmp(cfg->surface, "nexus") == 0  ? "handle"
                                                       : "default");
    }
    bsw_lower(cfg->download_mode);
    if (strcmp(cfg->download_mode, "block") != 0 &&
        strcmp(cfg->download_mode, "handle") != 0 &&
        strcmp(cfg->download_mode, "default") != 0)
        return 0;
    if (!cfg->fixed_url[0] && cfg->initial_url[0])
        bsw_copy(cfg->fixed_url, sizeof(cfg->fixed_url), cfg->initial_url);
    return 1;
}

/* Lightweight Chromium args, verbatim from
 * WebView2AvailabilityService.LightweightChromiumArgs (.NET). */
static const char bsw_lightweight_args[] =
    "--disable-background-networking "
    "--disable-component-update "
    "--disable-domain-reliability "
    "--disable-sync "
    "--no-first-run "
    "--no-default-browser-check "
    "--enable-quic "
    "--disk-cache-size=104857600 "
    "--disable-features=msEdgeSmartScreen,OptimizationHints,MediaRouter,"
    "CalculateNativeWinOcclusion,Translate,InterestFeedContentSuggestions,"
    "msEdgeAccountConsistency";

/* Page-side bridge. postMessage accepts an object or a JSON string;
 * host -> page messages arrive as window 'bluestar-message' events
 * whose detail is the parsed JSON (see bsw_post_message_script). */
static const char bsw_bridge_js_windows[] =
    "(function(){if(window.BlueStar)return;"
    "window.BlueStar={postMessage:function(m){"
    "var s=(typeof m==='string')?m:JSON.stringify(m);"
    "window.chrome.webview.postMessage(s);}};"
    "window.chrome.webview.addEventListener('message',function(e){"
    "window.dispatchEvent(new CustomEvent('bluestar-message',"
    "{detail:e.data}));});})();";
static const char bsw_bridge_js_linux[] =
    "(function(){if(window.BlueStar)return;"
    "window.BlueStar={postMessage:function(m){"
    "var s=(typeof m==='string')?m:JSON.stringify(m);"
    "window.webkit.messageHandlers.bluestar.postMessage(s);}};})();";

/* Appended after a config-provided bridge_script on Windows so
 * host -> page PostWebMessageAsJson still surfaces as the documented
 * 'bluestar-message' DOM event (Blood's bridge only defines the
 * page -> host direction). */
static const char bsw_bridge_listener_windows[] =
    "(function(){if(window.__bluestarListener)return;"
    "window.__bluestarListener=true;"
    "window.chrome.webview.addEventListener('message',function(e){"
    "window.dispatchEvent(new CustomEvent('bluestar-message',"
    "{detail:e.data}));});})();";

/* Nexus manual-download page automation (.NET slowDownloadButton),
 * used when config carries no slow_download_script. */
static const char bsw_slow_download_js[] =
    "(function(){var attempts=0;var timer=setInterval(function(){"
    "attempts+=1;var button=document.querySelector('#slowDownloadButton');"
    "if(button){button.click();}"
    "if(attempts>=20){clearInterval(timer);}},250);})();";

/* Script that delivers one host JSON value to the page. json_raw is
 * embedded verbatim; caller must have obtained it via bsw_json_raw. */
static inline int bsw_post_message_script(const char *json_raw, char *dst,
                                          size_t cap) {
    int n;
    if (!dst || cap == 0) return 0;
    n = snprintf(dst, cap,
                 "(function(){var d=%s;"
                 "window.dispatchEvent(new CustomEvent('bluestar-message',"
                 "{detail:d}));})();",
                 (json_raw && json_raw[0]) ? json_raw : "null");
    return n > 0 && (size_t)n < cap;
}

/* post_message payload: Blood sends {"json":"<JSON text>"}; accept a
 * raw JSON value too. Fills dst with the JSON text to deliver. */
static inline int bsw_post_message_payload(const char *command_json, char *dst,
                                           size_t cap) {
    if (bsw_json_string(command_json, "json", dst, cap)) return dst[0] != '\0';
    return bsw_json_raw(command_json, "json", dst, cap);
}

/* ------------------------------------------------------------------ */
/* URL parsing + navigation policy (mirror of the .NET panels)        */
/* ------------------------------------------------------------------ */

/* Split scheme://host/path... Host is lowercased, userinfo/port
 * stripped. Path keeps its case, defaults to "/". Returns 1 when the
 * URL has a scheme. */
static inline int bsw_url_split(const char *url, char *scheme, size_t scap,
                                char *host, size_t hcap, char *path,
                                size_t pcap) {
    const char *colon, *p, *end;
    size_t n;
    if (scheme && scap) scheme[0] = '\0';
    if (host && hcap) host[0] = '\0';
    if (path && pcap) bsw_copy(path, pcap, "/");
    if (!url || !url[0]) return 0;
    colon = strchr(url, ':');
    if (!colon || colon == url) return 0;
    for (p = url; p < colon; p++) {
        char c = *p;
        int ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                 (c >= '0' && c <= '9') || c == '+' || c == '-' || c == '.';
        if (!ok) return 0;
    }
    if (scheme && scap) {
        n = (size_t)(colon - url);
        if (n + 1 > scap) n = scap - 1;
        memcpy(scheme, url, n);
        scheme[n] = '\0';
        bsw_lower(scheme);
    }
    p = colon + 1;
    if (p[0] == '/' && p[1] == '/') {
        const char *hstart, *at;
        p += 2;
        hstart = p;
        while (*p && *p != '/' && *p != '?' && *p != '#') p++;
        end = p;
        at = NULL;
        {
            const char *q;
            for (q = hstart; q < end; q++)
                if (*q == '@') at = q;
        }
        if (at) hstart = at + 1;
        /* strip :port (not IPv6-literal aware beyond brackets) */
        {
            const char *q;
            const char *hend = end;
            if (hstart < end && *hstart == '[') {
                for (q = hstart; q < end; q++)
                    if (*q == ']') hend = q + 1;
            } else {
                for (q = hstart; q < end; q++)
                    if (*q == ':') { hend = q; break; }
            }
            if (host && hcap) {
                n = (size_t)(hend - hstart);
                if (n + 1 > hcap) n = hcap - 1;
                memcpy(host, hstart, n);
                host[n] = '\0';
                bsw_lower(host);
            }
        }
    }
    if (path && pcap && *p == '/') {
        const char *pend = p;
        while (*pend && *pend != '?' && *pend != '#') pend++;
        n = (size_t)(pend - p);
        if (n + 1 > pcap) n = pcap - 1;
        memcpy(path, p, n);
        path[n] = '\0';
    }
    return 1;
}

static inline int bsw_host_is(const char *host, const char *domain) {
    size_t hl, dl;
    if (!host || !domain) return 0;
    if (strcmp(host, domain) == 0) return 1;
    hl = strlen(host);
    dl = strlen(domain);
    return hl > dl + 1 && host[hl - dl - 1] == '.' &&
           strcmp(host + hl - dl, domain) == 0;
}

/* Tracker domains from WebView2AvailabilityService.TrackerFilterPatterns
 * (wildcard-host patterns -> domain + subdomains; connect.facebook.net was
 * exact-host in .NET, kept exact here via the leading '=' marker). */
static const char *const bsw_tracker_domains[] = {
    "google-analytics.com", "googletagmanager.com", "doubleclick.net",
    "googlesyndication.com", "googleadservices.com", "scorecardresearch.com",
    "quantserve.com",       "clarity.ms",           "hotjar.com",
    "criteo.com",           "adnxs.com",            "pubmatic.com",
    "rubiconproject.com",   "amazon-adsystem.com",  "=connect.facebook.net",
};

static inline int bsw_is_tracker_url(const char *url) {
    char scheme[32], host[256], path[64];
    size_t i;
    if (!bsw_url_split(url, scheme, sizeof(scheme), host, sizeof(host), path,
                       sizeof(path)))
        return 0;
    if (strcmp(scheme, "http") != 0 && strcmp(scheme, "https") != 0)
        return 0;
    for (i = 0; i < sizeof(bsw_tracker_domains) / sizeof(bsw_tracker_domains[0]);
         i++) {
        const char *d = bsw_tracker_domains[i];
        if (d[0] == '=') {
            if (strcmp(host, d + 1) == 0) return 1;
        } else if (bsw_host_is(host, d)) {
            return 1;
        }
    }
    return 0;
}

/* Wildcard filter patterns for WebView2 AddWebResourceRequestedFilter,
 * same list/order as .NET. */
static const char *const bsw_tracker_patterns[] = {
    "*://*.google-analytics.com/*",  "*://*.googletagmanager.com/*",
    "*://*.doubleclick.net/*",       "*://*.googlesyndication.com/*",
    "*://*.googleadservices.com/*",  "*://*.scorecardresearch.com/*",
    "*://*.quantserve.com/*",        "*://*.clarity.ms/*",
    "*://*.hotjar.com/*",            "*://*.criteo.com/*",
    "*://*.adnxs.com/*",             "*://*.pubmatic.com/*",
    "*://*.rubiconproject.com/*",    "*://*.amazon-adsystem.com/*",
    "*://connect.facebook.net/*",
};

enum bsw_decision {
    BSW_ALLOW = 0,
    BSW_BLOCK = 1,       /* cancel, no event beyond navigation_* */
    BSW_CAPTURE_NXM = 2, /* cancel + nxm_captured event (no token) */
    BSW_REWRITE = 3,     /* cancel + navigate manual_url instead */
    BSW_EXTERNAL = 4     /* cancel + external_scheme event */
};

typedef struct {
    int decision;
    char scheme[64];
    char manual_url[2048];
    char game_domain[128];
    char mod_id[32];
    char file_id[32];
} bsw_policy_result;

/* Parse nxm://game/mods/<id>/files/<id>[?key=...&expires=...].
 * The query (download token) is deliberately never copied out. */
static inline int bsw_parse_nxm(const char *url, bsw_policy_result *res) {
    const char *p = strstr(url, "://");
    const char *seg;
    char game[128];
    size_t n;
    if (!p) return 0;
    p += 3;
    seg = strchr(p, '/');
    if (!seg || seg == p) return 0;
    n = (size_t)(seg - p);
    if (n + 1 > sizeof(game)) return 0;
    memcpy(game, p, n);
    game[n] = '\0';
    bsw_lower(game);
    p = seg;
    if (!bsw_starts_with_i(p, "/mods/")) return 0;
    p += 6;
    seg = p;
    while (*seg >= '0' && *seg <= '9') seg++;
    if (seg == p || (size_t)(seg - p) + 1 > sizeof(res->mod_id)) return 0;
    memcpy(res->mod_id, p, (size_t)(seg - p));
    res->mod_id[seg - p] = '\0';
    if (!bsw_starts_with_i(seg, "/files/")) return 0;
    p = seg + 7;
    seg = p;
    while (*seg >= '0' && *seg <= '9') seg++;
    if (seg == p || (size_t)(seg - p) + 1 > sizeof(res->file_id)) return 0;
    memcpy(res->file_id, p, (size_t)(seg - p));
    res->file_id[seg - p] = '\0';
    bsw_copy(res->game_domain, sizeof(res->game_domain), game);
    snprintf(res->manual_url, sizeof(res->manual_url),
             "https://www.nexusmods.com/%s/mods/%s?tab=files&file_id=%s&nmm=0",
             game, res->mod_id, res->file_id);
    return 1;
}

/* Nexus allowlist, mirrored branch-for-branch from
 * NexusBrowserPanel.IsAllowedNexusUrl (host/path already lowercased
 * by caller for path checks; host comes lowercased from bsw_url_split). */
static inline int bsw_nexus_allowed(const char *host, const char *path_lc,
                                    const char *game_domain) {
    int is_nexus;
    /* 1. Cloudflare / captcha infrastructure */
    if (strncmp(path_lc, "/cdn-cgi/", 9) == 0 ||
        strcmp(path_lc, "/cdn-cgi") == 0 ||
        strcmp(host, "challenges.cloudflare.com") == 0 ||
        bsw_host_is(host, "cloudflare.com") ||
        strstr(host, "cloudflareinsights") || strstr(host, "turnstile") ||
        bsw_host_is(host, "hcaptcha.com") ||
        bsw_host_is(host, "recaptcha.net") ||
        (bsw_host_is(host, "google.com") && strstr(path_lc, "recaptcha")) ||
        strcmp(host, "www.gstatic.com") == 0 ||
        bsw_host_is(host, "gstatic.com"))
        return 1;
    /* 2. Cookie consent managers */
    if (strstr(host, "cookielaw.org") || strstr(host, "onetrust.com") ||
        strstr(host, "cookiebot.com"))
        return 1;
    /* 3. SSO identity providers */
    if (bsw_host_is(host, "accounts.google.com") ||
        bsw_host_is(host, "discord.com") ||
        strcmp(host, "discordapp.com") == 0 ||
        strcmp(host, "steamcommunity.com") == 0 ||
        bsw_host_is(host, "steampowered.com") ||
        strcmp(host, "appleid.apple.com") == 0 ||
        bsw_host_is(host, "github.com"))
        return 1;
    /* 4. Nexus hosts */
    is_nexus = bsw_host_is(host, "nexusmods.com") ||
               bsw_host_is(host, "nexus-cdn.com");
    if (!is_nexus) return 0;
    if (strcmp(host, "users.nexusmods.com") == 0 ||
        strcmp(host, "auth.nexusmods.com") == 0 ||
        strncmp(path_lc, "/login", 6) == 0 ||
        strncmp(path_lc, "/register", 9) == 0 ||
        strncmp(path_lc, "/users", 6) == 0 ||
        strncmp(path_lc, "/oauth", 6) == 0 ||
        strncmp(path_lc, "/sso", 4) == 0 ||
        strncmp(path_lc, "/account", 8) == 0 ||
        strncmp(path_lc, "/auth", 5) == 0)
        return 1;
    if (strstr(host, "files") || strstr(host, "download") ||
        strstr(host, "static") || strstr(host, "media") ||
        strstr(host, "images") || strstr(host, "support") ||
        strstr(path_lc, "download") ||
        strncmp(path_lc, "/core/libs/common/managers/downloads", 36) == 0 ||
        strncmp(path_lc, "/ajax/", 6) == 0 ||
        strncmp(path_lc, "/assets/", 8) == 0 ||
        strncmp(path_lc, "/static/", 8) == 0 ||
        strncmp(path_lc, "/images/", 8) == 0 ||
        strncmp(path_lc, "/content/", 9) == 0 ||
        strncmp(path_lc, "/api/", 5) == 0)
        return 1;
    if (game_domain && game_domain[0]) {
        char prefix[160];
        size_t plen;
        snprintf(prefix, sizeof(prefix), "/%s", game_domain);
        plen = strlen(prefix);
        if (strcmp(path_lc, prefix) == 0 ||
            (strncmp(path_lc, prefix, plen) == 0 && path_lc[plen] == '/'))
            return 1;
        snprintf(prefix, sizeof(prefix), "/games/%s", game_domain);
        plen = strlen(prefix);
        if (strcmp(path_lc, prefix) == 0 ||
            (strncmp(path_lc, prefix, plen) == 0 && path_lc[plen] == '/'))
            return 1;
        return 0;
    }
    return 0;
}

static inline void bsw_trim_trailing_slash(char *s) {
    size_t n = strlen(s);
    while (n > 1 && s[n - 1] == '/') s[--n] = '\0';
    if (n == 1 && s[0] == '/') s[0] = '\0'; /* .NET TrimEnd('/') on "/" */
}

/* Decide one top-level navigation.
 * fixed_active/fixed_current implement mod_page: before the first
 * completed load everything is allowed (initial nav + redirects, as in
 * InstanceDetailView); afterwards only the same host (www-insensitive)
 * + same path (trailing-slash-insensitive) is allowed.
 * For BSW_CAPTURE_NXM the backend emits nxm_captured and, on the nexus
 * surface only, navigates to manual_url (mirrors .NET; other surfaces
 * leave the next step to Blood so mod_page stays fixed). */
static inline void bsw_policy_decide(const bsw_config *cfg, const char *url,
                                     int fixed_active,
                                     const char *fixed_current,
                                     bsw_policy_result *res) {
    char scheme[64], host[256], path[1024], path_lc[1024];
    memset(res, 0, sizeof(*res));
    res->decision = BSW_BLOCK;
    if (!cfg || !url || !url[0]) return;
    if (!bsw_url_split(url, scheme, sizeof(scheme), host, sizeof(host), path,
                       sizeof(path)))
        return;
    bsw_copy(res->scheme, sizeof(res->scheme), scheme);
    bsw_copy(path_lc, sizeof(path_lc), path);
    bsw_lower(path_lc);
    bsw_trim_trailing_slash(path_lc);

    if (strcmp(scheme, "about") == 0 || strcmp(scheme, "data") == 0 ||
        strcmp(scheme, "blob") == 0 || strcmp(scheme, "javascript") == 0) {
        res->decision = BSW_ALLOW;
        return;
    }
    if (strcmp(scheme, "nxm") == 0 || strcmp(scheme, "vortex") == 0 ||
        strcmp(scheme, "nxm-protocol") == 0) {
        bsw_parse_nxm(url, res); /* fields stay empty when unparseable */
        res->decision = BSW_CAPTURE_NXM;
        return;
    }
    if (strcmp(scheme, "http") != 0 && strcmp(scheme, "https") != 0) {
        res->decision = BSW_EXTERNAL;
        return;
    }

    /* Vortex manager download -> manual download (Nexus panel only,
     * exactly where .NET rewrites it). */
    if (strcmp(cfg->surface, "nexus") == 0 &&
        bsw_host_is(host, "nexusmods.com") &&
        (bsw_contains_i(url, "&nmm=1") || bsw_contains_i(url, "?nmm=1"))) {
        size_t i, o = 0;
        for (i = 0; url[i] && o + 1 < sizeof(res->manual_url); i++) {
            if ((url[i] == '&' || url[i] == '?') &&
                bsw_starts_with_i(url + i + 1, "nmm=1")) {
                res->manual_url[o++] = url[i];
                memcpy(res->manual_url + o, "nmm=0", 5);
                o += 5;
                i += 5;
            } else {
                res->manual_url[o++] = url[i];
            }
        }
        res->manual_url[o] = '\0';
        res->decision = BSW_REWRITE;
        return;
    }

    if (strcmp(cfg->surface, "nexus") == 0) {
        res->decision = bsw_nexus_allowed(host, path_lc, cfg->game_domain)
                            ? BSW_ALLOW
                            : BSW_BLOCK;
        return;
    }
    if (strcmp(cfg->surface, "mod_page") == 0) {
        char fscheme[64], fhost[256], fpath[1024];
        const char *fixed =
            (fixed_current && fixed_current[0]) ? fixed_current : cfg->fixed_url;
        const char *h = host, *fh;
        if (!fixed_active || !fixed[0]) {
            res->decision = BSW_ALLOW;
            return;
        }
        if (!bsw_url_split(fixed, fscheme, sizeof(fscheme), fhost,
                           sizeof(fhost), fpath, sizeof(fpath))) {
            res->decision = BSW_BLOCK;
            return;
        }
        fh = fhost;
        if (strncmp(h, "www.", 4) == 0) h += 4;
        if (strncmp(fh, "www.", 4) == 0) fh += 4;
        bsw_lower(fpath);
        bsw_trim_trailing_slash(fpath);
        res->decision =
            (strcmp(h, fh) == 0 && strcmp(path_lc, fpath) == 0) ? BSW_ALLOW
                                                                : BSW_BLOCK;
        return;
    }
    /* store / workshop: .NET imposes no host restriction. */
    res->decision = BSW_ALLOW;
}

/* Safe download file name: basename, no path separators / Windows
 * reserved chars, no leading dots, capped length. Uniqueness is the
 * backend's job (it can see the filesystem). */
static inline void bsw_safe_filename(const char *suggested, char *dst,
                                     size_t cap) {
    const char *base = suggested ? suggested : "";
    const char *slash;
    size_t i, o = 0;
    slash = strrchr(base, '/');
    if (slash) base = slash + 1;
    slash = strrchr(base, '\\');
    if (slash) base = slash + 1;
    while (*base == '.' || *base == ' ') base++;
    for (i = 0; base[i] && o + 1 < cap && o < 180; i++) {
        unsigned char c = (unsigned char)base[i];
        if (c < 0x20 || c == '<' || c == '>' || c == ':' || c == '"' ||
            c == '/' || c == '\\' || c == '|' || c == '?' || c == '*')
            c = '_';
        dst[o++] = (char)c;
    }
    while (o > 0 && (dst[o - 1] == '.' || dst[o - 1] == ' ')) o--;
    dst[o] = '\0';
    if (o == 0) bsw_copy(dst, cap, "download.bin");
}

/* Parse "#RRGGBB" / "#AARRGGBB" into 0-255 channels. Returns 1 ok. */
static inline int bsw_parse_color(const char *s, int *a, int *r, int *g,
                                  int *b) {
    unsigned long v;
    char *end = NULL;
    size_t n;
    if (!s || s[0] != '#') return 0;
    n = strlen(s + 1);
    if (n != 6 && n != 8) return 0;
    v = strtoul(s + 1, &end, 16);
    if (!end || *end) return 0;
    if (n == 8) {
        *a = (int)((v >> 24) & 0xFF);
        *r = (int)((v >> 16) & 0xFF);
        *g = (int)((v >> 8) & 0xFF);
        *b = (int)(v & 0xFF);
    } else {
        *a = 255;
        *r = (int)((v >> 16) & 0xFF);
        *g = (int)((v >> 8) & 0xFF);
        *b = (int)(v & 0xFF);
    }
    return 1;
}

#endif /* BS_WEBVIEW_COMMON_H */
