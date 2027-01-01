# Puente webview nativo (vía N)

Shim C11 en `blood/native/webview/` que reemplaza los paneles WebView2
de la app .NET (Store/Workshop/Nexus/mod page). Ya está declarado en
`blood/package.blood` y cableado en la GUI (paneles desde Detail, con
import de cookies Steam); la capa Blood habla JSON por la ABI de
`bs_webview.h`. Lo no verificado es el runtime real Windows/Linux.

| Archivo | Rol |
|---|---|
| `bs_webview.h` | ABI C exacta (8 símbolos `bs_webview_*`). |
| `bs_webview_common.h` | Header-only: JSON mínimo, eventos, política de navegación espejo de .NET, trackers, bridge JS. |
| `bs_webview_windows.c` | WebView2 COM (`COBJMACROS`) si `<WebView2.h>` está en el include path; si no, stub. |
| `bs_webview_linux.c` | WebKitGTK 6.0 + GTK4 si están los headers; si no, stub. |
| `bs_webview_stub.c` | Sin backend: `available=0`, `version="stub"`, `create=0` con `last_error` honesto. |

## Propiedad de símbolos (importante)

Exactamente **una** TU provee los símbolos `bs_webview_*` por build:

- Windows: solo `bs_webview_windows.c`.
- Linux: solo `bs_webview_linux.c`.
- Otro OS: solo `bs_webview_stub.c` compilado con
  `-DBS_WEBVIEW_STUB_STANDALONE`.

La TU de plataforma incluye el stub ella misma cuando faltan los
headers del backend (`BS_WEBVIEW_STUB_INCLUDED`), así que un build sin
SDK igual linkea y reporta no-disponible en runtime. Compilado sin
ninguna macro, `bs_webview_stub.c` es una TU vacía: listarlo junto a
una TU de plataforma real nunca duplica símbolos, pero la declaración
correcta es la de arriba.

## Qué declara `package.blood` (ya aplicado; referencia)

En el bloque `ffi:` existente, agregar los 8 símbolos a `symbols:`
(`bs_webview_available`, `bs_webview_version`, `bs_webview_create`,
`bs_webview_destroy`, `bs_webview_navigate`, `bs_webview_command`,
`bs_webview_pump`, `bs_webview_last_error`) y el callback Blood en
`allow_callbacks` del dep que corresponda. Por OS, dentro de cada
`Link { ... }` (confirmar el nombre exacto del campo de fuentes contra
el parser del toolchain; el contenido es este):

```blood
linux: Link {
    c_sources: ["native/webview/bs_webview_linux.c"]
    // Salida de: pkg-config --cflags webkitgtk-6.0 gtk4 libsoup-3.0
    // (rutas de sistema; varían por distro, el script de build las imprime)
    c_flags: ["-std=c11", "-I/usr/include/webkitgtk-6.0", "-I/usr/include/gtk-4.0", ...]
    libs: ["webkitgtk-6.0", "gtk-4", "javascriptcoregtk-6.0", "soup-3.0",
           "gio-2.0", "gobject-2.0", "glib-2.0", "pthread", "dl", "m"]
}
windows: Link {
    c_sources: ["native/webview/bs_webview_windows.c"]
    c_flags: ["-std=c11", "-Inative/webview/vendor/include"]
    libs: ["ole32", "user32", ...]   // loader no se linkea (runtime); IIDs vía INITGUID en la TU, sin uuid.lib
}
```

Sin headers del backend en el include path, ambas TU caen al stub y el
build pasa igual (la GUI debe tratar `available=0` como hoy trata la
ausencia de WebView2: fallback + botón de instalación).

El `.gitignore` ya versiona las fuentes del shim y excluye
`blood/native/webview/vendor/`, objetos y DLLs. **Nunca** commitear
`WebView2.h` ni `WebView2Loader.dll`.

## ABI y protocolo JSON

Ver el comentario completo en `bs_webview.h`. Resumen:

- Retornos de comando: `0` ok, `1` unavailable, `2` invalid,
  `3` runtime, `4` not_ready (Windows: entre `create` y el evento
  `ready`; `set_bounds`/`set_visible`/`set_low_memory` sí aplican
  antes).
- Config: `version, surface (store|workshop|nexus|mod_page), title,
  profile_dir, cache_dir, download_dir, initial_url, parent_handle,
  x, y, width, height, visible, block_trackers, game_domain,
  fixed_url, download_mode (block|handle|default),
  browser_executable_folder, additional_browser_arguments, language,
  user_agent, background_color` (string `#RRGGBB|#AARRGGBB` o número
  ARGB `0xAARRGGBB`, como lo manda Blood). Campos extra opcionales que
  Blood ya manda y el shim consume: `tracker_patterns` (array de
  patrones tipo WebView2; si viene, manda sobre la lista interna),
  `bridge_script` (se inyecta tal cual; en Windows se le agrega el
  listener host→página) y `slow_download_script` (auto-click del
  botón de descarga lenta en páginas Nexus `tab=files&file_id=`).
  Defaults de `download_mode` espejo .NET: `mod_page=block`,
  `nexus=handle`, resto `default`.
