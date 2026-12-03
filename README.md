# MtaBridgeMcp

Servidor **MCP** (Model Context Protocol) que le da a un agente de IA control
real sobre un servidor de **MTA:SA** (Multi Theft Auto: San Andreas): ejecutar
Lua, correr tests, gestionar resources, lanzar el cliente, tomar capturas y
consultar la wiki oficial.

Funciona con cualquier cliente de escritorio que hable MCP por `stdio`:
MiniMax Code, OpenCode, Claude Code, Cursor, Windsurf, VS Code y Codex CLI.

- **29 herramientas** en total: 21 de control del servidor y 8 de wiki.
- **Un solo archivo de configuración** (`mta-bridge.json`): perfiles de
  servidor, ajustes del cliente y de la wiki.
- **Adaptable a cualquier servidor MTA**, local o hosteado, cambiando de perfil.
- **Todo incluido**: el resource `aiBridge` que va al servidor, el fragmento de
  ACL y un `server.cfg` de ejemplo.

---

## Instalación rápida

### Opción 1 — binario ya compilado (sin .NET)

Descarga desde [Releases](https://github.com/clawsuit/mta-bridge-mcp/releases/latest):

| Plataforma | Archivo |
|---|---|
| Windows x64 | `mta-bridge-mcp-1.0.0-win-x64.zip` |
| Linux x64 | `mta-bridge-mcp-1.0.0-linux-x64.zip` |
| macOS Apple Silicon | `mta-bridge-mcp-1.0.0-osx-arm64.zip` |

Descomprime y registra el ejecutable en tu cliente:

```powershell
.\install.ps1 --skip-build --exe "C:\tools\mta-bridge-mcp\MtaBridgeMcp.exe"
```

Los zips son **autocontenidos**: no requieren .NET instalado. Verifica la
descarga con `SHA256SUMS.txt`.

### Opción 2 — desde el código

```powershell
# Windows
powershell -NoProfile -ExecutionPolicy Bypass -File .\install.ps1
```

```bash
# Linux / macOS
chmod +x ./install.sh && ./install.sh
```

El instalador compila el MCP, escribe `mta-bridge.json` y lo registra en los
clientes de escritorio que detecte. Opciones habituales:

```powershell
# Instalación completa contra un servidor concreto
.\install.ps1 --server-dir "D:\MTA\server" --install-resources --apply-acl

# Solo en MCode, sin compilar (usa un ejecutable ya publicado)
.\install.ps1 --clients mcode --skip-build --exe "C:\tools\mta-bridge-mcp\MtaBridgeMcp.exe"
```

`--install-resources` copia `resources/` (aiBridge, aiBridgeDemo,
debugCompanion) al servidor y `--apply-acl` aplica los permisos HTTP al
`acl.xml`, con copia de seguridad previa.

Si tu cliente no está soportado, o prefieres hacerlo a mano, en
[`AGENTS.md`](AGENTS.md) está el snippet exacto para cada cliente.

---

## Requisitos

- **.NET 10** (SDK para compilar; el ejecutable publicado solo necesita runtime).
- **MTA:SA** instalado: el servidor (`MTA Server.exe` / `mta-server`) y,
  opcionalmente, el cliente para `ensure_player` / `exec_client`.
- El **resource `aiBridge`** arrancado en el servidor. Sin él, o sin el permiso
  `general.http` en el `acl.xml`, el MCP responde `401`.

Los pasos del lado del servidor están en
[`server-files/README.md`](server-files/README.md).

---

## Configuración

Todo vive en **`mta-bridge.json`**, junto al ejecutable. El instalador lo crea;
también puedes crearlo con `MtaBridgeMcp.exe --create-config`.

```json
{
  "activeServer": "local-test",
  "servers": {
    "local-test": {
      "baseAddress": "http://127.0.0.1:22005",
      "apiKey": "default",
      "gameAddress": "127.0.0.1:22003",
      "resourcesRoot": "C:/MTA/server/mods/deathmatch/resources",
      "manageProcess": true,
      "serverExecutable": "C:/MTA/server/MTA Server.exe",
      "serverWorkingDirectory": "C:/MTA/server",
      "startupTimeoutSeconds": 60,
      "shutdownTimeoutSeconds": 15
    },
    "hosted": {
      "baseAddress": "http://mi-servidor.com:22005",
      "apiKey": "mi-clave",
      "gameAddress": "mi-servidor.com:22003",
      "resourcesRoot": "",
      "manageProcess": false
    }
  },
  "game": {
    "resolution": "1366x768x32",
    "windowed": true,
    "disableDeviceSelection": true,
    "coreConfigPath": "",
    "screenshotsPath": ""
  },
  "wiki": {
    "enabled": true,
    "baseUrl": "https://wiki.multitheftauto.com/wiki/",
    "maxConcurrentRequests": 3
  }
}
```

### Perfiles de servidor

Cada entrada de `servers` es un servidor MTA al que el MCP puede apuntar.
`activeServer` dice cuál se usa. Cambiar de servidor no requiere reiniciar.

| Campo | Significado |
|---|---|
| `baseAddress` (o `url`) | URL del bridge `aiBridge`. |
| `apiKey` | Cabecera `api-key` que espera el resource. |
| `gameAddress` | `host:puerto` del juego, para el deep link `mtasa://`. |
| `resourcesRoot` | Carpeta local de resources para descubrir tests. **Vacío = tests deshabilitados.** |
| `manageProcess` | Permite arrancar/parar el servidor. Solo perfiles locales. |
| `serverExecutable` | Ruta a `MTA Server.exe` / `mta-server`. |
| `serverWorkingDirectory` | Directorio de trabajo del servidor. |
| `startupTimeoutSeconds` / `shutdownTimeoutSeconds` | Márgenes para arranque y cierre. |

### Cliente de juego y wiki

`game` agrupa los ajustes del cliente (uno solo por máquina, así que son
globales). Un perfil puede sobrescribirlos con `gameResolution`,
`gameWindowed`, `gameConfigPath` o `gameScreenshotsPath`.

`wiki.enabled: false` desactiva las ocho herramientas `wiki_*`;
`wiki.maxConcurrentRequests` controla cuántas peticiones simultáneas se lanzan
contra la wiki (que responde `429` si se abusa).

### Ubicación del archivo

Se busca en este orden:

1. `--config <ruta>`
2. la variable de entorno `MTA_BRIDGE_CONFIG`
3. `mta-bridge.json` junto al ejecutable
4. `mta-bridge.json` en el directorio actual

---

## Cambiar de servidor

Con los comandos de consola, sin IA:

```powershell
MtaBridgeMcp.exe --list-servers            # perfiles y cuál está activo
MtaBridgeMcp.exe --use-server hosted       # cambiar el activo
MtaBridgeMcp.exe --add-server produccion   # crear un perfil nuevo
MtaBridgeMcp.exe --set produccion.baseAddress http://10.0.0.5:22005
MtaBridgeMcp.exe --set produccion.apiKey mi-clave
MtaBridgeMcp.exe --remove-server produccion
```

Desde el agente, la herramienta `use_server` hace lo mismo.

Las claves de `--set` admiten notación de punto: `activeServer`,
`game.<campo>`, `wiki.<campo>` o `<perfil>.<campo>`.

### Servidor hosteado

`resourcesRoot` vacío y `manageProcess: false`. Las herramientas de tests
quedan deshabilitadas (no hay archivos locales que leer); el resto funciona
igual.

---

## Herramientas

| Grupo | Herramientas |
|---|---|
| Servidor | `ping`, `exec`, `get_state`, `get_logs`, `list_players` |
| Resources | `start_resource`, `restart_resource`, `stop_resource` |
| Tests | `list_tests`, `run_tests` |
| Cliente | `ensure_player`, `wait_for_player`, `exec_client`, `screenshot_game`, `game_settings`, `apply_game_settings` |
| Perfiles | `list_servers`, `use_server`, `server_info`, `start_server`, `stop_server` |
| Wiki | `wiki_function_list`, `wiki_function_info`, `wiki_event_list`, `wiki_event_parameters`, `wiki_search`, `wiki_page_source`, `wiki_ped_models`, `wiki_vehicle_models` |

Las herramientas `wiki_*` scrapean `wiki.multitheftauto.com` directamente: no
dependen del servicio alojado `mcp.multitheftauto.com` ni de su límite de
peticiones. La búsqueda usa la API de MediaWiki porque `Special:Search`
responde `403`.

### Encadenar wiki

```
wiki_search("createPed")  →  wiki_function_info("CreatePed")
```

---

## Pruebas del resource

Un archivo de pruebas es Lua que retorna una tabla de casos. Se colocan en
`<resourcesRoot>/<resource>/tests/server/*.lua` y
`<resourcesRoot>/<resource>/tests/client/*.lua`.

`run_tests` con `side` en `server`, `client` o `both`. El resource
`aiBridgeDemo` de `resources/` trae ejemplos listos para usar.

---

## Recompilar y publicar

```powershell
dotnet publish MtaBridgeMcp.csproj -c Release -o <destino>
```

Cierra antes el MCP del cliente de escritorio: en Windows el proceso bloquea el
`.dll` y `dotnet publish` falla con `MSB3027`.

---

## Problemas comunes

| Síntoma | Causa | Solución |
|---|---|---|
| `conexión rechazada` | Servidor apagado o `aiBridge` no arrancado | Arranca el servidor; `start aiBridge` |
| `401 Access denied, please login` | Falta `general.http` en `acl.xml` | `--apply-acl` o el fragmento a mano |
| `401` con el servidor arriba | `apiKey` incorrecta | `--set <perfil>.apiKey <valor>` |
| `aiBridge no respondió en 60s` | Puerto distinto o resource caído | Revisa `<httpport>` y `baseAddress` |
| `run_tests` sin tests | `resourcesRoot` vacío o incorrecto | `--set <perfil>.resourcesRoot <ruta>` |
| `no hay cliente conectado` | Sin jugador en el cliente | `ensure_player` |
| `wiki_*` responde 429 | Límite de la wiki | Reintenta; baja `wiki.maxConcurrentRequests` |
| El cliente no abre | Ruta no detectada | Configura `game.coreConfigPath` |

Estados del puente en un servidor real están documentados en
[`server-files/README.md`](server-files/README.md).

---

## Estructura

| Ruta | Contenido |
|---|---|
| `Program.cs` | Arranque: modo CLI o servidor MCP por stdio. |
| `ServerProfileStore.cs` | Lectura/escritura de `mta-bridge.json`. |
| `MtaBridgeOptions.cs` | Modelo de configuración. |
| `MtaBridgeClient.cs` | Cliente HTTP contra `aiBridge`. |
| `MtaBridgeTools.cs` | Las 21 herramientas de control. |
| `MtaWikiTools.cs`, `WikiClient.cs` | Las 8 herramientas de wiki. |
| `MtaBridgeCli.cs` | Comandos de consola. |
| `MtaClientConfigurator.cs` | Escribe la resolución en `coreconfig.xml`. |
| `ServerProcessManager.cs` | Arranca y para el servidor. |
| `GameScreenshotService.cs` | Capturas del cliente. |
| `resources/` | Resources que van al servidor MTA. |
| `server-files/` | ACL, `server.cfg` de ejemplo y guía del servidor. |
| `install.ps1`, `install.sh` | Instaladores. |
| `Data/` | Listas de modelos de ped y vehículo. |

---

## Seguridad

- El `apiKey` del resource `aiBridge` viene en `default`. **Cámbialo** en
  `mods/deathmatch/resources/aiBridge/meta.xml` y en tu `mta-bridge.json`
  antes de exponer el puerto HTTP fuera de `localhost`.
- El puerto por defecto (`22005`) escucha en todas las interfaces. Si no
  necesitas acceso remoto, restringe el firewall a `127.0.0.1`.
- El fragmento `server-files/acl-fragment.xml` incluye la opción de exigir
  autenticación con una cuenta de servicio (`mcpbridge`) en lugar de acceso
  anónimo.

---

## Licencia

MIT. Ver [`LICENSE`](LICENSE).