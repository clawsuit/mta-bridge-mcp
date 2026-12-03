#!/usr/bin/env bash
# ---------------------------------------------------------------------------
# MtaBridgeMcp - instalador del servidor MCP para MTA:SA (Linux / macOS)
#
# Compila el MCP, escribe mta-bridge.json, lo registra en los clientes de
# escritorio detectados y, opcionalmente, instala los resources y aplica los
# permisos ACL en el servidor de juego.
#
# Uso:  ./install.sh [opciones]      Ver ./install.sh --help
# ---------------------------------------------------------------------------
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
CONFIG_NAME="mta-bridge.json"
PROJECT_FILE="MtaBridgeMcp.csproj"
EXE_NAME="MtaBridgeMcp"

DEST=""
CLIENTS_ARG=""
ALL_CLIENTS=0
SKIP_BUILD=0
EXE_ARG=""
SERVER_URL="http://127.0.0.1:22005"
SERVER_DIR=""
INSTALL_RESOURCES=0
FORCE_RESOURCES=0
APPLY_ACL=0
ACTIVE_SERVER=""
FORCE_CONFIG=0
UNINSTALL=0
PURGE_CONFIG=0

# ---------------------------------------------------------------------------
# Salida
# ---------------------------------------------------------------------------

info() { printf '%s\n' "$*"; }
ok() { printf '  [ok] %s\n' "$*"; }
warn() { printf '  [aviso] %s\n' "$*"; }
fail() { printf '  [error] %s\n' "$*" >&2; }

die() {
    fail "$*"
    exit 1
}

# ---------------------------------------------------------------------------
# Ayuda
# ---------------------------------------------------------------------------

usage() {
    cat <<'EOF'
MtaBridgeMcp - instalador del servidor MCP para MTA:SA

USO
  install.sh [opciones]

OPCIONES
  --dest <ruta>           Carpeta de instalacion. Por defecto ~/.local/share/mta-bridge-mcp.
  --clients <lista>       Clientes a registrar, separados por comas. Valores validos:
                          mcode, opencode, claude, cursor, windsurf, vscode, codex.
                          Por defecto se registran solo los clientes detectados.
  --all                   Registra en todos los clientes conocidos, esten o no instalados.
  --skip-build            No compila: usa el ejecutable que ya esta en --dest o en dist/.
  --exe <ruta>            Usa un ejecutable ya compilado en lugar de compilar.
                          La configuracion se escribe junto a ese ejecutable.
  --server-url <url>      URL del puente aiBridge. Por defecto http://127.0.0.1:22005.
  --server-dir <ruta>     Carpeta del servidor MTA (para detectar mta-server y resources).
                          Acepta la raiz del servidor o la ruta directa a mods/deathmatch/resources.
  --install-resources     Copia los resources del repositorio (resources/) al servidor:
                          <serverDir>/mods/deathmatch/resources/<nombre>.
  --force-resources       Sobrescribe los resources ya instalados.
  --apply-acl             Aplica el fragmento ACL del repositorio (server-files/acl-fragment.xml)
                          al acl.xml del servidor. Guarda una copia de seguridad antes de tocarlo.
  --active-server <n>     Perfil activo que se escribe en mta-bridge.json.
  --force-config          Regenera mta-bridge.json aunque ya exista.
  --uninstall             Quita el MCP de los clientes.
  --purge-config          Con --uninstall, borra tambien mta-bridge.json de la carpeta destino.
  --help, -h              Muestra esta ayuda.

EJEMPLOS
  ./install.sh
  ./install.sh --clients mcode,opencode
  ./install.sh --dest ~/tools/mta-bridge-mcp --server-dir ~/mta/server
  ./install.sh --server-dir ~/mta/server --install-resources --apply-acl
  ./install.sh --skip-build --exe ~/tools/mta-bridge-mcp/MtaBridgeMcp
  ./install.sh --uninstall
EOF
}

# ---------------------------------------------------------------------------
# Argumentos
# ---------------------------------------------------------------------------