- Comandos: `back|forward|reload|stop|focus|clear_cookies`,
  `execute_script{script,request_id}`, `post_message{json}`,
  `set_bounds{x,y,width,height,visible}`, `set_visible{visible}`,
  `set_low_memory{enabled}`,
  `set_cookie{name,value,domain,path,secure,http_only,expires_unix}`,
  `cookie_has{uri,name,request_id}`.
- Tipos en el wire (contrato con `webview.blood`): `request_id`,
  `mod_id`, `file_id`, `handle`, `bytes_received`, `total_bytes` y
  `code` numéricos; `json` es un **string** que contiene texto JSON
  (no un objeto embebido); `post_message` acepta `json` como string
  con texto JSON (como lo manda Blood) o valor JSON crudo.
- Eventos (callback, JSON): `ready, navigation_starting,
  navigation_completed, source_changed, title_changed,
  new_window_requested, external_scheme, nxm_captured,
  download_started, download_progress, download_completed,
  download_interrupted, web_message, script_result, cookie_has,
  process_failed, closed, error`, con campos opcionales `handle, url,
  title, message, code, request_id, path, bytes_received, total_bytes,
  success, present, json, scheme, game_domain, mod_id, file_id,
  manual_url`.
- **Secretos**: nunca se emite el token de un `nxm://` (solo
  `game_domain/mod_id/file_id/manual_url` sin query) ni valores de
  cookies (`cookie_has` responde solo `present`). Las URL externas y
  nxm tampoco se ecoan en `new_window_requested`/`external_scheme`.
- Bridge de página: `window.BlueStar.postMessage(obj|string)` →
  evento `web_message`; host→página con `post_message` llega como
  evento DOM `bluestar-message` con `detail` = JSON parseado.
- Threading: todo en el hilo que creó el handle; hay que llamar
  `bs_webview_pump` seguido (drena la cola del hilo/contexto GLib,
  acotado por llamada). No destruir el handle dentro del callback.

## Política de navegación (espejo .NET, en `bs_webview_common.h`)

- `nxm://`, `vortex://`, `nxm-protocol://` → captura sin token; en
  superficie `nexus` navega a la URL manual
  `https://www.nexusmods.com/<game>/mods/<id>?tab=files&file_id=<id>&nmm=0`
  (como `HandleNxmProtocolInBrowser`); en otras superficies decide
  Blood (así `mod_page` queda fijo).
- `nmm=1` → reescribe a `nmm=0` (solo superficie `nexus`, host Nexus).
- `nexus`: allowlist de `IsAllowedNexusUrl` rama por rama (Cloudflare/
  captcha, consent managers, SSO Google/Discord/Steam/Apple/GitHub,
  hosts Nexus de auth/CDN/assets y el subsitio de `game_domain`; sin
  `game_domain`, la home de Nexus queda bloqueada igual que en .NET).
- `mod_page`: navegación inicial y redirects libres; tras el primer
  `navigation_completed` exitoso la URL final queda fija (mismo host
  sin `www.`, mismo path sin slash final). `bs_webview_navigate` del
  host re-fija la página (Blood abrió otro mod).
- `store`/`workshop`: sin restricción de host, como en .NET.
- Esquemas no http(s) → bloqueados + evento `external_scheme`.
- Ventanas nuevas: siempre mismo panel o nada.
- Permisos de página: denegados. Menú contextual: desactivado.
- Trackers: lista interna de 15 dominios de
  `WebView2AvailabilityService.TrackerFilterPatterns`, reemplazada
  por `tracker_patterns` de config cuando Blood lo manda (su lista es
  más ancha). Windows: filtros `WebResourceRequested` → respuesta
  204. Linux: content filter compilado desde los patrones
  (subrecursos) + chequeo en decide-policy response.

## Windows (WebView2)

- Loader: `WebView2Loader.dll` junto al exe, luego
  `browser_executable_folder`, luego search path; exports resueltos
  con `GetProcAddress` (sin dependencia de link).
- Runtime: `browser_executable_folder` si viene; si no, Evergreen
  instalado; si no, fixed runtime en `<exe>\WebView2Runtime` con
  `msedgewebview2.exe` (espejo de `GetBrowserExecutableFolder`).
- Entorno: `userDataFolder=profile_dir`, opciones propias con los
  argumentos livianos de .NET + `additional_browser_arguments`, y
  `language`. `cache_dir` no tiene equivalente (la caché vive en el
  perfil, capada por `--disk-cache-size`).
- Settings .NET: context menus/status bar/devtools off, autofill off
  (Settings4), pinch zoom off (Settings5), swipe nav off (Settings6),
  `user_agent` (Settings2), fondo (Controller2). Cada QI que falla
  degrada en silencio.
- Descargas: `block` cancela; `handle` escribe en `download_dir` con
  nombre seguro único y suprime la UI de Edge; `default` deja la UI
  de Edge y igual reporta eventos.
