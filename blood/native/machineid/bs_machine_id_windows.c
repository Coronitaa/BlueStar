/* bs_machine_id_windows.c - see bs_machine_id.h.
 * Port of BluMembershipService.ReadMachineId's platform reads;
 * assembly (guid | raw UUID, linux|id) stays in Blood. */
#include "bs_machine_id.h"

#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>

#if defined(_MSC_VER)
#define BS_MID_THREAD_LOCAL __declspec(thread)
#else
#define BS_MID_THREAD_LOCAL _Thread_local
#endif

static BS_MID_THREAD_LOCAL char bs_mid_wine_id[256];
static BS_MID_THREAD_LOCAL char bs_mid_guid[256];
/* SMBIOS tables are a few KB; 64 KiB raw is a generous ceiling. */
static BS_MID_THREAD_LOCAL char bs_mid_smbios_hex[2 * 65536 + 1];

const char *bs_machine_id_wine_linux_id(void) {
    HMODULE ntdll = GetModuleHandleA("ntdll.dll");
    if (!ntdll || !GetProcAddress(ntdll, "wine_get_version")) {
        return NULL;
    }
    FILE *file = fopen("Z:\\etc\\machine-id", "rb");
    if (!file) {
        return NULL;
    }
    char *line = fgets(bs_mid_wine_id, (int)sizeof(bs_mid_wine_id), file);
    fclose(file);
    if (!line) {
        return NULL;
    }
    /* First line verbatim, minus the newline (.NET Split('\n')[0]). */
    size_t len = strlen(bs_mid_wine_id);
    if (len > 0 && bs_mid_wine_id[len - 1] == '\n') {
        bs_mid_wine_id[len - 1] = '\0';
        len--;
    }
    return len > 0 ? bs_mid_wine_id : NULL;
}

const char *bs_machine_id_machine_guid(void) {
    HKEY key = NULL;
    if (RegOpenKeyExA(HKEY_LOCAL_MACHINE,
                      "SOFTWARE\\Microsoft\\Cryptography", 0,
                      KEY_READ | KEY_WOW64_64KEY, &key) != ERROR_SUCCESS) {
        return NULL;
    }
    DWORD type = 0;
    DWORD size = (DWORD)sizeof(bs_mid_guid);
    LONG status = RegQueryValueExA(key, "MachineGuid", NULL, &type,
                                   (LPBYTE)bs_mid_guid, &size);
    RegCloseKey(key);
    if (status != ERROR_SUCCESS || (type != REG_SZ && type != REG_EXPAND_SZ) ||
        size == 0) {
        return NULL;
    }
    bs_mid_guid[sizeof(bs_mid_guid) - 1] = '\0';
    return bs_mid_guid[0] ? bs_mid_guid : NULL;
}

const char *bs_machine_id_smbios_hex(void) {
    const DWORD provider = 0x52534D42u; /* 'RSMB' */
    DWORD size = GetSystemFirmwareTable(provider, 0, NULL, 0);
    if (size == 0 || size > 65536u) {
        return NULL;
    }
    unsigned char *raw = (unsigned char *)malloc(size);
    if (!raw) {
        return NULL;
    }
    DWORD written = GetSystemFirmwareTable(provider, 0, raw, size);
    if (written != size) {
        free(raw);
        return NULL;
    }
    static const char digits[] = "0123456789abcdef";
    for (DWORD i = 0; i < size; i++) {
        bs_mid_smbios_hex[2 * i] = digits[raw[i] >> 4];
        bs_mid_smbios_hex[2 * i + 1] = digits[raw[i] & 0x0f];
    }
    bs_mid_smbios_hex[2 * size] = '\0';
    free(raw);
    return bs_mid_smbios_hex;
}