need_value() {
    [ $# -ge 2 ] || die "Falta el valor de $1."
}

while [ $# -gt 0 ]; do
    case "$1" in
        --dest) need_value "$@"; DEST="$2"; shift 2 ;;
        --clients) need_value "$@"; CLIENTS_ARG="$2"; shift 2 ;;
        --all) ALL_CLIENTS=1; shift ;;
        --skip-build) SKIP_BUILD=1; shift ;;
        --exe) need_value "$@"; EXE_ARG="$2"; shift 2 ;;
        --server-url) need_value "$@"; SERVER_URL="$2"; shift 2 ;;
        --server-dir) need_value "$@"; SERVER_DIR="$2"; shift 2 ;;
        --install-resources) INSTALL_RESOURCES=1; shift ;;
        --force-resources) FORCE_RESOURCES=1; shift ;;
        --apply-acl) APPLY_ACL=1; shift ;;
        --active-server) need_value "$@"; ACTIVE_SERVER="$2"; shift 2 ;;
        --force-config) FORCE_CONFIG=1; shift ;;
        --uninstall) UNINSTALL=1; shift ;;
        --purge-config) PURGE_CONFIG=1; shift ;;
        --help|-h) usage; exit 0 ;;
        *) die "Opcion desconocida: $1. Usa --help." ;;
    esac
done

if [ -z "$DEST" ]; then
    DEST="$HOME/.local/share/mta-bridge-mcp"
fi

# ---------------------------------------------------------------------------
# Utilidades de archivos
# ---------------------------------------------------------------------------

# Ejecuta python3 o node si estan disponibles (para editar JSON/TOML de forma segura).
have_python() { command -v python3 >/dev/null 2>&1; }
have_node() { command -v node >/dev/null 2>&1; }
have_json_editor() { have_python || have_node; }

write_json_config() {
    local path="$1"
    [ "$FORCE_CONFIG" -eq 1 ] || [ ! -f "$path" ] || { warn "Ya existe $path (no se sobrescribe; usa --force-config)."; return 0; }

    local active="${ACTIVE_SERVER:-local-test}"
    local server_dir="${SERVER_DIR:-}"

    cat > "$path" <<EOF
{
  "activeServer": "$active",
  "servers": {
    "$active": {
      "baseAddress": "$SERVER_URL",
      "apiKey": "default",
      "gameAddress": "127.0.0.1:22003",
      "resourcesRoot": "${server_dir:+$server_dir/mods/deathmatch/resources}",
      "manageProcess": ${server_dir:+true}${server_dir:-false},
      "startupTimeoutSeconds": 60,
      "shutdownTimeoutSeconds": 15,
      "useProxy": false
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
EOF
    ok "$path"
}

# ---------------------------------------------------------------------------
# Deteccion de clientes MCP
# ---------------------------------------------------------------------------

home_dir="$HOME"

mcode_config="$home_dir/.minimax/mcp.json"
opencode_config="$home_dir/.config/opencode/opencode.json"
opencode_config_alt="$home_dir/.opencode/opencode.json"
claude_config="$home_dir/.claude.json"
cursor_config="$home_dir/.cursor/mcp.json"
windsurf_config="$home_dir/.codeium/windsurf/mcp_config.json"
vscode_config="$home_dir/.config/Code/User/settings.json"
codex_config="$home_dir/.codex/config.toml"

detect_client() {
    case "$1" in
        mcode) [ -d "$home_dir/.minimax" ] && return 0 ;;
        opencode) command -v opencode >/dev/null 2>&1 && return 0 ;;
        claude) command -v claude >/dev/null 2>&1 && return 0 ;;
        cursor) [ -d "$home_dir/.cursor" ] && return 0 ;;
        windsurf) [ -d "$home_dir/.codeium" ] && return 0 ;;
        vscode) command -v code >/dev/null 2>&1 && return 0 ;;
        codex) command -v codex >/dev/null 2>&1 && return 0 ;;
    esac
    return 1
}

# Clientes a procesar.
selected_clients=""
if [ -n "$CLIENTS_ARG" ]; then
    selected_clients="$(printf '%s' "$CLIENTS_ARG" | tr ',' ' ')"
