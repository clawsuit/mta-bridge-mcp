--[[
    Ejecución Lua arbitraria en el cliente, para inspección y pruebas
    síncronas. El servidor envía el código y este handler devuelve los valores
    de retorno. No espera timers, eventos ni operaciones asíncronas.
]]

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

addEvent("aiBridge:execClient", true)

addEventHandler("aiBridge:execClient", root, function(token, code)
    local payload

    local ran, runError = pcall(function()
        local chunk, compileError = loadstring("return " .. code)

        if not chunk then
            chunk, compileError = loadstring(code)
        end

        if not chunk then
            payload = { ok = false, error = "compile error: " .. tostring(compileError) }
            return
        end

        local results = { pcall(chunk) }

        if not results[1] then
            payload = { ok = false, error = "runtime error: " .. tostring(results[2]) }
            return
        end

        local values = {}

        for index = 2, #results do
            values[#values + 1] = {
                type = type(results[index]),
                value = encodeValue(results[index]),
            }
        end

        payload = { ok = true, values = values }
    end)

    if not ran then
        payload = { ok = false, error = "client exception: " .. tostring(runError) }
    end

    triggerServerEvent("aiBridge:execClientResults", resourceRoot, token, toJSON(payload))
end)