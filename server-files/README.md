# Instalar el puente en un servidor MTA:SA

Estos archivos son los que necesita el servidor de juego para que el MCP
`MtaBridgeMcp` pueda controlarlo. Todo lo que hay aquí se aplica **una vez**
por servidor.

## 1. Copiar los resources

Los resources viven en `../resources/` de este repositorio:

| Resource | Qué es |
|---|---|
| `aiBridge` | El bridge HTTP: expone `httpExec`, `httpGetLogs`, `httpGetState`, `httpConsole`, `httpRefreshResources`, `httpStartClientExec`, `httpPollClientExec` y los ejecutores de tests. |
| `aiBridgeDemo` | Resource de ejemplo con tests `server/` y `client/` que usa la herramienta `run_tests` del MCP. |
| `debugCompanion` | Bridge de respaldo (compatible con el MCP oficial `mta-mcp-server`). |

Copia las carpetas dentro de tu servidor:

```
<tu-servidor>/mods/deathmatch/resources/aiBridge
<tu-servidor>/mods/deathmatch/resources/aiBridgeDemo
<tu-servidor>/mods/deathmatch/resources/debugCompanion
```

El instalador (`install.ps1` / `install.sh`) lo hace automáticamente con
`--server-dir <ruta>`.

## 2. Arrancar los resources

En `server.cfg` (ver `server.cfg.example`):

```
start aiBridge
start aiBridgeDemo
```

Si el servidor ya tiene un `server.cfg`, añade solo esas dos lineas. Ojo:
un `refresh` en consola detiene los recursos arrancados desde `server.cfg`;
despues del refresh hay que volver a hacer `start aiBridge`.

## 3. Puerto HTTP

En `mods/deathmatch/mtaserver.conf` debe estar:

```xml
<httpport>22005</httpport>
```

Es el valor por defecto de MTA, pero conviene confirmarlo. Ese puerto es el que
usa el MCP por defecto (`http://127.0.0.1:22005`).

## 4. Permisos (acl.xml)

MTA exige el derecho `general.http` para que un resource pueda exponer
funciones HTTP. Sin esto, el MCP recibe `401 Access denied, please login`.

Copia los bloques de `acl-fragment.xml` dentro del `<acl>` raiz de
`mods/deathmatch/acl.xml` y comprueba que el grupo `Everyone` referencia
`HttpAccessACL`.

Los permisos van como bloques `<acl>` con nombre, **nunca** como `<right>`
sueltos dentro de un `<group>`: MTA borra los derechos sueltos al reescribir
el archivo.

## 5. Cuenta de servicio (opcional)

El acceso anónimo funciona si `HttpAccessACL` está en `Everyone`. Si prefieres
autenticación:

```
addaccount mcpbridge <contrasena>
```

y configura en `mta-bridge.json` el `apiKey` que use el resource y las
credenciales HTTP correspondientes.

## 6. Verificar

```powershell
MtaBridgeMcp.exe --ping
```

Debe responder `{"ok": true, ...}`. Si responde 401, falta el paso 4.
Si responde "conexión rechazada", el servidor no está arrancado o el
`httpport` no coincide con el `baseAddress` del perfil.
