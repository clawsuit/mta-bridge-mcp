--[[
    Autenticación del puente.

    Cada petición HTTP debe traer la cabecera `api-key` con el valor de la
    setting protegida @apiKey. Si la key está en "default" el puente sigue
    funcionando pero avisa en el log del servidor.
]]

local cachedKey = nil

local function currentKey()
    if cachedKey then
        return cachedKey
    end

    local value = get("@apiKey")
    if type(value) == "string" and #value > 0 then
        cachedKey = value
    else
        cachedKey = "default"
    end

    return cachedKey
end

--- Devuelve true si la petición está autorizada, o false más el motivo.
function verifyApiKey()
    if type(requestHeaders) ~= "table" then
        return false, "not an HTTP request"
    end

    local provided = requestHeaders["api-key"]
    if type(provided) ~= "string" or #provided == 0 then
        return false, "missing api-key header"
    end

    if provided ~= currentKey() then
        return false, "invalid api-key"
    end

    return true
end

--- Devuelve nil si todo va bien, o el JSON de error si no está autorizado.
function requireAuth()
    local allowed, reason = verifyApiKey()
    if not allowed then
        return toJSON({ ok = false, error = "unauthorised", reason = reason })
    end
    return nil
end

addEventHandler("onResourceStart", resourceRoot, function()
    cachedKey = nil

    if currentKey() == "default" then
        outputServerLog("[aiBridge] Usando la API key por defecto. Cambiala con set(\"@apiKey\", \"...\") o desde el panel de admin.")
    end
end)
