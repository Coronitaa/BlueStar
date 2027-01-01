/* bs_ipc_stub.c - honest no-IPC implementation for targets
 * without a named pipe / unix socket shim: acquire answers NULL
 * (unavailable) and the caller falls back to the cold start. */
#include "bs_ipc.h"

#include <stddef.h>

const char *bs_ipc_try_acquire(const char *dir) {
    (void)dir;
    return NULL;
}

const char *bs_ipc_send(const char *line) {
    (void)line;
    return NULL;
}

const char *bs_ipc_poll(void) {
    return NULL;
}

const char *bs_ipc_release(void) {
    return NULL;
}
