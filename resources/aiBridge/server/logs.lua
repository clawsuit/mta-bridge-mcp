--[[
    Buffer circular de mensajes de debug del servidor.

    Permite al agente pedir "qué se rompió desde la última vez que miré"
    sin tener que releer el log completo del servidor.
]]

local entries = {}
local sequence = 0
local maxEntries = 500

local function push(level, message, file, line)
    sequence = sequence + 1

    entries[#entries + 1] = {
        seq = sequence,
        level = tonumber(level) or 0,
        message = tostring(message),
        file = file or false,
        line = line or false,
        time = os.time(),
    }

    while #entries > maxEntries do
        table.remove(entries, 1)
    end
end

--- Añade una entrada propia al buffer (útil para marcar hitos del agente).
function addLogEntry(message, level)
    push(level or 0, message)
end

local function onDebugMessageHandler(message, level, file, line)
    push(level, message, file, line)
    return false
end

addEventHandler("onDebugMessage", root, onDebugMessageHandler)

--- Devuelve las entradas con seq mayor que `since`.
function getLogs(since)
    since = tonumber(since) or 0

    local out = {}
    for _, entry in ipairs(entries) do
        if entry.seq > since then
            out[#out + 1] = entry
        end
    end

    return out, sequence
end

--- Último número de secuencia emitido; el agente lo usa como cursor.
function getLogSequence()
    return sequence
end

addEventHandler("onResourceStart", resourceRoot, function()
    local configured = tonumber(get("maxLogEntries"))
    if configured and configured > 0 then
        maxEntries = configured
    end
end)
