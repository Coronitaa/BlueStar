/* bs_protocol.h - Windows protocol-handler registration for the
 * Blood port of NexusModsService.RegisterProtocolHandler (.NET).
 *
 * One implementation TU is linked per OS:
 *   Windows: bs_protocol_windows.c (HKCU registry writes)
 *   other:   bs_protocol_stub.c    (every call returns NULL)
 *
 * One string in, one string out, like the machineid/prereq shims,
 * so no buffer ownership crosses the FFI boundary. The returned
 * pointer is static storage; NULL means "not registered", never
 * an error string: registration is best effort and never blocks
 * startup, exactly like .NET (log + continue).
 *
 * Query encoding (single argument):
 *   "<scheme>\n<description>\n<exe path>"
 * scheme is one of nxm / vortex / nxm-protocol / bluestar (the
 * shim re-validates it: lowercase slug, no separators, so a bad
 * caller cannot write arbitrary registry keys). The shim writes
 * HKCU\Software\Classes\<scheme> with the description as the
 * default value, an empty "URL Protocol" value, DefaultIcon
 * "<exe>,0" and shell\open\command "\"<exe>\" \"%1\"", mirroring
 * the Inno installer entries. HKCU only: no elevation, per-user,
 * and only BlueStar's own four schemes are ever touched.
 */
#ifndef BS_PROTOCOL_H
#define BS_PROTOCOL_H

#ifdef __cplusplus
extern "C" {
#endif

/* "1" when the scheme key was written, NULL otherwise. */
const char *bs_protocol_register(const char *query);

#ifdef __cplusplus
}
#endif

#endif /* BS_PROTOCOL_H */
