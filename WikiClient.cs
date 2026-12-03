using HtmlAgilityPack;
using System.Net;
using System.Text;
using System.Text.Json;

namespace MtaBridgeMcp;

/// <summary>
/// Consulta la wiki oficial de MTA:SA para obtener la documentacion de las
/// funciones y eventos de Lua.
///
/// Se scrapea la wiki directamente en lugar de usar el servicio alojado del
/// proyecto (mcp.multitheftauto.com), para que el MCP no dependa de ese
/// servicio ni de su limite de peticiones.
///
/// La wiki usa el markup actual de MediaWiki: los encabezados son
/// <h2 id="X"> dentro de un <div class="mw-heading">. Se acepta tambien el
/// formato antiguo (<h2><span id="X">) por si vuelve a cambiar.
/// </summary>
public sealed class WikiClient(HttpClient httpClient, WikiSettings settings)
{
    private readonly WikiSettings _settings = settings ?? new WikiSettings();

    /// <summary>Base de la wiki a la que se consulta.</summary>
    private string WikiRoot
    {
        get
        {
            var baseUrl = string.IsNullOrWhiteSpace(_settings.BaseUrl)
                ? new WikiSettings().BaseUrl
                : _settings.BaseUrl.Trim();

            return baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/";
        }
    }

    /// <summary>Limita las peticiones simultaneas contra la wiki.</summary>
    private readonly SemaphoreSlim _gate = new(
        Math.Clamp(settings?.MaxConcurrentRequests ?? 3, 1, 8),
        Math.Clamp(settings?.MaxConcurrentRequests ?? 3, 1, 8));

    private async Task<string> FetchStringAsync(string url)
    {
        await _gate.WaitAsync();

        try
        {
            // La wiki responde 429 cuando recibe muchas consultas seguidas.
            for (var attempt = 0; attempt < 4; attempt++)
            {
                using var response = await httpClient.GetAsync(url);

                if (response.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1 + attempt));
                    continue;
                }

                response.EnsureSuccessStatusCode();

                return await response.Content.ReadAsStringAsync();
            }

            throw new HttpRequestException($"La wiki sigue respondiendo 429 para {url}");
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<HtmlDocument> FetchPageAsync(string pageName)
    {
        var html = await FetchStringAsync(WikiRoot + pageName);
        var doc = new HtmlDocument();
        doc.LoadHtml(html);
        return doc;
    }

    private static HtmlNode? GetParserOutput(HtmlDocument doc) =>
        doc.DocumentNode.SelectSingleNode("//div[contains(@class,'mw-parser-output')]");

    private static string DecodeText(string text) =>
        WebUtility.HtmlDecode(text).Trim();

    private static string StripHtml(string html)
    {
        var doc = new HtmlDocument();
        doc.LoadHtml(html);
        return DecodeText(doc.DocumentNode.InnerText);
    }

    // ------------------------------------------------------------------
    // Secciones
    // ------------------------------------------------------------------

    /// <summary>Busca el encabezado (h2/h3) con ese id, en formato actual y antiguo.</summary>
    private static HtmlNode? FindHeading(HtmlNode content, string id) =>
        content.SelectSingleNode($".//h2[@id='{id}']")
        ?? content.SelectSingleNode($".//h3[@id='{id}']")
        ?? content.SelectSingleNode($".//h2/span[@id='{id}']")?.ParentNode
        ?? content.SelectSingleNode($".//h3/span[@id='{id}']")?.ParentNode;

