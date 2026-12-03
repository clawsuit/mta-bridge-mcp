--[[
    Exportaciones HTTP del puente.

    Se llaman como POST http://<host>:<httpport>/aiBridge/call/<nombre>
    con la cabecera `api-key` y un body JSON que es un array de argumentos,
    igual que cualquier export MTA con http="true".
]]

local pendingClientRuns = {}
local pendingClientExecs = {}
local nextToken = 0
local nextExecToken = 0

-- Sin esto, triggerClientEvent sobre este evento no llega al cliente.
addEvent("aiBridge:execute", true)
addEvent("aiBridge:results", true)
addEvent("aiBridge:execClient", true)
addEvent("aiBridge:execClientResults", true)
addEvent("aiBridge:clientLoaded", true)

-- El script cliente avisa al arrancar: es la prueba de que ese jugador puede
-- ejecutar tests client-side.
addEventHandler("aiBridge:clientLoaded", root, function()
    -- En un evento remoto el jugador es `client`; `source` es el elemento
    -- que el cliente pasó a triggerServerEvent.
    if isElement(client) and getElementType(client) == "player" then
        addLogEntry("[aiBridge] cliente listo: " .. getPlayerName(client), 3)
    end
end)

local function fail(message)
    return toJSON({ ok = false, error = message })
end

--- Serializa un valor Lua a algo legible/enviable.
local function encodeValue(value)
    local valueType = type(value)

    if isElement(value) then
        return "element:" .. getElementType(value) .. " " .. tostring(value)
    end

    if valueType == "table" or valueType == "boolean" or valueType == "number" or valueType == "string" then
        local encoded, json = pcall(toJSON, value)
        if encoded then
            return json
        end
    end

    return tostring(value)
end

local function findPlayer(playerName)
    local players = getElementsByType("player")

    if not playerName or playerName == "" then
        return players[1], #players
    end

    for _, player in ipairs(players) do
        if getPlayerName(player) == playerName then
            return player, #players
        end
    end

    return nil, #players
end

--------------------------------------------------------------------
-- Diagnóstico
--------------------------------------------------------------------

function httpPing()
    local allowed = requireAuth()
    if allowed then
        return allowed
    end

    -- En una llamada HTTP `resourceRoot` no es resource-data: getThisResource() sí.
    local self = getThisResource()

    return toJSON({
        ok = true,
        resource = getResourceName(self),
        state = getResourceState(self),
        serverTime = os.time(),
        players = #getElementsByType("player"),
        logSequence = getLogSequence(),
    })
end

--------------------------------------------------------------------
-- Ejecución de código arbitrario
--------------------------------------------------------------------

function httpExec(code)
    local denied = requireAuth()
    if denied then
        return denied
    end

    if type(code) ~= "string" or #code == 0 then
        return fail("code must be a non-empty string")
    end

    local chunk, compileError = loadstring("return " .. code)

    if not chunk then
        chunk, compileError = loadstring(code)
    end

    if not chunk then
        return fail("compile error: " .. tostring(compileError))
    end

    local results = { pcall(chunk) }

    if not results[1] then
        return toJSON({ ok = false, error = "runtime error: " .. tostring(results[2]) })
    end

    local values = {}

    for index = 2, #results do
        values[#values + 1] = {
            type = type(results[index]),
            value = encodeValue(results[index]),
        }
    end

    return toJSON({ ok = true, values = values })
end

--------------------------------------------------------------------
-- Control de resources
--------------------------------------------------------------------

function httpStartResource(name)
    local denied = requireAuth()
    if denied then
        return denied
    end

    local resource = getResourceFromName(name or "")

    if not resource then
        return fail("resource not found: " .. tostring(name))
    end

    local started = startResource(resource)

    return toJSON({
        ok = started == true,
        resource = name,
        state = getResourceState(resource),
    })
end

function httpRestartResource(name)
    local denied = requireAuth()
    if denied then
        return denied
    end

    local resource = getResourceFromName(name or "")

    if not resource then
        return fail("resource not found: " .. tostring(name))
    end

    local restarted = restartResource(resource)

    return toJSON({
        ok = restarted == true,
        resource = name,
        state = getResourceState(resource),
    })
end

function httpStopResource(name)
    local denied = requireAuth()
    if denied then
        return denied
    end

    local resource = getResourceFromName(name or "")

    if not resource then
        return fail("resource not found: " .. tostring(name))
    end

    local stopped = stopResource(resource)

    return toJSON({
        ok = stopped == true,
        resource = name,
        state = getResourceState(resource),
    })
end

--- Estado real de un resource. startResource/stopResource no lo reflejan en el
--- mismo instante, así que el agente consulta esto después de actuar.
function httpGetResourceState(name)
    local denied = requireAuth()
    if denied then
        return denied
    end

    local resource = getResourceFromName(name or "")

    if not resource then
        return fail("resource not found: " .. tostring(name))
    end

    return toJSON({
        ok = true,
        resource = name,
        state = getResourceState(resource),
    })
end

--------------------------------------------------------------------
-- Estado y logs
--------------------------------------------------------------------

function httpGetLogs(since)
    local denied = requireAuth()
    if denied then
        return denied
    end

    local entries, sequence = getLogs(tonumber(since) or 0)

    return toJSON({
        ok = true,
        entries = entries,
        sequence = sequence,
    })
end

