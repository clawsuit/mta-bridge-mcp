--[[
    Runner de pruebas compartido por servidor y cliente.

    Un archivo de pruebas es Lua que *retorna* una tabla. Se aceptan dos formas:

        return {
            ["nombre del caso"] = function()
                assert(1 + 1 == 2, "la matemática está rota")
            end,
        }

        return {
            { name = "nombre del caso", run = function() ... end },
        }

    Un caso pasa si no lanza error. `assert` es la forma normal de fallar.
]]

--- Convierte a lista indexada 1..n.
---
--- `fromJSON` de MTA devuelve las claves de un array JSON como strings ("1",
--- "2", ...), así que `#tabla` da 0 y `tabla[1]` es nil. Sin normalizar, un
--- array de suites se ve como una tabla vacía.
function toIndexedArray(value)
    if type(value) ~= "table" then
        return {}
    end

    if #value > 0 then
        return value
    end

    local items = {}

    for key, item in pairs(value) do
        local index = tonumber(key)

        if index then
            items[index] = item
        end
    end

    return items
end

--- Compila el código de un archivo de pruebas y devuelve la tabla de casos.
local function loadSuite(source)
    local chunk, err = loadstring("return " .. source)

    if not chunk then
        chunk, err = loadstring(source)
    end

    if not chunk then
        return nil, "compile error: " .. tostring(err)
    end

    local ok, suite = pcall(chunk)

    if not ok then
        return nil, "runtime error: " .. tostring(suite)
    end

    if type(suite) ~= "table" then
        return nil, "test file must return a table of tests, got " .. type(suite)
    end

    return suite
end

--- Normaliza las dos formas aceptadas a una lista ordenada de { name, fn }.
local function collectCases(suite)
    local cases = {}

    for key, value in pairs(suite) do
        if type(value) == "function" then
            cases[#cases + 1] = { name = tostring(key), fn = value }
        elseif type(value) == "table" and type(value.run) == "function" then
            cases[#cases + 1] = { name = tostring(value.name or key), fn = value.run }
        end
    end

    table.sort(cases, function(a, b)
        return a.name < b.name
    end)

    return cases
end

--- Ejecuta una suite completa. `filter` es una subcadena opcional del nombre.
--- Devuelve una tabla serializable a JSON.
function runSuite(name, source, filter)
    local startedAt = os.clock()
    local suite, loadError = loadSuite(source)

    if not suite then
        return {
            name = name,
            ok = false,
            error = loadError,
            results = {},
            passed = 0,
            failed = 1,
            durationMs = math.floor((os.clock() - startedAt) * 1000),
        }
    end

    local results = {}
    local passed, failed = 0, 0

    for _, case in ipairs(collectCases(suite)) do
        local included = not filter or filter == "" or string.find(case.name, filter, 1, true)

        if included then
            local caseStart = os.clock()
            local ok, err = pcall(case.fn)
            local durationMs = math.floor((os.clock() - caseStart) * 1000)

            results[#results + 1] = {
                name = case.name,
                ok = ok,
                error = ok and false or tostring(err),
                durationMs = durationMs,
            }

            if ok then
                passed = passed + 1
            else
                failed = failed + 1
            end
        end
    end

    return {
        name = name,
        ok = failed == 0,
        error = false,
        results = results,
        passed = passed,
        failed = failed,
        durationMs = math.floor((os.clock() - startedAt) * 1000),
    }
end

--- Ejecuta varias suites y agrega el resultado.
function runSuites(sources, filter)
    local suites = {}
    local totalPassed, totalFailed = 0, 0
    local startedAt = os.clock()

    for _, source in ipairs(sources) do
        local suite = runSuite(source.name or "unnamed", source.code or "", filter)
        suites[#suites + 1] = suite
        totalPassed = totalPassed + suite.passed
        totalFailed = totalFailed + suite.failed
    end

    return {
        ok = totalFailed == 0,
        passed = totalPassed,
        failed = totalFailed,
        total = totalPassed + totalFailed,
        durationMs = math.floor((os.clock() - startedAt) * 1000),
        suites = suites,
    }
end
