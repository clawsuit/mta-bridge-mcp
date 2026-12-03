# MtaBridgeMcp — guía para agentes

Este repositorio contiene **MtaBridgeMcp**, un servidor MCP (Model Context
Protocol, transporte `stdio`) que le da a un agente de IA control real sobre un
servidor de **MTA:SA** (Multi Theft Auto: San Andreas): ejecutar Lua, correr
tests, gestionar resources, lanzar el cliente, tomar capturas y consultar la
wiki oficial.

Si un usuario te dice *"instala este MCP"*, sigue la sección
**Instalación** de este archivo y no improvises.

---

## Qué expone

| Grupo | Herramientas |
|---|---|
| Control del servidor | `ping`, `exec`, `get_state`, `get_logs`, `list_players` |
| Resources | `start_resource`, `restart_resource`, `stop_resource` |
| Tests | `list_tests`, `run_tests` (server / client / both) |
| Cliente de juego | `ensure_player`, `wait_for_player`, `exec_client`, `screenshot_game`, `game_settings`, `apply_game_settings` |
| Perfiles | `list_servers`, `use_server`, `server_info`, `start_server`, `stop_server` |
| Wiki de MTA:SA | `wiki_function_list`, `wiki_function_info`, `wiki_event_list`, `wiki_event_parameters`, `wiki_search`, `wiki_page_source`, `wiki_ped_models`, `wiki_vehicle_models` |

Todas las herramientas llevan el prefijo `mcp__MtaBridge__` en MCode, o el
nombre pelado en otros clientes.

---

## Requisitos previos

- **.NET 10** (SDK para compilar; el ejecutable publicado solo necesita el
  runtime).
- **MTA:SA** instalado en la máquina:
  - Servidor: `MTA Server.exe` (Windows) o `mta-server` (Linux/macOS).
  - Cliente (opcional, para `ensure_player` / `exec_client`).
- El **resource `aiBridge`** instalado y arrancado en el servidor. Sin él, o sin
  el permiso `general.http` en el `acl.xml`, el MCP responde `401`. Ver
  **Instalar el puente en el servidor de juego**.

Comprobar .NET:

```powershell
dotnet --version    # debe empezar por 10.
```

```bash
dotnet --version
```

---

## Instalación

### Windows (PowerShell 5.1)

```powershell
# Instalación completa: compila, escribe la configuración y registra el MCP
# en todos los clientes de escritorio detectados.
powershell -NoProfile -ExecutionPolicy Bypass -File .\install.ps1
```

### Linux / macOS

```bash
chmod +x ./install.sh
./install.sh
```

### Opciones útiles (idénticas en ambos instaladores)

| Opción | Efecto |
|---|---|
| `--dest <ruta>` | Carpeta de instalación. Windows: `%LOCALAPPDATA%\mta-bridge-mcp`; Linux/macOS: `~/.local/share/mta-bridge-mcp`. |
| `--clients <lista>` | Registra solo en los indicados: `mcode,opencode,claude,cursor,windsurf,vscode,codex`. |
| `--all` | Registra en todos los clientes conocidos, estén o no instalados. |
| `--server-dir <ruta>` | Carpeta del servidor MTA (acepta la raíz o `mods/deathmatch/resources`). |
| `--install-resources` | Copia `resources/` (aiBridge, aiBridgeDemo, debugCompanion) al servidor. |
| `--apply-acl` | Aplica `server-files/acl-fragment.xml` al `acl.xml` del servidor (con copia de seguridad). |
| `--skip-build` / `--exe <ruta>` | No compila; usa un ejecutable ya compilado. |
| `--uninstall` | Quita el MCP de los clientes. |

Ejemplo de instalación completa contra un servidor concreto:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\install.ps1 `
  --server-dir "D:\MTA\server" --install-resources --apply-acl --clients mcode
```

```bash
./install.sh --server-dir ~/mta/server --install-resources --apply-acl --clients mcode
```

Al terminar, el instalador imprime tres líneas de estado que puedes parsear:

```
CONFIG=<ruta absoluta de mta-bridge.json>
EXE=<ruta absoluta del ejecutable>
CLIENTS=<clientes donde quedó registrado>
```

---

## Registro manual por cliente

Si el instalador no cubre tu cliente, o tu CLI usa otro formato, registra el
servidor a mano. El ejecutable se invoca **siempre** con `--mcp`; sin ese
argumento entra en modo CLI y termina.

En todos los ejemplos, sustituye `<EXE>` por la ruta absoluta al ejecutable
(`MtaBridgeMcp.exe` en Windows, `MtaBridgeMcp` en Linux/macOS).

### MiniMax Code (MCode)

Archivo: `%USERPROFILE%\.minimax\mcp.json`

```json
{
  "mcpServers": {
    "MtaBridge": {
      "type": "stdio",
      "enabled": true,
      "configured": true,
      "builtin": false,
      "description": "Puente MTA local (aiBridge)",
      "command": "<EXE>",
      "args": ["--mcp"]
    }
  }
}
```