    /// <summary>True si el nodo abre una seccion nueva.</summary>
    private static bool IsHeadingBlock(HtmlNode node)
    {
        if (node.Name is "h1" or "h2" or "h3")
            return true;

        if (node.Name == "div" &&
            node.GetAttributeValue("class", "").Contains("mw-heading", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    /// <summary>Nodos que pertenecen a la seccion indicada, hasta el siguiente encabezado.</summary>
    private static IEnumerable<HtmlNode> GetSectionNodes(HtmlNode content, string id)
    {
        var heading = FindHeading(content, id);
        if (heading is null)
            yield break;

        // En el markup actual el encabezado va dentro de un div mw-heading y el
        // contenido de la seccion empieza despues de ese div.
        var cursor = heading;
        var parent = heading.ParentNode;

        if (parent is not null &&
            parent.Name == "div" &&
            parent.GetAttributeValue("class", "").Contains("mw-heading", StringComparison.OrdinalIgnoreCase))
        {
            cursor = parent;
        }

        var node = cursor.NextSibling;

        while (node is not null)
        {
            if (IsHeadingBlock(node))
                yield break;

            yield return node;

            node = node.NextSibling;
        }
    }

    /// <summary>Titulo e id del encabezado que abre este nodo, si lo es.</summary>
    private static (string Title, string Id)? GetHeadingInfo(HtmlNode node)
    {
        HtmlNode? heading = null;

        if (node.Name is "h2" or "h3")
        {
            heading = node;
        }
        else if (node.Name == "div" &&
                 node.GetAttributeValue("class", "").Contains("mw-heading", StringComparison.OrdinalIgnoreCase))
        {
            heading = node.SelectSingleNode(".//h2") ?? node.SelectSingleNode(".//h3");
        }

        if (heading is null)
            return null;

        var title = DecodeText(heading.InnerText);
        var bracket = title.IndexOf('[');
        if (bracket > 0)
            title = title[..bracket].Trim();

        var id = heading.GetAttributeValue("id", "");

        if (string.IsNullOrEmpty(id))
        {
            var span = heading.SelectSingleNode(".//span[@id]");
            id = span?.GetAttributeValue("id", "") ?? "";
        }

        return (title, id);
    }

    // ------------------------------------------------------------------
    // Extracciones
    // ------------------------------------------------------------------

    private static string ExtractDescription(HtmlNode content)
    {
        var firstParagraph = content.SelectSingleNode("p");
        return firstParagraph is null ? string.Empty : DecodeText(firstParagraph.InnerText);
    }

    private static string ExtractSyntax(HtmlNode content)
    {
        var sb = new StringBuilder();
        string? pendingLabel = null;

        foreach (var node in GetSectionNodes(content, "Syntax"))
        {
            if (node.Name is "h2" or "h3")
                break;

            if (node.Name == "pre")
            {
                if (pendingLabel is not null)
                {
                    sb.AppendLine(pendingLabel);
                    pendingLabel = null;
                }

                sb.AppendLine(DecodeText(node.InnerText));
            }
            else if (node.Name == "p" && !string.IsNullOrWhiteSpace(node.InnerText))
            {
                sb.AppendLine(DecodeText(node.InnerText));
            }
            else if (node.Name == "div")
            {
                var cls = node.GetAttributeValue("class", "");

                if (cls.EndsWith("Header"))
                {
                    pendingLabel = string.Concat(node.ChildNodes
                        .Where(n => n.NodeType == HtmlNodeType.Text)
                        .Select(n => n.InnerText.Trim())).Trim();

                    if (string.IsNullOrEmpty(pendingLabel))
                        pendingLabel = null;
                }
                else if (cls.EndsWith("Content"))
                {
                    var preNodes = node.SelectNodes(".//pre");

                    if (preNodes is not null)
                    {
                        foreach (var preNode in preNodes)
                        {
                            if (pendingLabel is not null)
                            {
                                sb.AppendLine(pendingLabel);
                                pendingLabel = null;
                            }

                            sb.AppendLine(DecodeText(preNode.InnerText));
                        }
                    }
                }
            }
        }

        return sb.ToString().Trim();
    }

    /// <summary>Lista de argumentos de la seccion "Required/Optional Arguments".</summary>
    private static string ExtractArguments(HtmlNode content, string sectionId)
    {
        var sb = new StringBuilder();

        foreach (var node in GetSectionNodes(content, sectionId))
        {
            if (node.Name is "h2" or "h3")
                break;

            if (node.Name == "pre")
            {
                sb.AppendLine(DecodeText(node.InnerText));
            }
            else if (node.Name == "ul")
            {
                var items = node.SelectNodes("li");

                if (items is null)
                    continue;

                foreach (var li in items)
                    sb.AppendLine("- " + DecodeText(li.InnerText));
            }
            else if (node.Name == "p" && !string.IsNullOrWhiteSpace(node.InnerText))
            {
                sb.AppendLine(DecodeText(node.InnerText));
            }
        }

        return sb.ToString().Trim();
    }

    private static string ExtractExample(HtmlNode content)
    {
        var sb = new StringBuilder();

        foreach (var node in GetSectionNodes(content, "Example"))
        {
            if (node.Name is "h2" or "h3")
                break;

            if (node.Name == "pre")
                sb.AppendLine(DecodeText(node.InnerText));
            else if (node.Name == "p" && !string.IsNullOrWhiteSpace(node.InnerText))
                sb.AppendLine(DecodeText(node.InnerText));
        }

        return sb.ToString().Trim();
    }

    // ------------------------------------------------------------------
    // API publica
    // ------------------------------------------------------------------

    public async Task<string> GetDescriptionAsync(string functionName)
    {
        var doc = await FetchPageAsync(functionName);
        var content = GetParserOutput(doc);
        if (content is null)
            return "Page not found.";
        var result = ExtractDescription(content);
        return string.IsNullOrEmpty(result) ? "Description not found." : result;
    }

    public async Task<string> GetSyntaxAsync(string functionName)
    {
        var doc = await FetchPageAsync(functionName);
        var content = GetParserOutput(doc);
        if (content is null)
            return "Page not found.";
        var result = ExtractSyntax(content);
        return string.IsNullOrEmpty(result) ? "Syntax not found." : result;
    }

    public async Task<string> GetFunctionInformationAsync(string functionName)
    {
        var doc = await FetchPageAsync(functionName);
        var content = GetParserOutput(doc);
        if (content is null)
            return "Page not found.";

        var sb = new StringBuilder();

        var description = ExtractDescription(content);
        if (!string.IsNullOrEmpty(description))
        {
            sb.AppendLine("Description:");
            sb.AppendLine(description);
            sb.AppendLine();
        }

        var syntax = ExtractSyntax(content);
        if (!string.IsNullOrEmpty(syntax))
        {
            sb.AppendLine("Syntax:");
            sb.AppendLine(syntax);
            sb.AppendLine();
        }

        var required = ExtractArguments(content, "Required_Arguments");
        if (!string.IsNullOrEmpty(required))
        {
            sb.AppendLine("Required Arguments:");
            sb.AppendLine(required);
            sb.AppendLine();
        }

        var optional = ExtractArguments(content, "Optional_Arguments");
        if (!string.IsNullOrEmpty(optional))
        {
            sb.AppendLine("Optional Arguments:");
            sb.AppendLine(optional);
            sb.AppendLine();
        }

        var returns = ExtractArguments(content, "Returns");
        if (!string.IsNullOrEmpty(returns))
        {
            sb.AppendLine("Returns:");
            sb.AppendLine(returns);
            sb.AppendLine();
        }

        var example = ExtractExample(content);
        if (!string.IsNullOrEmpty(example))
        {
            sb.AppendLine("Example:");
            sb.AppendLine(example);
        }

        var result = sb.ToString().Trim();
        return string.IsNullOrEmpty(result) ? "No information found." : result;
    }

    public async Task<string> GetRawPageAsync(string functionName) =>
        await FetchStringAsync(WikiRoot + functionName);

    public async Task<string> GetFunctionListAsync(string pageName)
    {
        var doc = await FetchPageAsync(pageName);
        var content = GetParserOutput(doc);
        if (content is null)
            return "Page not found.";

        var sb = new StringBuilder();
        string currentSection = string.Empty;
        bool sectionPrinted = false;

        foreach (var node in content.ChildNodes)
        {
            var heading = GetHeadingInfo(node);

            if (heading is not null)
            {
                var (title, _) = heading.Value;

                if (title.Equals("Contents", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (sectionPrinted)
                    sb.AppendLine();

                currentSection = title;
                sectionPrinted = false;
                continue;
            }

            if (node.Name is not ("ul" or "p"))
                continue;

            if (string.IsNullOrEmpty(currentSection))
                continue;

            var linkNodes = node.SelectNodes(".//a");
            if (linkNodes is null)
                continue;

            var functions = new List<string>();

            foreach (var link in linkNodes)
            {
                var href = link.GetAttributeValue("href", "");
                var text = DecodeText(link.InnerText);
                var cls = link.GetAttributeValue("class", "");

                if (!href.StartsWith("/wiki/"))
                    continue;

                // Namespaces (Special:...) y paginas de concepto: no son funciones.
                if (href.Contains(':'))
                    continue;

                if (cls.Contains("mw-redirect", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (string.IsNullOrWhiteSpace(text) || text.Contains(' '))
                    continue;

                functions.Add(text);
            }

            if (functions.Count == 0)
                continue;

            if (!sectionPrinted)
            {
                sb.AppendLine(currentSection + ":");
                sectionPrinted = true;
            }

            foreach (var fn in functions)
                sb.AppendLine("  " + fn);
        }

        var result = sb.ToString().Trim();
        return string.IsNullOrEmpty(result) ? "No functions found." : result;
    }

    public async Task<string> GetEventParametersAsync(string eventName)
    {
        var doc = await FetchPageAsync(eventName);
        var content = GetParserOutput(doc);
        if (content is null)
            return "Page not found.";

        var sb = new StringBuilder();

        var parameters = ExtractArguments(content, "Parameters");

        if (string.IsNullOrEmpty(parameters))
        {
            sb.AppendLine("No parameters.");
        }
        else
        {
            sb.AppendLine("Parameters:");
            sb.AppendLine(parameters);
        }

        sb.AppendLine();

        var source = string.Empty;

        foreach (var node in GetSectionNodes(content, "Source"))
        {
            if (node.Name is "h2" or "h3")
                break;

            if (node.Name == "p" && !string.IsNullOrWhiteSpace(node.InnerText))
            {
                source = DecodeText(node.InnerText);
                break;
            }
        }

        sb.AppendLine("Source: " + (string.IsNullOrEmpty(source) ? "Not specified." : source));

        return sb.ToString().Trim();
    }

    public async Task<string> GetExampleAsync(string functionName)
    {
        var doc = await FetchPageAsync(functionName);
        var content = GetParserOutput(doc);
        if (content is null)
            return "Page not found.";
        var result = ExtractExample(content);
        return string.IsNullOrEmpty(result) ? "Example not found." : result;
    }

    /// <summary>
    /// Busca paginas en la wiki con la API de MediaWiki.
    /// </summary>
    public async Task<string> SearchWikiAsync(string query)
    {
        var api = $"{WikiRoot}api.php?action=query&list=search" +
                  $"&srsearch={Uri.EscapeDataString(query)}&format=json&srlimit=25";

        var json = await FetchStringAsync(api);

        using var document = JsonDocument.Parse(json);

        if (!document.RootElement.TryGetProperty("query", out var queryElement) ||
            !queryElement.TryGetProperty("search", out var results) ||
            results.ValueKind != JsonValueKind.Array ||
            results.GetArrayLength() == 0)
        {
            return $"No results found for '{query}'.";
        }

        var sb = new StringBuilder();

        foreach (var item in results.EnumerateArray())
        {
            var title = item.TryGetProperty("title", out var titleElement) ? titleElement.GetString() ?? "" : "";
            var snippet = item.TryGetProperty("snippet", out var snippetElement) ? snippetElement.GetString() ?? "" : "";

            sb.AppendLine($"Page: {title}");

            var description = StripHtml(snippet);
            if (!string.IsNullOrWhiteSpace(description))
                sb.AppendLine($"Description: {description}");

            sb.AppendLine($"Use with other tools: {title.Replace(' ', '_')}");
            sb.AppendLine();
        }

        return sb.ToString().Trim();
    }
}
