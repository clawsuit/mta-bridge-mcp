-- Pruebas server-side del resource demo.
--
-- Se ejecutan en el entorno del puente (resource aiBridge), no en el de
-- aiBridgeDemo. Por eso llaman a las funciones exportadas con call().
--
-- Ojo: call() devuelve los valores de retorno de la función, no un booleano
-- de éxito. Sólo devuelve false + mensaje cuando la llamada falla.

local target = getResourceFromName("aiBridgeDemo")

local function callDemo(name, ...)
    assert(target, "aiBridgeDemo no está corriendo")

    local first, second = call(target, name, ...)

    if first == false and type(second) == "string" then
        error("call(" .. name .. ") falló: " .. second, 0)
    end

    return first
end

return {
    ["demoSum suma enteros"] = function()
        local result = callDemo("demoSum", 2, 3)
        assert(result == 5, "esperaba 5, obtuve " .. tostring(result))
    end,

    ["demoSum suma negativos"] = function()
        local result = callDemo("demoSum", -4, 1)
        assert(result == -3, "esperaba -3, obtuve " .. tostring(result))
    end,

    ["demoGreeting compone el saludo"] = function()
        local text = callDemo("demoGreeting", "Luis")

        assert(type(text) == "string", "debería devolver un string, obtuve " .. type(text))
        assert(string.find(text, "Luis", 1, true), "el saludo no contiene el nombre: " .. tostring(text))
    end,
}
