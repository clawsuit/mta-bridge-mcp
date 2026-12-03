--[[
    Lado cliente de las pruebas.

    El servidor envía el código de las suites y este handler las ejecuta en el
    cliente del jugador conectado, devolviendo el resultado por triggerServerEvent.
]]

-- Aviso de que el resource llegó y arrancó en este cliente: sirve para saber si
-- el puente puede ejecutar tests client-side. Un timer evita depender del orden
-- entre la carga de este archivo y onClientResourceStart.
setTimer(function()
    triggerServerEvent("aiBridge:clientLoaded", resourceRoot, "1")
end, 800, 1)

addEvent("aiBridge:execute", true)

addEventHandler("aiBridge:execute", root, function(token, sourcesJson)
    local ran, runError = pcall(function()
        local decoded, wrapper = pcall(fromJSON, sourcesJson or "")
        local suites = decoded and type(wrapper) == "table" and toIndexedArray(wrapper.suites) or {}

        if #suites == 0 then
            triggerServerEvent("aiBridge:results", resourceRoot, token, toJSON({
                ok = false,
                error = "sources must be JSON {\"suites\":[...]} with at least one suite",
                suites = {},
                passed = 0,
                failed = 1,
                total = 1,
            }))
            return
        end

        local summary = runSuites(suites, nil)
        summary.ok = summary.ok and true or false

        triggerServerEvent("aiBridge:results", resourceRoot, token, toJSON(summary))
    end)

    if not ran then
        triggerServerEvent("aiBridge:results", resourceRoot, token, toJSON({
            ok = false,
            error = "client exception: " .. tostring(runError),
            suites = {},
            passed = 0,
            failed = 1,
            total = 1,
        }))
    end
end)
