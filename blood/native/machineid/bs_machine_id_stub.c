/* bs_machine_id_stub.c - honest no-identity implementation for
 * non-Windows targets: BLU has no machine id there (like .NET). */
#include "bs_machine_id.h"

#include <stddef.h>

const char *bs_machine_id_wine_linux_id(void) { return NULL; }
const char *bs_machine_id_machine_guid(void) { return NULL; }
const char *bs_machine_id_smbios_hex(void) { return NULL; }
