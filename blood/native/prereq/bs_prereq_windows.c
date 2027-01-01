/* bs_prereq_windows.c - see bs_prereq.h. Registry reads mirror
 * PrerequisiteService.DetectInstalled's probes (64-bit view, so an
 * explicit WOW6432Node subkey reads the 32-bit view like .NET);
 * the signature check mirrors Workshop/WinTrust.IsSignatureTrusted
 * (GENERIC_VERIFY_V2, no UI, no revocation fetch). */
#include "bs_prereq.h"

#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#include <softpub.h>
#include <wincrypt.h>
#include <wintrust.h>

#if defined(_MSC_VER)
#define BS_PREREQ_THREAD_LOCAL __declspec(thread)
#else
#define BS_PREREQ_THREAD_LOCAL _Thread_local
#endif

static BS_PREREQ_THREAD_LOCAL char bs_prereq_value[1024];
static BS_PREREQ_THREAD_LOCAL char bs_prereq_number[32];

/* Splits "<hive>\n<subkey>\n<value name>" in place. Returns the
 * hive handle or NULL on a malformed query. */
static HKEY bs_prereq_parse_query(char *buffer, const char *query,
                                  char **subkey_out, char **name_out) {
    if (!query) {
        return NULL;
    }
    size_t len = strlen(query);
    if (len == 0 || len >= 1024) {
        return NULL;
    }
    memcpy(buffer, query, len + 1);
    char *first = strchr(buffer, '\n');
    if (!first) {
        return NULL;
    }
    *first = '\0';
    char *subkey = first + 1;
    char *second = strchr(subkey, '\n');
    if (!second) {
        return NULL;
    }
    *second = '\0';
    *subkey_out = subkey;
    *name_out = second + 1;
    if (strcmp(buffer, "HKLM") == 0) {
        return HKEY_LOCAL_MACHINE;
    }
    if (strcmp(buffer, "HKCU") == 0) {
        return HKEY_CURRENT_USER;
    }
    return NULL;
}

static HKEY bs_prereq_open(const char *query, char *buffer,
                           char **name_out) {
    char *subkey = NULL;
    HKEY hive = bs_prereq_parse_query(buffer, query, &subkey, name_out);
    if (!hive || !subkey[0]) {
        return NULL;
    }
    HKEY key = NULL;
    if (RegOpenKeyExA(hive, subkey, 0,
                      KEY_READ | KEY_WOW64_64KEY, &key) != ERROR_SUCCESS) {
        return NULL;
    }
    return key;
}

const char *bs_prereq_reg_dword(const char *query) {
    char buffer[1024];
    char *name = NULL;
    HKEY key = bs_prereq_open(query, buffer, &name);
    if (!key) {
        return NULL;
    }
    if (!name[0]) {
        RegCloseKey(key);
        return "1";
    }
    DWORD type = 0;
    DWORD value = 0;
    DWORD size = (DWORD)sizeof(value);
    LONG status = RegQueryValueExA(key, name, NULL, &type,
                                   (LPBYTE)&value, &size);
    RegCloseKey(key);
    if (status != ERROR_SUCCESS || type != REG_DWORD ||
        size != (DWORD)sizeof(value)) {
        return NULL;
    }
    snprintf(bs_prereq_number, sizeof(bs_prereq_number), "%lu",
             (unsigned long)value);
    return bs_prereq_number;
}

const char *bs_prereq_reg_string(const char *query) {
    char buffer[1024];
    char *name = NULL;
    HKEY key = bs_prereq_open(query, buffer, &name);
    if (!key || !name[0]) {
        if (key) {
            RegCloseKey(key);
        }
        return NULL;
    }
    DWORD type = 0;
    DWORD size = (DWORD)sizeof(bs_prereq_value);
    LONG status = RegQueryValueExA(key, name, NULL, &type,
                                   (LPBYTE)bs_prereq_value, &size);
    RegCloseKey(key);
    if (status != ERROR_SUCCESS ||
        (type != REG_SZ && type != REG_EXPAND_SZ) || size == 0) {
        return NULL;
    }
    bs_prereq_value[sizeof(bs_prereq_value) - 1] = '\0';
    return bs_prereq_value[0] ? bs_prereq_value : NULL;
}

const char *bs_prereq_signature_trusted(const char *path) {
    if (!path || !path[0]) {
        return NULL;
    }
    int wide_len = MultiByteToWideChar(CP_UTF8, 0, path, -1, NULL, 0);
    if (wide_len <= 0) {
        return NULL;
    }
    wchar_t *wide_path =
        (wchar_t *)malloc((size_t)wide_len * sizeof(wchar_t));
    if (!wide_path) {
        return NULL;
    }
    if (MultiByteToWideChar(CP_UTF8, 0, path, -1, wide_path,
                            wide_len) == 0) {
        free(wide_path);
        return NULL;
    }
    WINTRUST_FILE_INFO file_info;
    memset(&file_info, 0, sizeof(file_info));
    file_info.cbStruct = (DWORD)sizeof(file_info);
    file_info.pcwszFilePath = wide_path;

    WINTRUST_DATA data;
    memset(&data, 0, sizeof(data));
    data.cbStruct = (DWORD)sizeof(data);
    data.dwUIChoice = WTD_UI_NONE;
    data.fdwRevocationChecks = WTD_REVOKE_NONE;
    data.dwUnionChoice = WTD_CHOICE_FILE;
    data.pFile = &file_info;
    data.dwStateAction = WTD_STATEACTION_VERIFY;

    GUID action = WINTRUST_ACTION_GENERIC_VERIFY_V2;
    LONG result = WinVerifyTrust(NULL, &action, &data);
    data.dwStateAction = WTD_STATEACTION_CLOSE;
    WinVerifyTrust(NULL, &action, &data);
    free(wide_path);
    return result == ERROR_SUCCESS ? "1" : NULL;
}