### OpenCode

Archivo: `opencode.json` del proyecto, o `~/.config/opencode/opencode.json`

```json
{
  "mcp": {
    "mtasa": {
      "type": "local",
      "command": ["<EXE>", "--mcp"],
      "enabled": true
    }
  }
}
```

### Claude Code

```bash
claude mcp add mtasa -- <EXE> --mcp
```

### Cursor

Archivo: `.cursor/mcp.json` (global: `%USERPROFILE%\.cursor\mcp.json`)

```json
{
  "mcpServers": {
    "mtasa": { "command": "<EXE>", "args": ["--mcp"] }
  }
}
```

### Windsurf

Archivo: `~/.codeium/windsurf/mcp_config.json`

```json
{
  "mcpServers": {
    "mtasa": { "command": "<EXE>", "args": ["--mcp"] }
  }
}
```

### VS Code

Archivo: `.vscode/mcp.json`

```json
{
  "servers": {
    "mtasa": { "type": "stdio", "command": "<EXE>", "args": ["--mcp"] }
  }
}
```

### Codex CLI

Archivo: `~/.codex/config.toml`

```toml
[mcp_servers.mtasa]
command = "<EXE>"
args = ["--mcp"]
```

---

## Configurar el servidor

Toda la configuración vive en **un solo archivo**: `mta-bridge.json`, junto al
ejecutable. Se edita a mano o con los comandos de consola del propio MCP.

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

### Campos

| Campo | Significado |
|---|---|
| `activeServer` | Perfil en uso. |
| `servers.<nombre>.baseAddress` | URL del bridge `aiBridge`. También acepta `url`. |
| `servers.<nombre>.apiKey` | Cabecera `api-key` que espera el resource (por defecto `default`). |
| `servers.<nombre>.gameAddress` | `host:puerto` del juego, para el deep link `mtasa://`. |
| `servers.<nombre>.resourcesRoot` | Carpeta local de resources para descubrir tests. **Vacío = tests deshabilitados.** |
| `servers.<nombre>.manageProcess` | Permite al MCP arrancar/parar el servidor. Solo perfiles locales. |
| `game.*` | Ajustes del cliente de juego. Globales; un perfil puede sobrescribirlos con `gameResolution`, `gameWindowed`, etc. |
| `wiki.enabled` | `false` desactiva las herramientas `wiki_*`. |

La configuración se busca en este orden: `--config <ruta>`, la variable de
entorno `MTA_BRIDGE_CONFIG`, `mta-bridge.json` junto al ejecutable, y
`mta-bridge.json` en el directorio actual.

### Comandos de consola

```powershell
MtaBridgeMcp.exe --list-servers            # perfiles y cuál está activo
MtaBridgeMcp.exe --show-server             # detalle del perfil activo
MtaBridgeMcp.exe --config-path             # dónde está mta-bridge.json
MtaBridgeMcp.exe --set game.resolution 1920x1080x32
MtaBridgeMcp.exe --set wiki.enabled false
MtaBridgeMcp.exe --add-server hosted
MtaBridgeMcp.exe --use-server hosted
MtaBridgeMcp.exe --remove-server hosted
```

Las claves de `--set` admiten notación de punto:

- `activeServer`
- `game.<campo>` → `game.resolution`, `game.windowed`, `game.coreConfigPath`…
- `wiki.<campo>` → `wiki.enabled`, `wiki.baseUrl`, `wiki.maxConcurrentRequests`
- `<perfil>.<campo>` → `hosted.baseAddress`, `hosted.apiKey`, `local-test.manageProcess`…

`--add-server` crea un perfil vacío con valores por defecto, listo para
rellenar con `--set`.

---

## Apuntar a otro servidor

### Opción A — cambiar el activo

```powershell
MtaBridgeMcp.exe --use-server hosted
```

### Opción B — añadir un servidor nuevo

```powershell
MtaBridgeMcp.exe --add-server produccion
MtaBridgeMcp.exe --set produccion.baseAddress http://192.168.1.10:22005
MtaBridgeMcp.exe --set produccion.apiKey mi-clave
MtaBridgeMcp.exe --set produccion.gameAddress 192.168.1.10:22003
MtaBridgeMcp.exe --use-server produccion
```

### Servidor remoto / hosteado

Un servidor hosteado no tiene proceso local que gestionar ni carpeta de
resources accesible. El perfil debe quedar así:

```json
"hosted": {
  "baseAddress": "http://mi-servidor.com:22005",
  "apiKey": "mi-clave",
  "gameAddress": "mi-servidor.com:22003",
  "resourcesRoot": "",
  "manageProcess": false
}
```

Con `resourcesRoot` vacío, `list_tests` y `run_tests` quedan deshabilitados (no
hay archivos locales que leer); el resto de herramientas funciona igual.