elif [ "$ALL_CLIENTS" -eq 1 ]; then
    selected_clients="mcode opencode claude cursor windsurf vscode codex"
else
    for candidate in mcode opencode claude cursor windsurf vscode codex; do
        if detect_client "$candidate"; then
            selected_clients="$selected_clients $candidate"
        fi
    done
fi

# ---------------------------------------------------------------------------
# Registro / desregistro por cliente (JSON via python3)
# ---------------------------------------------------------------------------

# Agrega o actualiza una entrada "mcpServers.<name>" en un JSON.
# Argumentos: archivo, clave raiz, nombre, json del servidor
json_upsert() {
    local path="$1" root_key="$2" name="$3" server_json="$4"

    if ! have_json_editor; then
        warn "no hay python3 ni node: registra a mano en $path"
        return 1
    fi

    mkdir -p "$(dirname "$path")"

    if have_python; then
        python3 - "$path" "$root_key" "$name" "$server_json" <<'PY'
import json, os, sys

path, root_key, name, server_json = sys.argv[1:5]
data = {}
if os.path.exists(path) and os.path.getsize(path) > 0:
    try:
        with open(path, "r", encoding="utf-8") as handle:
            data = json.load(handle)
    except Exception:
        data = {}

if not isinstance(data, dict):
    data = {}

servers = data.get(root_key)
if not isinstance(servers, dict):
    servers = {}

servers[name] = json.loads(server_json)
data[root_key] = servers

with open(path, "w", encoding="utf-8") as handle:
    json.dump(data, handle, indent=2, ensure_ascii=False)
    handle.write("\n")
PY
        return $?
    fi

    node - "$path" "$root_key" "$name" "$server_json" <<'JS'
const fs = require('fs');
const [path, rootKey, name, serverJson] = process.argv.slice(2);
let data = {};
try {
  if (fs.existsSync(path)) {
    const text = fs.readFileSync(path, 'utf8').trim();
    if (text) data = JSON.parse(text);
  }
} catch (e) { data = {}; }
if (typeof data !== 'object' || data === null || Array.isArray(data)) data = {};
if (typeof data[rootKey] !== 'object' || data[rootKey] === null || Array.isArray(data[rootKey])) data[rootKey] = {};
data[rootKey][name] = JSON.parse(serverJson);
fs.writeFileSync(path, JSON.stringify(data, null, 2) + '\n', 'utf8');
JS
    return $?
}

json_remove() {
    local path="$1" root_key="$2" name="$3"
    [ -f "$path" ] || return 0
    have_json_editor || { warn "no hay python3 ni node: quita la entrada $name de $path a mano"; return 1; }

    if have_python; then
        python3 - "$path" "$root_key" "$name" <<'PY'
import json, sys

path, root_key, name = sys.argv[1:4]
try:
    with open(path, "r", encoding="utf-8") as handle:
        data = json.load(handle)
except Exception:
    sys.exit(0)

servers = data.get(root_key)
if isinstance(servers, dict) and name in servers:
    del servers[name]
    with open(path, "w", encoding="utf-8") as handle:
        json.dump(data, handle, indent=2, ensure_ascii=False)
        handle.write("\n")
PY
        return 0
    fi

    node - "$path" "$root_key" "$name" <<'JS'
const fs = require('fs');
const [path, rootKey, name] = process.argv.slice(2);
let data = {};
try {
  data = JSON.parse(fs.readFileSync(path, 'utf8'));
} catch (e) { process.exit(0); }
if (data && typeof data[rootKey] === 'object' && data[rootKey] !== null) {
  delete data[rootKey][name];
  fs.writeFileSync(path, JSON.stringify(data, null, 2) + '\n', 'utf8');
}
JS
    return 0
}