function httpGetState()
    local denied = requireAuth()
    if denied then
        return denied
    end

    local players = {}

    for _, player in ipairs(getElementsByType("player")) do
        players[#players + 1] = {
            name = getPlayerName(player),
            serial = getPlayerSerial(player),
            dimension = getElementDimension(player),
            interior = getElementInterior(player),
            health = getElementHealth(player),
        }
    end

    local resources = {}
    local allResources = getResources()

    for _, resource in ipairs(allResources) do
        local state = getResourceState(resource)

        -- Sólo los que están vivos: listar 200+ resources cargados es ruido.
        if state == "running" then
            resources[#resources + 1] = {
                name = getResourceName(resource),
                state = state,
            }
        end
    end

    table.sort(resources, function(a, b)
        return a.name < b.name
    end)

    local elementCounts = {}

    for _, elementType in ipairs({
        "player", "vehicle", "ped", "object", "marker", "blip",
        "pickup", "colshape", "team", "resource",
    }) do
        local count = #getElementsByType(elementType, root, true)
        if count > 0 then
            elementCounts[elementType] = count
        end
    end

    return toJSON({
        ok = true,
        players = players,
        resources = resources,
        resourceCount = #allResources,
        elements = elementCounts,
        serverTime = os.time(),
        logSequence = getLogSequence(),
    })
end

--------------------------------------------------------------------
-- Pruebas server-side
--------------------------------------------------------------------

function httpRunServerTests(sourcesJson, filter)
    local denied = requireAuth()
    if denied then
        return denied
    end

    local decoded, wrapper = pcall(fromJSON, sourcesJson or "")

    if not decoded or type(wrapper) ~= "table" then
        return fail("sources must be JSON {\"suites\":[...]}")
    end

    local sources = toIndexedArray(wrapper.suites)

    if #sources == 0 then
        return fail("sources array is empty")
    end

    addLogEntry(string.format("[aiBridge] runServerTests: %d suite(s)", #sources), 3)

    local summary = runSuites(sources, filter)
    summary.ok = summary.ok and true or false

    addLogEntry(
        string.format("[aiBridge] tests server: %d/%d ok, %d fallos",
            summary.passed, summary.total, summary.failed),
        3
    )

    return toJSON(summary)
end

--------------------------------------------------------------------
-- Pruebas client-side
--------------------------------------------------------------------

function httpStartClientTests(sourcesJson, playerName)
    local denied = requireAuth()
    if denied then
        return denied
    end

    local player, playerCount = findPlayer(playerName)

    if not player then
        return fail(string.format("no hay cliente conectado que coincida (jugadores: %d)", playerCount))
    end

    local decoded, wrapper = pcall(fromJSON, sourcesJson or "")

    if not decoded or type(wrapper) ~= "table" or #toIndexedArray(wrapper.suites) == 0 then
        return fail("sources must be JSON {\"suites\":[...]}")
    end

    nextToken = nextToken + 1
    local token = "run" .. nextToken

    pendingClientRuns[token] = {
        player = player,
        playerName = getPlayerName(player),
        status = "running",
        started = os.time(),
        result = false,
    }

    triggerClientEvent(player, "aiBridge:execute", resourceRoot, token, sourcesJson)

    return toJSON({
        ok = true,
        token = token,
        player = getPlayerName(player),
    })
end

function httpPollClientTests(token)
    local denied = requireAuth()
    if denied then
        return denied
    end

    local run = pendingClientRuns[token or ""]

    if not run then
        return fail("unknown token: " .. tostring(token))
    end

    local timeout = tonumber(get("clientTestTimeoutSeconds")) or 60

    if run.status == "running" and (os.time() - run.started) > timeout then
        run.status = "timeout"
    end

    return toJSON({
        ok = true,
        token = token,
        status = run.status,
        player = run.playerName,
        elapsedSeconds = os.time() - run.started,
        result = run.result,
    })
end

addEventHandler("aiBridge:results", root, function(token, payload)
    local run = pendingClientRuns[token]

    if not run then
        return
    end

    -- Igual que arriba: el jugador es `client`, no `source`.
    if client ~= run.player then
        return
    end

    run.status = "done"
    run.result = payload
end)

--------------------------------------------------------------------
-- Execución Lua arbitraria en el cliente
--------------------------------------------------------------------

function httpStartClientExec(code, playerName)
    local denied = requireAuth()
    if denied then
        return denied
    end

    if type(code) ~= "string" or #code == 0 then
        return fail("code must be a non-empty string")
    end

    if #code > 262144 then
        return fail("code is too large (max 256 KB)")
    end

    local player, playerCount = findPlayer(playerName)

    if not player then
        return fail(string.format("no hay cliente conectado que coincida (jugadores: %d)", playerCount))
    end

    nextExecToken = nextExecToken + 1
    local token = "exec" .. nextExecToken

    pendingClientExecs[token] = {
        player = player,
        playerName = getPlayerName(player),
        status = "running",
        started = os.time(),
        result = false,
    }

    triggerClientEvent(player, "aiBridge:execClient", resourceRoot, token, code)

    return toJSON({
        ok = true,
        token = token,
        player = getPlayerName(player),
    })
end

function httpPollClientExec(token)
    local denied = requireAuth()
    if denied then
        return denied
    end

    local run = pendingClientExecs[token or ""]

    if not run then
        return fail("unknown token: " .. tostring(token))
    end

    local timeout = tonumber(get("clientExecTimeoutSeconds")) or 30

    if run.status == "running" and (os.time() - run.started) > timeout then
        run.status = "timeout"
    end

    return toJSON({
        ok = true,
        token = token,
        status = run.status,
        player = run.playerName,
        elapsedSeconds = os.time() - run.started,
        result = run.result,
    })
end

addEventHandler("aiBridge:execClientResults", root, function(token, payload)
    local run = pendingClientExecs[token]

    if not run then
        return
    end

    if client ~= run.player then
        return
    end

    run.status = "done"
    run.result = payload
end)

addEventHandler("onResourceStop", resourceRoot, function()
    pendingClientRuns = {}
    pendingClientExecs = {}
end)
