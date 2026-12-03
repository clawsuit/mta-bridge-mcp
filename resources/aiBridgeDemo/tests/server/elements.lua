-- Pruebas de elementos: crean y destruyen objetos reales del árbol.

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
    ["demoCreateFlag crea un elemento válido"] = function()
        local flag = callDemo("demoCreateFlag")

        assert(isElement(flag), "debería devolver un elemento, obtuve " .. type(flag))
        assert(getElementType(flag) == "demoFlag", "tipo inesperado: " .. tostring(getElementType(flag)))

        destroyElement(flag)
    end,

    ["el elemento destruido deja de existir"] = function()
        local flag = callDemo("demoCreateFlag")

        assert(isElement(flag), "debería devolver un elemento")

        destroyElement(flag)

        assert(not isElement(flag), "el elemento debería haber sido destruido")
    end,

    ["root sigue existiendo"] = function()
        assert(isElement(root), "root no existe")
        assert(getElementType(root) == "root", "root tiene un tipo inesperado")
    end,
}
