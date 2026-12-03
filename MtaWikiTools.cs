using ModelContextProtocol.Server;
using System.ComponentModel;

namespace MtaBridgeMcp;

/// <summary>
/// Herramientas para consultar la wiki oficial de MTA:SA: funciones, eventos,
/// sus parametros y los IDs de modelos del juego.
///
/// Se scrapea la wiki directamente (no se usa el servicio alojado del proyecto),
/// asi que el MCP no depende de ningun servicio externo.
/// </summary>
[McpServerToolType]
[Description("Herramientas para consultar la documentacion de la wiki de MTA:SA (funciones, eventos y modelos)")]
public sealed class MtaWikiTools(WikiClient wiki, GameDataProvider gameData, WikiSettings settings)
{
    private const string MtaLogoUrl = "https://wiki.multitheftauto.com/images/thumb/5/58/Mtalogo.png/100px-Mtalogo.png";

    private readonly WikiSettings _settings = settings ?? new WikiSettings();

    /// <summary>
    /// Ejecuta la consulta a la wiki y convierte cualquier fallo en un mensaje
    /// util, en lugar de la excepcion generica del servidor MCP.
    /// </summary>
    private async Task<string> Safe(Func<Task<string>> action, string contexto)
    {
        if (!_settings.Enabled)
            return "La consulta a la wiki esta desactivada en la configuracion (wiki.enabled = false).";

        try
        {
            return await action();
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return $"La wiki no tiene ninguna pagina con ese nombre ({contexto}). " +
                   "Revisa el nombre exacto o usa wiki_search para localizarlo.";
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
        {
            return $"La wiki esta limitando las peticiones ({contexto}). Reintenta en unos segundos.";
        }
        catch (HttpRequestException ex)
        {
            return $"No se pudo consultar la wiki ({contexto}): {ex.Message}";
        }
        catch (TaskCanceledException)
        {
            return $"La consulta a la wiki ({contexto}) supero el tiempo de espera. Reintenta en unos segundos.";
        }
        catch (Exception ex)
        {
            return $"Error consultando la wiki ({contexto}): {ex.Message}";
        }
    }

    [McpServerTool(IconSource = MtaLogoUrl)]
    [Description("Lista todas las funciones de Lua de MTA:SA del lado indicado, agrupadas por categoria. Lados validos: server, client, shared.")]
    public Task<string> wiki_function_list(
        [Description("server, client o shared.")] string side = "server")
    {
        return side.ToLowerInvariant() switch
        {
            "server" => Safe(() => wiki.GetFunctionListAsync("Server_Scripting_Functions"), "lista de funciones de servidor"),
            "client" => Safe(() => wiki.GetFunctionListAsync("Client_Scripting_Functions"), "lista de funciones de cliente"),
            "shared" => Safe(() => wiki.GetFunctionListAsync("Shared_Scripting_Functions"), "lista de funciones compartidas"),
            _ => Task.FromResult("Lado invalido. Usa server, client o shared."),
        };
    }

    [McpServerTool(IconSource = MtaLogoUrl)]
    [Description("Devuelve la descripcion, la sintaxis, los argumentos, el valor de retorno y un ejemplo de una funcion de la wiki de MTA:SA, por ejemplo createPed o getElementPosition.")]
    public Task<string> wiki_function_info(
        [Description("Nombre exacto de la funcion, tal como aparece en la wiki.")] string name)
        => Safe(() => wiki.GetFunctionInformationAsync(name), $"informacion de la funcion '{name}'");

    [McpServerTool(IconSource = MtaLogoUrl)]
    [Description("Lista todos los eventos de Lua de MTA:SA del lado indicado, agrupados por categoria. Lados validos: server, client.")]
    public Task<string> wiki_event_list(
        [Description("server o client.")] string side = "server")
    {
        return side.ToLowerInvariant() switch
        {
            "server" => Safe(() => wiki.GetFunctionListAsync("Server_Scripting_Events"), "lista de eventos de servidor"),
            "client" => Safe(() => wiki.GetFunctionListAsync("Client_Scripting_Events"), "lista de eventos de cliente"),
            _ => Task.FromResult("Lado invalido. Usa server o client."),
        };
    }

    [McpServerTool(IconSource = MtaLogoUrl)]
    [Description("Devuelve los parametros y la fuente de un evento de la wiki de MTA:SA, por ejemplo onPlayerJoin o onResourceStart.")]
    public Task<string> wiki_event_parameters(
        [Description("Nombre exacto del evento.")] string name)
        => Safe(() => wiki.GetEventParametersAsync(name), $"parametros del evento '{name}'");

    [McpServerTool(IconSource = MtaLogoUrl)]
    [Description("Busca en la wiki de MTA:SA paginas que coincidan con la consulta. Devuelve los nombres de pagina, que se pueden pasar a wiki_function_info o wiki_page_source.")]
    public Task<string> wiki_search(
        [Description("Texto a buscar.")] string query)
        => Safe(() => wiki.SearchWikiAsync(query), $"busqueda '{query}'");

    [McpServerTool(IconSource = MtaLogoUrl)]
    [Description("Devuelve el HTML crudo de una pagina de la wiki. Sirve como recurso de reserva cuando las otras herramientas no devuelven lo esperado.")]
    public Task<string> wiki_page_source(
        [Description("Nombre de la pagina en la wiki.")] string name)
        => Safe(() => wiki.GetRawPageAsync(name), $"codigo fuente de la pagina '{name}'");

    [McpServerTool(IconSource = MtaLogoUrl)]
    [Description("Devuelve la lista de IDs y nombres de todos los modelos de ped de GTA:SA (createPed).")]
    public Task<string> wiki_ped_models()
        => Task.FromResult(gameData.GetPedModelList());

    [McpServerTool(IconSource = MtaLogoUrl)]
    [Description("Devuelve la lista de IDs y nombres de todos los modelos de vehiculo de GTA:SA (createVehicle).")]
    public Task<string> wiki_vehicle_models()
        => Task.FromResult(gameData.GetVehicleModelList());
}