register_client() {
    local client="$1" exe="$2"

    case "$client" in
        mcode)
            local payload
            payload="$(printf '{"type":"stdio","enabled":true,"configured":true,"builtin":false,"description":"Puente MTA local (aiBridge)","command":"%s","args":["--mcp"]}' "$exe")"
            json_upsert "$mcode_config" "mcpServers" "MtaBridge" "$payload" && ok "MCode: $mcode_config"
            ;;
        opencode)
            local path="$opencode_config"
            if [ ! -f "$path" ] && [ -f "$opencode_config_alt" ]; then path="$opencode_config_alt"; fi
            local payload
            payload="$(printf '{"type":"local","command":["%s","--mcp"],"enabled":true}' "$exe")"
            json_upsert "$path" "mcp" "mtasa" "$payload" && ok "OpenCode: $path"
            ;;
        claude)
            if command -v claude >/dev/null 2>&1; then
                claude mcp remove mtasa >/dev/null 2>&1 || true
                claude mcp add mtasa -- "$exe" --mcp >/dev/null 2>&1 \
                    && ok "Claude Code: registrado con 'claude mcp add'" \
                    || warn "Claude Code: fallo 'claude mcp add'. Registra a mano: claude mcp add mtasa -- $exe --mcp"
            else
                warn "Claude Code no instalado. Registra a mano: claude mcp add mtasa -- $exe --mcp"
            fi
            ;;
        cursor)
            local payload
            payload="$(printf '{"command":"%s","args":["--mcp"]}' "$exe")"
            json_upsert "$cursor_config" "mcpServers" "mtasa" "$payload" && ok "Cursor: $cursor_config"
            ;;
        windsurf)
            local payload
            payload="$(printf '{"command":"%s","args":["--mcp"]}' "$exe")"
            json_upsert "$windsurf_config" "mcpServers" "mtasa" "$payload" && ok "Windsurf: $windsurf_config"
            ;;
        vscode)
            local payload
            payload="$(printf '{"type":"stdio","command":"%s","args":["--mcp"]}' "$exe")"
            json_upsert "$vscode_config" "servers" "mtasa" "$payload" && ok "VS Code: $vscode_config"
            ;;
        codex)
            mkdir -p "$(dirname "$codex_config")"
            if grep -q '^\[mcp_servers\.mtasa\]' "$codex_config" 2>/dev/null; then
                python3 - "$codex_config" > /dev/null 2>&1 <<'PY' || warn "Codex: revisa $codex_config a mano"
import re, sys
path = sys.argv[1]
text = open(path, encoding="utf-8").read()
text = re.sub(r'(?ms)^\[mcp_servers\.mtasa\].*?(?=^\[|\Z)', '', text)
open(path, "w", encoding="utf-8").write(text)
PY
            fi
            {
                printf '\n[mcp_servers.mtasa]\n'
                printf 'command = "%s"\n' "$exe"
                printf 'args = ["--mcp"]\n'
            } >> "$codex_config"
            ok "Codex CLI: $codex_config"
            ;;
        *)
            warn "Cliente desconocido: $client"
            ;;
    esac
}

unregister_client() {
    local client="$1"
    case "$client" in
        mcode) json_remove "$mcode_config" "mcpServers" "MtaBridge" && ok "MCode: entrada eliminada" ;;
        opencode) json_remove "$opencode_config" "mcp" "mtasa" && ok "OpenCode: entrada eliminada" ;;
        claude) command -v claude >/dev/null 2>&1 && { claude mcp remove mtasa >/dev/null 2>&1 && ok "Claude Code: entrada eliminada" || warn "Claude Code: no se pudo quitar"; } ;;
        cursor) json_remove "$cursor_config" "mcpServers" "mtasa" && ok "Cursor: entrada eliminada" ;;
        windsurf) json_remove "$windsurf_config" "mcpServers" "mtasa" && ok "Windsurf: entrada eliminada" ;;
        vscode) json_remove "$vscode_config" "servers" "mtasa" && ok "VS Code: entrada eliminada" ;;
        codex) [ -f "$codex_config" ] && grep -q '^\[mcp_servers\.mtasa\]' "$codex_config" && { python3 - "$codex_config" <<'PY'
import re, sys
path = sys.argv[1]
text = open(path, encoding="utf-8").read()
text = re.sub(r'(?ms)^\[mcp_servers\.mtasa\].*?(?=^\[|\Z)', '', text)
open(path, "w", encoding="utf-8").write(text)
PY
ok "Codex CLI: entrada eliminada"; } ;;
    esac
}

