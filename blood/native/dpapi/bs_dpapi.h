/* bs_dpapi.h - Windows DPAPI (CurrentUser) for secret storage.
 *
 * One implementation TU is linked per OS:
 *   Windows: bs_dpapi_windows.c (CryptProtectData/CryptUnprotectData)
 *   other:   bs_dpapi_stub.c    (every call returns NULL)
 *
 * Strings only across the FFI boundary, like bs_machine_id_*:
 * plaintext crosses as UTF-8, the DPAPI blob crosses as lowercase
 * hex (Blood hex-decodes it into the raw `<hash>.dat` bytes the
 * .NET SecureStorage writes, and hex-encodes on the way back).
 * Returned pointers are thread-local storage owned by the shim and
 * stay valid until the next call on the same thread; the caller
 * copies what it needs. NULL means failure/unavailable, never an
 * error string, and the plaintext is scrubbed from shim buffers
 * after each call. Nothing here logs.
 */
#ifndef BS_DPAPI_H
#define BS_DPAPI_H

#ifdef __cplusplus
extern "C" {
#endif

/* Protect UTF-8 `plaintext` with DPAPI CurrentUser scope and
 * CRYPTPROTECT_UI_FORBIDDEN (no prompt, ever). Returns the blob as
 * lowercase hex, or NULL on failure / non-Windows. */
const char *bs_dpapi_protect_hex(const char *plaintext);

/* Unprotect a DPAPI blob given as hex (either case). Returns the
 * plaintext as UTF-8, or NULL on failure / non-Windows / a blob
 * that is not valid UTF-8. */
const char *bs_dpapi_unprotect_hex(const char *blob_hex);

/* Binary variant for cookie import: unprotect a blob given as hex
 * and return the plaintext bytes as lowercase hex (the Chromium
 * v10 key inside a DPAPI blob is not UTF-8). NULL on failure. */
const char *bs_dpapi_unprotect_to_hex(const char *blob_hex);

#ifdef __cplusplus
}
#endif

#endif /* BS_DPAPI_H */
