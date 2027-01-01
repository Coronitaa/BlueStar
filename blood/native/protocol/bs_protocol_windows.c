/* bs_protocol_windows.c - see bs_protocol.h. Writes the same
 * HKCU\Software\Classes\<scheme> entries the Inno installer
 * writes (HKA), so a portable/moved exe refreshes its handler
 * on GUI startup like the .NET RegisterProtocolHandler did. */
#include "bs_protocol.h"

#include <stdio.h>
#include <string.h>

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>

static const char bs_protocol_ok[] = "1";

/* Only BlueStar's own schemes, ever: a slug check plus the
 * explicit allowlist, so this shim cannot be aimed at another
 * application's protocol key. */
static int bs_protocol_scheme_allowed(const char *scheme) {
    return strcmp(scheme, "nxm") == 0 ||
           strcmp(scheme, "vortex") == 0 ||
           strcmp(scheme, "nxm-protocol") == 0 ||
           strcmp(scheme, "bluestar") == 0;
}

static int bs_protocol_set_string(HKEY key, const char *name,
                                  const char *value) {
    return RegSetValueExA(key, name, 0, REG_SZ,
                          (const BYTE *)value,
                          (DWORD)(strlen(value) + 1)) == ERROR_SUCCESS;
}

static int bs_protocol_write_key(const char *subkey, const char *name,
                                 const char *value) {
    HKEY key = NULL;
    if (RegCreateKeyExA(HKEY_CURRENT_USER, subkey, 0, NULL,
                        REG_OPTION_NON_VOLATILE, KEY_SET_VALUE, NULL,
                        &key, NULL) != ERROR_SUCCESS) {
        return 0;
    }
    int ok = bs_protocol_set_string(key, name, value);
    RegCloseKey(key);
    return ok;
}

const char *bs_protocol_register(const char *query) {
    if (!query) {
        return NULL;
    }
    char buffer[2048];
    size_t len = strlen(query);
    if (len == 0 || len >= sizeof(buffer)) {
        return NULL;
    }
    memcpy(buffer, query, len + 1);
    char *first = strchr(buffer, '\n');
    if (!first) {
        return NULL;
    }
    *first = '\0';
    char *description = first + 1;
    char *second = strchr(description, '\n');
    if (!second) {
        return NULL;
    }
    *second = '\0';
    const char *exe = second + 1;
    const char *scheme = buffer;
    if (!bs_protocol_scheme_allowed(scheme) || description[0] == '\0' ||
        exe[0] == '\0' || strchr(exe, '"') != NULL ||
        strchr(exe, '\n') != NULL || strchr(exe, '\r') != NULL) {
        return NULL;
    }

    char subkey[256];
    char icon[1200];
    char command[1200];
    if (snprintf(subkey, sizeof(subkey), "Software\\Classes\\%s",
                 scheme) >= (int)sizeof(subkey) ||
        snprintf(icon, sizeof(icon), "%s,0", exe) >= (int)sizeof(icon) ||
        snprintf(command, sizeof(command), "\"%s\" \"%%1\"", exe) >=
            (int)sizeof(command)) {
        return NULL;
    }

    char nested[320];
    if (!bs_protocol_write_key(subkey, "", description) ||
        !bs_protocol_write_key(subkey, "URL Protocol", "")) {
        return NULL;
    }
    if (snprintf(nested, sizeof(nested), "%s\\DefaultIcon", subkey) >=
            (int)sizeof(nested) ||
        !bs_protocol_write_key(nested, "", icon)) {
        return NULL;
    }
    if (snprintf(nested, sizeof(nested), "%s\\shell\\open\\command",
                 subkey) >= (int)sizeof(nested) ||
        !bs_protocol_write_key(nested, "", command)) {
        return NULL;
    }
    return bs_protocol_ok;
}