# ---------------------------------------------------------------------------
# Deteccion del servidor MTA
# ---------------------------------------------------------------------------

find_server_executable() {
    local dir="$1"
    for candidate in "MTA Server.exe" "MTAServer.exe" "mta-server" "MTAServer"; do
        if [ -f "$dir/$candidate" ]; then
            printf '%s' "$dir/$candidate"
            return 0
        fi
    done
    return 1
}

resolve_resources_dir() {
    local dir="$1"
    [ -n "$dir" ] || return 1

    if [ -d "$dir/mods/deathmatch/resources" ]; then
        printf '%s' "$dir/mods/deathmatch/resources"
        return 0
    fi

    case "$dir" in
        */mods/deathmatch/resources) printf '%s' "$dir"; return 0 ;;
        */deathmatch/resources) printf '%s' "$dir"; return 0 ;;
    esac

    return 1
}

# ---------------------------------------------------------------------------
# Instalacion de resources
# ---------------------------------------------------------------------------

install_resources() {
    local resources_dir="$1"
    local repo_resources="$SCRIPT_DIR/resources"

    [ -d "$repo_resources" ] || { warn "No existe $repo_resources en el repositorio."; return 0; }

    for name in aiBridge aiBridgeDemo debugCompanion; do
        local source="$repo_resources/$name"
        local target="$resources_dir/$name"

        [ -d "$source" ] || { warn "Falta el resource $name en el repositorio."; continue; }

        if [ -d "$target" ] && [ "$FORCE_RESOURCES" -ne 1 ]; then
            warn "$name ya existe en el servidor (usa --force-resources para sobrescribir)."
            continue
        fi

        mkdir -p "$target"
        cp -R "$source/." "$target/"
        ok "Resource instalado: $target"
    done

    info ""
    info "Recuerda anadir al server.cfg del servidor:"
    info "    start aiBridge"
    info "    start aiBridgeDemo"
}

# ---------------------------------------------------------------------------
# ACL
# ---------------------------------------------------------------------------

apply_acl() {
    local server_dir="$1"
    local acl_path="$server_dir/mods/deathmatch/acl.xml"
    local fragment="$SCRIPT_DIR/server-files/acl-fragment.xml"

    if [ ! -f "$acl_path" ]; then
        warn "No existe $acl_path. Aplica a mano el fragmento $fragment."
        return 0
    fi

    if [ ! -f "$fragment" ]; then
        warn "No existe el fragmento $fragment."
        return 0
    fi

    if grep -q 'name="HttpAccessACL"' "$acl_path"; then
        ok "acl.xml ya contiene HttpAccessACL (sin cambios)."
        return 0
    fi

    local backup="$acl_path.bak-$(date +%Y%m%d-%H%M%S)"
    cp "$acl_path" "$backup"
    ok "Copia de seguridad: $backup"

    have_json_editor || { warn "no hay python3 ni node: aplica el fragmento $fragment a mano."; return 0; }

    python3 - "$acl_path" "$fragment" <<'PY'
import re, sys

acl_path, fragment_path = sys.argv[1:3]

with open(acl_path, encoding="utf-8") as handle:
    text = handle.read()

with open(fragment_path, encoding="utf-8") as handle:
    fragment = handle.read()

# Quita el comentario XML inicial del fragmento y deja solo los bloques reales.
fragment = re.sub(r"(?s)^\s*<\?xml[^>]*\?>\s*", "", fragment)
fragment = re.sub(r"(?s)<!--.*?-->", "", fragment)
fragment = fragment.strip()

# Evita duplicar bloques ya presentes.
blocks = []
for block in re.findall(r"(?s)<acl name=\"[^\"]+\">.*?</acl>|<group name=\"[^\"]+\">.*?</group>", fragment):
    name = re.search(r'name="([^"]+)"', block).group(1)
    kind = "acl" if block.lstrip().startswith("<acl") else "group"
    if re.search(r"<%s name=\"%s\"" % (kind, re.escape(name)), text):
        continue
    blocks.append(block)

if blocks:
    index = text.rfind("</acl>")
    if index == -1:
        sys.exit(2)
    text = text[:index] + "\n".join(blocks) + "\n" + text[index:]

# Asegura que el grupo Everyone referencia HttpAccessACL.
if 'name="HttpAccessACL"' in text and not re.search(r'<group name="Everyone">[^§]*?<acl name="HttpAccessACL"', text, re.S):
    everyone = re.search(r'(?s)<group name="Everyone">(.*?)</group>', text)
    if everyone:
        inner = everyone.group(1)
        if 'HttpAccessACL' not in inner:
            replaced = '<group name="Everyone"><acl name="HttpAccessACL"></acl>' + inner
            text = text[:everyone.start()] + replaced + "</group>" + text[everyone.end():]

with open(acl_path, "w", encoding="utf-8") as handle:
    handle.write(text)
PY

    if [ $? -eq 0 ]; then
        ok "acl.xml actualizado."
    else
        warn "No se pudo actualizar acl.xml. Restaura la copia: $backup"
    fi
}

