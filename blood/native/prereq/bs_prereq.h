/* bs_prereq.h - Windows prerequisite probes for the Blood port of
 * PrerequisiteService.DetectInstalled / WinTrust.IsSignatureTrusted.
 *
 * One implementation TU is linked per OS:
 *   Windows: bs_prereq_windows.c (registry reads + WinVerifyTrust)
 *   other:   bs_prereq_stub.c    (every call returns NULL)
 *
 * One string in, one string out, like the machineid/dpapi shims, so
 * no buffer ownership crosses the FFI boundary. Returned pointers
 * are thread-local storage owned by the shim and stay valid until
 * the next call on the same thread; the caller copies what it
 * needs. NULL means "absent / not verifiable", never an error
 * string: the Blood side then falls back to its file-system probes
 * exactly like .NET does when a registry value is missing.
 *
 * Registry query encoding (single argument):
 *   "<hive>\n<subkey>\n<value name>"
 * hive is "HKLM" or "HKCU"; subkey uses backslashes as in .NET
 * (e.g. SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\X64,
 * including the WOW6432Node view when the caller wants it - the
 * shim opens the 64-bit view so WOW6432Node means what .NET means).
 * An empty value name asks only whether the key exists.
 */
#ifndef BS_PREREQ_H
#define BS_PREREQ_H

#ifdef __cplusplus
extern "C" {
#endif

/* DWORD registry value as decimal text, "1" for a key-exists query
 * (empty value name), or NULL when the key/value is absent or the
 * value is not a DWORD. */
const char *bs_prereq_reg_dword(const char *query);

/* String (REG_SZ / REG_EXPAND_SZ) registry value verbatim, or NULL
 * when absent or not a string. */
const char *bs_prereq_reg_string(const char *query);

/* "1" when the file carries a valid Authenticode signature that
 * chains to a trusted root (WinVerifyTrust, WINTRUST_ACTION_GENERIC_
 * VERIFY_V2, no UI, no revocation network fetch), NULL otherwise.
 * This is the gate .NET applies before silently running a bundled
 * prerequisite installer (WinTrust.IsSignatureTrusted). */
const char *bs_prereq_signature_trusted(const char *path);

#ifdef __cplusplus
}
#endif

#endif /* BS_PREREQ_H */