- Cookies vía `ICoreWebView2_2` CookieManager; low memory vía
  `ICoreWebView2_19` `MemoryUsageTargetLevel` (degrada a ocultar el
  controller en runtimes viejos); esquema externo vía
  `ICoreWebView2_18`; descargas vía `ICoreWebView2_4`.
- Ventana: `parent_handle=0` → top-level propia; `!=0` → child dentro
  de ese HWND (embedding cuando `ui` exponga HWND).
- Build/vendor: `blood/tools/build-webview-native.ps1` (NuGet
  `Microsoft.Web.WebView2` pineado **1.0.2903.40**; exige
  `-WebView2NupkgPath`/`WEBVIEW2_NUPKG` o `-Download` explícito;
  imprime el SHA256 y acepta `-ExpectedSha256` — no hay hash pineado
  porque ninguno fue verificado al escribir el script).

### Packaging Windows (pasos del coordinador)

1. Copiar `vendor/<arch>/WebView2Loader.dll` junto al exe. Licencia:
   el loader se redistribuye bajo BSD-3-Clause (Microsoft); incluir el
   aviso de licencia en el paquete. El header es solo de build.
2. Si se bundlea el fixed runtime en `WebView2Runtime\`: el renderer
   corre en sandbox AppContainer y no puede leer carpetas tipo
   Escritorio/Descargas. La app .NET concede ACLs una vez con
   `icacls <carpeta> /grant *S-1-15-2-1:(OI)(CI)(RX)
   *S-1-15-2-2:(OI)(CI)(RX) /T /Q` y marca `.acl-granted`. **El shim
   no hace esto**: es paso de packaging/instalador o de la capa Blood
   antes del primer `create` (brecha conocida).
3. Sin runtime ni bundle: `available=0` y la GUI ofrece instalar
   WebView2 como hoy.

## Linux (WebKitGTK 6.0)

- Dependencias de sistema (runtime y build): `webkitgtk-6.0`, `gtk4`,
  `libsoup-3.0` (+ JavaScriptCoreGTK 6 transitiva). No se bundlea
  nada; la distro del usuario provee el motor.
- Sesión de red persistente por handle: `profile_dir` = datos,
  `cache_dir` = caché, cookies SQLite en `profile_dir/cookies.sqlite`.
  Ojo: .NET comparte un entorno/perfil entre paneles; acá cada handle
  crea su `WebKitNetworkSession` aunque comparta `profile_dir`.
- Dev extras off, JS on, ventanas automáticas off, aceleración
  on-demand, `user_agent`, color de fondo, bridge
  `webkit.messageHandlers.bluestar`.
- Descargas: `block` cancela; `handle` y `default` escriben en
  `download_dir` con nombre seguro único (WebKitGTK no tiene UI de
  descargas de navegador a la que delegar `default`; diferencia
  documentada con Windows).
- `language` y `additional_browser_arguments`/
  `browser_executable_folder` no tienen equivalente: se ignoran
  (WebKit usa el locale del proceso).
- Low memory: WebKitGTK no tiene `MemoryUsageTargetLevel`; se oculta
  la ventana y se carga `about:blank`, restaurando la URL al
  desactivar. El estado de la página se pierde (brecha).
- Ventana GTK propia siempre: `ui` no expone parent GtkWidget, así
  que `parent_handle` se ignora y `set_bounds` dimensiona la ventana;
  `x/y` no se puede posicionar en GTK4/Wayland (brecha de embedding,
  igual que el HWND en Windows hasta que `ui` lo exponga).
- Build/verificación: `blood/tools/build-webview-native.sh` detecta
  pkg-config y compila el objeto a `blood/native/` (ignorado),
  reportando REAL o STUB e imprimiendo cflags/libs para el package.

## Verificación hecha (2026-12-31, VM sin SDKs)

- `cc -std=c11 -Wall -Wextra -Werror` compila stub standalone, la TU
  Linux (cae a stub: no hay headers WebKitGTK/GTK4 en la VM) y la TU
  Windows (cae a stub fuera de Windows/sin `WebView2.h`); el stub sin
  macros no exporta símbolos y linkea junto a la TU Linux sin
  duplicados.
- Test C en `/tmp` sobre `bs_webview_common.h`: defaults por
  superficie, captura nxm sin token + URL manual, rewrite `nmm`,
  allowlist Nexus (incl. bloqueo de otro juego y de la home sin
  `game_domain`), esquema externo, `mod_page` fijo, trackers
  (incl. `connect.facebook.net` exacto), JSON string/raw/number/bool,
  nombre seguro y color. Todo OK.
- **No verificado**: compilación real Windows (falta `WebView2.h`/cl
  en la VM) ni real Linux (faltan headers WebKitGTK 6.0/GTK4), ni
  runtime en ninguno de los dos. Primer paso al integrar: correr
  ambos scripts de build en máquinas con SDK y corregir lo que el
  compilador marque (los nombres COM/`COBJMACROS` y de WebKitGTK
  fueron contrastados contra la referencia oficial, pero eso no
  reemplaza compilar).