---

## Instalar el puente en el servidor de juego

Esto se hace **una vez por servidor**, y es lo que hace que el MCP tenga algo a
lo que conectarse. Detalle completo en [`server-files/README.md`](server-files/README.md).

1. **Copiar los resources** de `resources/` a
   `<servidor>/mods/deathmatch/resources/`:
   - `aiBridge` — el bridge HTTP (ejecutar Lua, logs, consola, tests).
   - `aiBridgeDemo` — resource de ejemplo con tests server/client.
   - `debugCompanion` — bridge de respaldo.

   Automático: `--server-dir <ruta> --install-resources`.

2. **Arrancarlos** en `server.cfg`:

   ```
   start aiBridge
   start aiBridgeDemo
   ```

   Ver [`server-files/server.cfg.example`](server-files/server.cfg.example).

3. **Puerto HTTP** en `mods/deathmatch/mtaserver.conf`:

   ```xml
   <httpport>22005</httpport>
   ```

4. **Permisos** en `mods/deathmatch/acl.xml`: copiar los bloques de
   [`server-files/acl-fragment.xml`](server-files/acl-fragment.xml) dentro del
   `<acl>` raíz y asegurar que el grupo `Everyone` referencia
   `HttpAccessACL`.

   Automático: `--apply-acl` (hace copia de seguridad del `acl.xml`).

   > Los permisos van como bloques `<acl name="...">` con nombre, **nunca** como
   > `<right>` sueltos dentro de un `<group>`: MTA borra los derechos sueltos al
   > reescribir el archivo.

5. **Cuenta de servicio** (opcional, si no usas acceso anónimo):

   ```
   addaccount mcpbridge <contrasena>
   ```

---

## Verificar la instalación

```powershell
MtaBridgeMcp.exe --ping
```

Debe devolver `{"ok": true, "state": "running", ...}`.

Desde el agente, la herramienta `ping` hace lo mismo. Una verificación útil es
`exec` con `return getPlayerCount()` y `list_tests` sobre `aiBridgeDemo`.

---

## Si algo falla

| Síntoma | Causa | Solución |
|---|---|---|
| `conexión rechazada` / `connection refused` | Servidor apagado, o `aiBridge` no arrancado | Arranca el servidor; `start aiBridge` |
| `401 Access denied, please login` | Falta `general.http` en el `acl.xml` | Aplica `--apply-acl` o el fragmento a mano |
| `401` con el servidor arriba | `apiKey` incorrecta | `--set <perfil>.apiKey <valor>` |
| `aiBridge no respondió en 60s` | Puerto distinto o resource caído | Revisa `<httpport>` y `baseAddress` |
| `puerto ocupado` al arrancar | Otro proceso usa el mismo puerto | Cambia `<httpport>` y `baseAddress` |
| `run_tests` dice que no hay tests | `resourcesRoot` vacío o ruta incorrecta | `--set <perfil>.resourcesRoot <ruta>` |
| `no hay cliente conectado` | No hay jugador en el cliente | `ensure_player`, o conecta el cliente a mano |
| `wiki_*` responde 429 | Límite de peticiones de la wiki | Reintenta; baja `wiki.maxConcurrentRequests` |
| El cliente no abre | Ruta del cliente no detectada | Configura `game.coreConfigPath` |

---

## Recompilar y publicar

```powershell
dotnet publish MtaBridgeMcp.csproj -c Release -o <destino>
```

```bash
dotnet publish MtaBridgeMcp.csproj -c Release -o <destino>
```

Cierra antes el MCP del cliente de escritorio: en Windows el proceso bloquea el
`.dll` y `dotnet publish` falla con `MSB3027`.

---

## Mapa del repositorio

| Ruta | Contenido |
|---|---|
| `Program.cs` | Arranque: modo CLI o servidor MCP por stdio. |
| `ServerProfileStore.cs` | Lectura/escritura de `mta-bridge.json`. |
| `MtaBridgeOptions.cs` | Modelo de configuración (perfiles, juego, wiki). |
| `MtaBridgeClient.cs` | Cliente HTTP contra el resource `aiBridge`. |
| `MtaBridgeTools.cs` | Las 21 herramientas de control del servidor. |
| `MtaWikiTools.cs` / `WikiClient.cs` | Las 8 herramientas de wiki. |
| `MtaBridgeCli.cs` | Comandos de consola (`--list-servers`, `--set`, …). |
| `MtaClientConfigurator.cs` | Escribe la resolución en `coreconfig.xml`. |
| `ServerProcessManager.cs` | Arranca y para el proceso del servidor. |
| `GameScreenshotService.cs` | Capturas del cliente. |
| `resources/` | Resources que van al servidor MTA. |
| `server-files/` | Fragmento ACL, `server.cfg` de ejemplo y guía. |
| `install.ps1` / `install.sh` | Instaladores. |
| `Data/` | Listas de modelos de ped y vehículo. |