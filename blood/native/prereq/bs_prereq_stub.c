/* bs_prereq_stub.c - honest no-probe implementation for
 * non-Windows targets: there is no Windows registry or
 * Authenticode there, so every probe answers NULL and the Blood
 * side reports the system scan as unavailable instead of
 * inventing installed state. */
#include "bs_prereq.h"

#include <stddef.h>

const char *bs_prereq_reg_dword(const char *query) {
    (void)query;
    return NULL;
}

const char *bs_prereq_reg_string(const char *query) {
    (void)query;
    return NULL;
}

const char *bs_prereq_signature_trusted(const char *path) {
    (void)path;
    return NULL;
}
