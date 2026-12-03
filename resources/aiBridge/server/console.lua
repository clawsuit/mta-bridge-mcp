--[[
    Recarga de resources y ejecución de comandos de consola.

    Este módulo complementa a server/bridge.lua con los exports httpConsole y
    httpRefreshResources. Vive aparte porque bridge.lua define `fail` como
    función local; aquí se replica para no depender de ese ámbito.
]]

local function fail(message)
    return toJSON({ ok = false, error = message })
end

--- Relée el directorio de resources (equivale al comando `refresh`).
function httpRefreshResources()
    local denied = requireAuth()
    if denied then
        return denied
    end

    local ok = refreshResources()

    return toJSON({ ok = ok == true })
end

--- Ejecuta un comando de consola: "restart carson_core", "debugscript 3", ...
function httpConsole(commandLine)
    local denied = requireAuth()
    if denied then
        return denied
    end

    if type(commandLine) ~= "string" or #commandLine == 0 then
        return fail("commandLine must be a non-empty string")
    end

    local parts = {}

    for token in commandLine:gmatch("%S+") do
        parts[#parts + 1] = token
    end

    local commandName = table.remove(parts, 1)

    if not commandName then
        return fail("empty command")
    end

    local handled = executeCommandHandler(commandName, nil, unpack(parts))

    return toJSON({
        ok = handled == true,
        command = commandName,
        args = parts,
        handled = handled == true,
    })
end
