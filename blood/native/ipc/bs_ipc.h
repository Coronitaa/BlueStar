/* bs_ipc.h - single-instance protocol IPC for the Blood port:
 * the mirror of the .NET mutex + named pipe `BlueStar_Nxm_Ipc`
 * (App.xaml.cs), with an acknowledgement the .NET pipe lacked.
 *
 * One implementation TU is linked per OS:
 *   Windows: bs_ipc_windows.c (mutex + duplex named pipe)
 *   Linux:   bs_ipc_linux.c   (flock + unix socket)
 *   other:   bs_ipc_stub.c    (every call returns NULL)
 *
 * Names are Blood's own (`BlueStar_Blood_*`), not the .NET ones:
 * the ack needs a duplex channel, and reusing the .NET pipe name
 * would let a Blood secondary forward to a .NET primary that
 * cannot ack, then install again on fallback. The OS protocol
 * registration points at one exe, so cross-implementation IPC
 * is not a supported state; both apps can run side by side
 * during migration and each forwards only to itself.
 *
 * Strings only across the FFI boundary, like the other shims.
 * A line is one protocol argument (`nxm://...`, `bluestar://...`)
 * or the literal `activate` (bare GUI launch). The token inside
 * an nxm link travels only through the pipe/socket and process
 * memory: it is never written to disk or logged by this shim.
 * The primary's listener thread queues lines in memory (bounded)
 * and acks `ok` once queued, so a busy GUI executor never makes
 * the secondary time out; `bs_ipc_poll` pops one queued line.
 *
 * Directory: the caller passes `<app_data>/ipc`; Linux puts
 * `ipc.lock` + `ipc.sock` there (dir created 0700, socket 0600).
 * Windows ignores the directory (mutex/pipe are named objects)
 * but still requires a non-empty argument for symmetry.
 */
#ifndef BS_IPC_H
#define BS_IPC_H

#ifdef __cplusplus
extern "C" {
#endif

/* "1" = this process is the primary (listener running),
 * "0" = another instance is primary (use bs_ipc_send),
 * NULL = IPC unavailable (caller falls back to cold start). */
const char *bs_ipc_try_acquire(const char *dir);

/* Secondary -> primary: send one line, wait for the ack.
 * "1" = queued by the primary, NULL = no ack / error (caller
 * falls back to cold start instead of losing the link). */
const char *bs_ipc_send(const char *line);

/* Primary: pop one queued line, or NULL when empty. The
 * returned pointer is thread-local storage valid until the
 * next call on the same thread; the caller copies it. */
const char *bs_ipc_poll(void);

/* Release primary ownership (mutex/flock, listener, socket).
 * Best effort; process exit also releases everything. */
const char *bs_ipc_release(void);

#ifdef __cplusplus
}
#endif

#endif /* BS_IPC_H */
