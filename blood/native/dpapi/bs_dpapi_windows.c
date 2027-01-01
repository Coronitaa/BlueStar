/* bs_dpapi_windows.c - see bs_dpapi.h.
 * Port of SecureStorage.cs ProtectedData.Protect/Unprotect with
 * DataProtectionScope.CurrentUser and no optional entropy, so a
 * `<hash>.dat` written by the .NET app decrypts here and vice
 * versa. CRYPTPROTECT_UI_FORBIDDEN: .NET never prompts either. */
#include "bs_dpapi.h"

#include <stdlib.h>
#include <string.h>

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#include <wincrypt.h>

#if defined(_MSC_VER)
#define BS_DPAPI_THREAD_LOCAL __declspec(thread)
#else
#define BS_DPAPI_THREAD_LOCAL _Thread_local
#endif

/* Secrets are API keys / tokens: 64 KiB plaintext is a generous
 * ceiling, and it bounds every allocation below. */
#define BS_DPAPI_MAX_PLAIN 65536u
#define BS_DPAPI_MAX_BLOB (BS_DPAPI_MAX_PLAIN + 65536u)

static BS_DPAPI_THREAD_LOCAL char *bs_dpapi_out;
static BS_DPAPI_THREAD_LOCAL size_t bs_dpapi_out_cap;

static char *bs_dpapi_reserve(size_t needed) {
    if (needed <= bs_dpapi_out_cap) {
        return bs_dpapi_out;
    }
    /* Never realloc: it would copy the previous plaintext/hex and
     * leave the old copy behind. Grow = malloc + wipe + free. */
    char *grown = (char *)malloc(needed);
    if (!grown) {
        return NULL;
    }
    if (bs_dpapi_out) {
        SecureZeroMemory(bs_dpapi_out, bs_dpapi_out_cap);
        free(bs_dpapi_out);
    }
    bs_dpapi_out = grown;
    bs_dpapi_out_cap = needed;
    return bs_dpapi_out;
}

static void bs_dpapi_scrub(void *ptr, size_t len) {
    if (ptr && len > 0) {
        SecureZeroMemory(ptr, len);
    }
}

const char *bs_dpapi_protect_hex(const char *plaintext) {
    if (!plaintext) {
        return NULL;
    }
    size_t plain_len = strlen(plaintext);
    if (plain_len == 0 || plain_len > BS_DPAPI_MAX_PLAIN) {
        return NULL;
    }
    DATA_BLOB in;
    in.pbData = (BYTE *)plaintext;
    in.cbData = (DWORD)plain_len;
    DATA_BLOB out;
    out.pbData = NULL;
    out.cbData = 0;
    if (!CryptProtectData(&in, NULL, NULL, NULL, NULL,
                          CRYPTPROTECT_UI_FORBIDDEN, &out)) {
        return NULL;
    }
    if (out.cbData == 0 || out.cbData > BS_DPAPI_MAX_BLOB) {
        bs_dpapi_scrub(out.pbData, out.cbData);
        LocalFree(out.pbData);
        return NULL;
    }
    char *hex = bs_dpapi_reserve(2u * (size_t)out.cbData + 1u);
    if (!hex) {
        bs_dpapi_scrub(out.pbData, out.cbData);
        LocalFree(out.pbData);
        return NULL;
    }
    static const char digits[] = "0123456789abcdef";
    for (DWORD i = 0; i < out.cbData; i++) {
        hex[2u * i] = digits[out.pbData[i] >> 4];
        hex[2u * i + 1u] = digits[out.pbData[i] & 0x0f];
    }
    hex[2u * out.cbData] = '\0';
    bs_dpapi_scrub(out.pbData, out.cbData);
    LocalFree(out.pbData);
    return hex;
}

