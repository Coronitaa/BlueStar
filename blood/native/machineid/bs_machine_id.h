/* bs_machine_id.h - Windows machine identity for BLU device binding.
 *
 * One implementation TU is linked per OS:
 *   Windows: bs_machine_id_windows.c (registry + firmware table + Wine)
 *   other:   bs_machine_id_stub.c    (every call returns NULL)
 *
 * Strings only, so no buffer ownership crosses the FFI boundary.
 * Returned pointers are thread-local storage owned by the shim and
 * stay valid until the next call on the same thread; the caller
 * copies what it needs. NULL means "not available", never an error
 * string: BLU then reports wrong-device instead of guessing.
 * Nothing here logs; the values identify the PC, not the user.
 */
#ifndef BS_MACHINE_ID_H
#define BS_MACHINE_ID_H

#ifdef __cplusplus
extern "C" {
#endif

/* Under Wine/Proton: first line of Z:\etc\machine-id (the Linux
 * machine's id, because every prefix has its own MachineGuid).
 * NULL when not Wine, the file is missing, or the line is empty. */
const char *bs_machine_id_wine_linux_id(void);

/* HKLM\SOFTWARE\Microsoft\Cryptography MachineGuid (64-bit view),
 * or NULL when absent/empty. */
const char *bs_machine_id_machine_guid(void);

/* RawSMBIOSData table (GetSystemFirmwareTable 'RSMB') as lowercase
 * hex, or NULL. Blood parses the type-1 UUID out of it. */
const char *bs_machine_id_smbios_hex(void);

#ifdef __cplusplus
}
#endif

#endif /* BS_MACHINE_ID_H */
