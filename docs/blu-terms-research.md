# BLU: investigación de términos de terceros

Aviso (una vez): esto no es asesoría legal; confirme por escrito con cada proveedor antes de cobrar.

## Proveedores (decisión aplicada en `ModProviderPolicy`)

| Proveedor | Veredicto | Condiciones | BLU |
|---|---|---|---|
| Steam Workshop | Permitido con condiciones | Los [términos](https://steamcommunity.com/dev/apiterms) no tratan el cobro; piden "keep your Steam Web API key confidential". Tope 100.000 llamadas/día. No sugerir afiliación con Valve. La clave no debe ir en el binario. | Sí |
| CurseForge | No claro | [Términos 3rd-party](https://support.curseforge.com/support/solutions/articles/9000207405-curse-forge-3rd-party-api-terms-and-conditions): clave "may not be shared with any third party" (2.2); Overwolf puede exigir un acuerdo con pagos (2.3); 3.1 prohíbe guardar datos de la API. Los autores pueden desactivar la distribución por terceros ([blog](https://medium.com/overwolf/update-on-curseforge-api-180468476253), no se pudo abrir; dato de búsqueda). No hay texto sobre cobrar. | No |
| Nexus Mods | No claro | [AUP](https://help.nexusmods.com/article/114-api-acceptable-use-policy): app pública debe registrarse con soporte; claves personales solo para pruebas o uso personal; SSO recomendado. Silencio sobre premium y cobro. | No |
| Thunderstore | No claro | La [doc de API](https://thunderstore.io/api/docs/) no trae términos; no se halló ToS de API. | No |
| mod.io | No claro (no integrado) | Las API Access Terms no se pudieron leer. Las [Monetization Terms](https://mod.io/legal/monetization) limitan monetizar UGC fuera de mod.io (cláusula para editores). | n/a |

Regla: "No permitido" y "No claro" quedan gratis; solo lo permitido exige BLU.

## DepotDownloader (veredicto: riesgo real)

- Su [LICENSE](https://raw.githubusercontent.com/SteamRE/DepotDownloader/master/LICENSE) es GPL v2 (junio 1991); GitHub muestra "GPL-2.0". Las cabeceras dicen "subject to the terms ... in file 'LICENSE'", sin "or later". El "any later version" de la sección 9 es texto genérico de la GPL, no una elección del autor. El README del fork dice GPLv3: contradice su propio LICENSE.
- Uso en BlueStar: `ProjectReference` desde Infrastructure con `InternalsVisibleTo`, y `BlueStar.exe` lo ejecuta con `--depotdownloader`. Es un solo programa combinado, no agregación (la [FAQ de GNU](https://www.gnu.org/licenses/gpl-faq.html) solo trata como separados los programas que se comunican por pipes o línea de comandos, y aquí comparten binario).
- Conclusión: GPL-2.0-only más GPL-3.0-or-later en un binario es incompatible. SteamKit2 es [LGPL-2.1](https://github.com/SteamRE/SteamKit/blob/master/LICENSE): enlazarlo es compatible; basta conservar el aviso y permitir reemplazar la DLL.
- Opciones mínimas, por orden: (1) pedir a SteamRE por escrito que confirmen "GPL-2.0-or-later" o una excepción para GPLv3; (2) compilar DepotDownloaderMod como .exe aparte (sin referencia ni `InternalsVisibleTo`), lanzado por línea de comandos: agregación; (3) relicenciar BlueStar a GPL-2.0-or-later (descartado por ahora: Serilog y protobuf-net son Apache-2.0, que no encaja con GPLv2; no verificado).
- ReFix: comparte GPL-3.0-or-later con BlueStar; no toca este problema salvo que ReFix incluya código de DepotDownloader (revisar).

## Cobrar con GPL
La GPL permite vender, pero cualquiera puede bifurcar y quitar la puerta BLU. Solo protegen los servicios propios o las builds oficiales firmadas.

## Código aplicado
- `ModProviderPolicy` (Core): Workshop exige BLU; Thunderstore, CurseForge y Nexus gratis; desconocido exige BLU.
- Pestaña de mods: el explorador abre si hay algún proveedor permitido; solo se pasan al navegador los proveedores disponibles. `nxm://` es gratis (Nexus). Instalar archivos, modpacks y UE4SS siguen bajo BLU. Se actualizó el aviso (en/es).

## Próximos pasos del autor
1. Email a SteamRE (issue en DepotDownloader) pidiendo "or later" o excepción; si no responden, separar el .exe.
2. Escribir a Overwolf/CurseForge (3rd-party API) preguntando si una app de pago puede usar la API y cómo distribuir la clave; hasta entonces, clave del usuario.
3. Escribir a soporte de Nexus Mods para registrar la app (nombre, descripción, logo) y activar SSO; preguntar por cobro.
4. Preguntar a Thunderstore (Discord/soporte) por condiciones de uso comercial.
5. Pedir clave Steam Web API propia al usuario o usar un proxy; no incrustarla.
6. Añadir `THIRD-PARTY.md` con avisos (SteamKit2 LGPL-2.1, etc.).
7. No monetizar DepotBox ni manifiestos externos (posible choque con Valve).

## Decisión del autor (2026-11-30)

Todos los proveedores (Steam Workshop, Thunderstore, CurseForge y Nexus Mods) quedan dentro de BLU, aunque los términos de CurseForge, Nexus y Thunderstore no aclaran el uso en una app de pago. Se asume el riesgo descrito arriba. Si un proveedor lo objeta por escrito, se libera cambiando su línea en `src/BlueStar.Core/Models/ModProviderPolicy.cs`. Los pasos pendientes (registro en Nexus, consultas a Overwolf y Thunderstore) siguen siendo recomendables.