# ---------------------------------------------------------------------------
# Ejecucion
# ---------------------------------------------------------------------------

info ""
info "MtaBridgeMcp - instalador del servidor MCP para MTA:SA"
info "====================================================="
info ""

info "Destino: $DEST"

# 1. Desinstalacion
if [ "$UNINSTALL" -eq 1 ]; then
    info ""
    info "Quitando el MCP de los clientes..."
    for client in $selected_clients; do
        unregister_client "$client"
    done

    if [ "$PURGE_CONFIG" -eq 1 ]; then
        config_file="$DEST/$CONFIG_NAME"
        if [ -f "$config_file" ]; then
            rm -- "$config_file" && ok "Configuracion eliminada: $config_file"
        fi
    fi

    info ""
    info "Desinstalacion terminada."
    exit 0
fi

# 2. Ejecutable
exe_path=""
if [ -n "$EXE_ARG" ]; then
    exe_path="$EXE_ARG"
elif [ "$SKIP_BUILD" -eq 1 ] && [ -f "$DEST/$EXE_NAME" ]; then
    exe_path="$DEST/$EXE_NAME"
elif [ "$SKIP_BUILD" -eq 1 ] && [ -f "$SCRIPT_DIR/dist/$EXE_NAME" ]; then
    exe_path="$SCRIPT_DIR/dist/$EXE_NAME"
elif [ "$SKIP_BUILD" -eq 1 ] && [ -f "$SCRIPT_DIR/dist/$EXE_NAME.exe" ]; then
    exe_path="$SCRIPT_DIR/dist/$EXE_NAME.exe"
fi

if [ -z "$exe_path" ]; then
    command -v dotnet >/dev/null 2>&1 || die "No se encontro dotnet. Instala el SDK de .NET 10 o usa --exe <ruta>."

    sdk_version="$(dotnet --version 2>/dev/null || echo "")"
    case "$sdk_version" in
        10.*) ok "dotnet $sdk_version" ;;
        *) warn "Se detecto dotnet $sdk_version; el proyecto apunta a .NET 10." ;;
    esac

    info ""
    info "Publicando el MCP en $DEST ..."
    mkdir -p "$DEST"
    if dotnet publish "$SCRIPT_DIR/$PROJECT_FILE" -c Release -o "$DEST" >/dev/null; then
        ok "Publicado."
    else
        die "Fallo 'dotnet publish'. Revisa la salida ejecutandolo a mano."
    fi

    exe_path="$DEST/$EXE_NAME"
fi

[ -f "$exe_path" ] || die "No existe el ejecutable: $exe_path"
chmod +x "$exe_path" 2>/dev/null || true
ok "Ejecutable: $exe_path"

# 3. Configuracion: junto al ejecutable.
config_dir="$(dirname "$exe_path")"
config_file="$config_dir/$CONFIG_NAME"
info ""
info "Configuracion:"
write_json_config "$config_file"

