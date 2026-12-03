-- Pruebas client-side: se ejecutan en el cliente del jugador conectado, dentro
-- del entorno del puente. Igual que en el servidor, el resource bajo prueba
-- debe exportar lo que se quiera comprobar.

local target = getResourceFromName("aiBridgeDemo")

local function callDemo(name, ...)
    assert(target, "aiBridgeDemo no está corriendo en el cliente")

    local first, second = call(target, name, ...)

    if first == false and type(second) == "string" then
        error("call(" .. name .. ") falló: " .. second, 0)
    end

    return first
end

return {
    ["el cliente tiene root"] = function()
        assert(isElement(root), "root no existe en el cliente")
    end,

    ["el cliente conoce la pantalla"] = function()
        local width, height = guiGetScreenSize()

        assert(type(width) == "number" and width > 0, "ancho inválido: " .. tostring(width))
        assert(type(height) == "number" and height > 0, "alto inválido: " .. tostring(height))
    end,

    ["el resource demo responde en el cliente"] = function()
        local ready = callDemo("demoClientReady")

        assert(ready == true, "demoClientReady devolvió " .. tostring(ready))
    end,
}
