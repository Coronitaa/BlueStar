/* bs_protocol_stub.c - honest no-registration implementation for
 * non-Windows targets: there is no HKCU registry there (Linux
 * registers through the .desktop file + xdg-mime on the Blood
 * side), so every call answers NULL. */
#include "bs_protocol.h"

#include <stddef.h>

const char *bs_protocol_register(const char *query) {
    (void)query;
    return NULL;
}