if [ -n "$ACTIVE_SERVER" ] && [ -f "$config_file" ]; then
    if have_python; then
        python3 - "$config_file" "$ACTIVE_SERVER" <<'PY'
import json, sys
path, active = sys.argv[1:3]
with open(path, encoding="utf-8") as handle:
    data = json.load(handle)
data["activeServer"] = active
with open(path, "w", encoding="utf-8") as handle:
    json.dump(data, handle, indent=2, ensure_ascii=False)
    handle.write("\n")
PY
        ok "Perfil activo: $ACTIVE_SERVER"
    elif have_node; then
        node - "$config_file" "$ACTIVE_SERVER" <<'JS'
const fs = require('fs');
const [path, active] = process.argv.slice(2);
const data = JSON.parse(fs.readFileSync(path, 'utf8'));
data.activeServer = active;
fs.writeFileSync(path, JSON.stringify(data, null, 2) + '\n', 'utf8');
JS
        ok "Perfil activo: $ACTIVE_SERVER"
    fi
fi

# 4. Registro en clientes
info ""
info "Registrando el MCP en los clientes de escritorio..."
registered=""
if [ -z "$selected_clients" ]; then
    warn "No se detecto ningun cliente. Usa --clients <lista> o --all."
else
    for client in $selected_clients; do
        # Un cliente que falla no debe abortar la instalacion completa.
        if register_client "$client" "$exe_path"; then
            registered="${registered:+$registered,}$client"
        else
            failed_clients="${failed_clients:+$failed_clients,}$client"
        fi
    done
fi

# 5. Resources y ACL
installed_resources=""
if [ "$INSTALL_RESOURCES" -eq 1 ] || [ "$APPLY_ACL" -eq 1 ]; then
    info ""
    resolved_server_dir="$SERVER_DIR"

    if [ -z "$resolved_server_dir" ]; then
        for candidate in "$HOME/mta" "$HOME/mta/server" /opt/mta /opt/mta/server /usr/local/mta /usr/local/mta/server; do
            if find_server_executable "$candidate" >/dev/null 2>&1; then
                resolved_server_dir="$candidate"
                break
            fi
        done
    fi

    if [ -z "$resolved_server_dir" ]; then
        warn "No se detecto el servidor MTA. Usa --server-dir <ruta>."
    else
        resources_dir="$(resolve_resources_dir "$resolved_server_dir" || true)"

        if [ "$INSTALL_RESOURCES" -eq 1 ]; then
            if [ -n "$resources_dir" ]; then
                install_resources "$resources_dir"
                installed_resources="aiBridge,aiBridgeDemo,debugCompanion"
            else
                warn "No se encontro mods/deathmatch/resources en $resolved_server_dir."
            fi
        fi

        if [ "$APPLY_ACL" -eq 1 ]; then
            server_root="$resolved_server_dir"
            case "$server_root" in
                */mods/deathmatch/resources) server_root="${server_root%/mods/deathmatch/resources}" ;;
            esac
            apply_acl "$server_root"
            acl_applied="si"
        fi
    fi
fi

# 6. Resumen
info ""
info "====================================================="
info "Instalacion terminada."
info ""
info "  Ejecutable   : $exe_path"
info "  Configuracion: $config_file"
info "  Clientes     : ${registered:-(ninguno)}"
info "  Resources    : ${installed_resources:-(no instalados: usa --install-resources)}"
info "  ACL          : ${acl_applied:-(no aplicado: usa --apply-acl)}"
info ""
info "Siguiente paso: arranca el servidor MTA con 'start aiBridge' en server.cfg"
info "y comprueba la conexion con:"
info "    \"$exe_path\" --ping"
info ""
info "Para apuntar a otro servidor, edita $config_file"
info "o usa:  \"$exe_path\" --add-server <nombre>  y  --use-server <nombre>"
info ""

# Bloque de estado para agentes.
info "CONFIG=$config_file"
info "EXE=$exe_path"
info "CLIENTS=$registered"

exit 0