/* bs_dpapi_stub.c - honest no-DPAPI implementation for non-Windows
 * targets: secret storage fails closed there (keyring/AEAD file
 * are the Linux backends), never a fake protect. */
#include "bs_dpapi.h"

#include <stddef.h>

const char *bs_dpapi_protect_hex(const char *plaintext) {
    (void)plaintext;
    return NULL;
}

const char *bs_dpapi_unprotect_hex(const char *blob_hex) {
    (void)blob_hex;
    return NULL;
}

const char *bs_dpapi_unprotect_to_hex(const char *blob_hex) {
    (void)blob_hex;
    return NULL;
}
