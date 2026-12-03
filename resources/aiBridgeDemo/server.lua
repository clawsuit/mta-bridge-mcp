-- Resource de ejemplo. Las funciones son globales a propósito: las pruebas
-- se cargan con loadstring en el entorno global del servidor.

function demoSum(a, b)
    return a + b
end

function demoGreeting(name)
    return "Hola, " .. tostring(name)
end

function demoCreateFlag()
    return createElement("demoFlag")
end