static int bs_dpapi_hex_value(char c) {
    if (c >= '0' && c <= '9') {
        return c - '0';
    }
    if (c >= 'a' && c <= 'f') {
        return c - 'a' + 10;
    }
    if (c >= 'A' && c <= 'F') {
        return c - 'A' + 10;
    }
    return -1;
}

static DATA_BLOB bs_dpapi_unprotect_blob(const char *blob_hex) {
    DATA_BLOB empty;
    empty.pbData = NULL;
    empty.cbData = 0;
    if (!blob_hex) {
        return empty;
    }
    size_t hex_len = strlen(blob_hex);
    if (hex_len == 0 || (hex_len % 2u) != 0 ||
        hex_len / 2u > BS_DPAPI_MAX_BLOB) {
        return empty;
    }
    size_t blob_len = hex_len / 2u;
    unsigned char *blob = (unsigned char *)malloc(blob_len);
    if (!blob) {
        return empty;
    }
    for (size_t i = 0; i < blob_len; i++) {
        int hi = bs_dpapi_hex_value(blob_hex[2u * i]);
        int lo = bs_dpapi_hex_value(blob_hex[2u * i + 1u]);
        if (hi < 0 || lo < 0) {
            bs_dpapi_scrub(blob, blob_len);
            free(blob);
            return empty;
        }
        blob[i] = (unsigned char)((hi << 4) | lo);
    }
    DATA_BLOB in;
    in.pbData = blob;
    in.cbData = (DWORD)blob_len;
    DATA_BLOB out;
    out.pbData = NULL;
    out.cbData = 0;
    BOOL ok = CryptUnprotectData(&in, NULL, NULL, NULL, NULL,
                                 CRYPTPROTECT_UI_FORBIDDEN, &out);
    bs_dpapi_scrub(blob, blob_len);
    free(blob);
    if (!ok || out.cbData == 0 || out.cbData > BS_DPAPI_MAX_PLAIN) {
        if (out.pbData) {
            bs_dpapi_scrub(out.pbData, out.cbData);
            LocalFree(out.pbData);
        }
        return empty;
    }
    return out;
}

const char *bs_dpapi_unprotect_hex(const char *blob_hex) {
    DATA_BLOB out = bs_dpapi_unprotect_blob(blob_hex);
    if (!out.pbData) {
        return NULL;
    }
    /* Plaintext must be UTF-8 without interior NUL: it crosses back
     * as a C string, and a truncated secret is worse than none. */
    for (DWORD i = 0; i < out.cbData; i++) {
        if (out.pbData[i] == 0) {
            bs_dpapi_scrub(out.pbData, out.cbData);
            LocalFree(out.pbData);
            return NULL;
        }
    }
    char *text = bs_dpapi_reserve((size_t)out.cbData + 1u);
    if (!text) {
        bs_dpapi_scrub(out.pbData, out.cbData);
        LocalFree(out.pbData);
        return NULL;
    }
    memcpy(text, out.pbData, out.cbData);
    text[out.cbData] = '\0';
    bs_dpapi_scrub(out.pbData, out.cbData);
    LocalFree(out.pbData);
    return text;
}

const char *bs_dpapi_unprotect_to_hex(const char *blob_hex) {
    DATA_BLOB out = bs_dpapi_unprotect_blob(blob_hex);
    if (!out.pbData) {
        return NULL;
    }
    char *hex = bs_dpapi_reserve(2u * (size_t)out.cbData + 1u);
    if (!hex) {
        bs_dpapi_scrub(out.pbData, out.cbData);
        LocalFree(out.pbData);
        return NULL;
    }
    static const char digits[] = "0123456789abcdef";
    for (DWORD i = 0; i < out.cbData; i++) {
        hex[2u * i] = digits[out.pbData[i] >> 4];
        hex[2u * i + 1u] = digits[out.pbData[i] & 0x0f];
    }
    hex[2u * out.cbData] = '\0';
    bs_dpapi_scrub(out.pbData, out.cbData);
    LocalFree(out.pbData);
    return hex;
}
