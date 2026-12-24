using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace SapProject.Services;

public record GeminiExtractedOrder(
    [property: JsonPropertyName("numeroPedido")] string NumeroPedido,
    [property: JsonPropertyName("cnpj")] string Cnpj,
    [property: JsonPropertyName("nomeCliente")] string NomeCliente,
    [property: JsonPropertyName("dataEntrega")] string? DataEntrega,
    [property: JsonPropertyName("itens")] List<GeminiExtractedItem> Itens);

public record GeminiExtractedItem(
    [property: JsonPropertyName("codigoSkuCliente")] string CodigoSkuCliente,
    [property: JsonPropertyName("descricaoCliente")] string DescricaoCliente,
    [property: JsonPropertyName("quantidade")] decimal Quantidade,
    [property: JsonPropertyName("unidade")] string Unidade,
    [property: JsonPropertyName("materialSapSugerido")] string? MaterialSapSugerido,
    [property: JsonPropertyName("confiancaSugestao")] decimal? ConfiancaSugestao);

public class GeminiOrderParserService(HttpClient httpClient, IConfiguration configuration)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public async Task<(GeminiExtractedOrder Order, string RawJson)> ExtractOrderAsync(
        string pdfText,
        IReadOnlyList<SapProduct> sapCatalog,
        CancellationToken ct = default)
    {
        var apiKey = configuration["Gemini:ApiKey"];
        if (string.IsNullOrWhiteSpace(apiKey) || apiKey == "your_gemini_api_key_here")
        {
            return ExtractFallbackLocal(pdfText, sapCatalog);
        }

        var model = configuration["Gemini:Model"] ?? "gemini-3.5-flash-lite";
        var catalogLines = string.Join("\n", sapCatalog.Select(p =>
            $"- {p.Product} | {p.ProductDescription} | Unidade: {p.BaseUnit}"));

        var prompt = $$"""
            Você é um especialista em extração de pedidos de compra B2B para integração SAP S/4HANA.
            Analise o texto extraído de um PDF de pedido de compra e retorne ESTRITAMENTE um JSON válido no formato especificado.

            Catálogo oficial de Materiais SAP (API_PRODUCT_SRV):
            {{catalogLines}}

            Para cada item do pedido, extraia codigoSkuCliente, descricaoCliente, quantidade e unidade.
            Além disso, sugira o campo "materialSapSugerido" escolhendo o código exato do catálogo acima que melhor corresponde à descrição do item (ou null se não houver correspondência plausível), e informe "confiancaSugestao" de 0.0 a 1.0.
            No campo "cnpj", retorne apenas os 14 dígitos numéricos.
            No campo "dataEntrega", retorne no formato YYYY-MM-DD (ou null se não constar).

            Schema JSON obrigatório:
            {
              "numeroPedido": "string",
              "cnpj": "string",
              "nomeCliente": "string",
              "dataEntrega": "YYYY-MM-DD ou null",
              "itens": [
                {
                  "codigoSkuCliente": "string",
                  "descricaoCliente": "string",
                  "quantidade": 10.0,
                  "unidade": "string",
                  "materialSapSugerido": "string ou null",
                  "confiancaSugestao": 0.95
                }
              ]
            }

            Texto do PDF:
            {{pdfText}}
            """;

        var requestBody = new
        {
            contents = new[]
            {
                new
                {
                    parts = new[] { new { text = prompt } }
                }
            },
            generationConfig = new
            {
                responseMimeType = "application/json",
                temperature = 0.1
            }
        };

        var url = $"https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent?key={apiKey}";
        using var content = new StringContent(JsonSerializer.Serialize(requestBody), Encoding.UTF8, "application/json");
        using var response = await httpClient.PostAsync(url, content, ct);
        var responseText = await response.Content.ReadAsStringAsync(ct);

        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Erro ao chamar Gemini API ({(int)response.StatusCode}): {responseText}");
        }

        using var doc = JsonDocument.Parse(responseText);
        var rawJson = doc.RootElement
            .GetProperty("candidates")[0]
            .GetProperty("content")
            .GetProperty("parts")[0]
            .GetProperty("text")
            .GetString();

        if (string.IsNullOrWhiteSpace(rawJson))
            throw new InvalidOperationException("Gemini API retornou resposta vazia.");

        var parsed = JsonSerializer.Deserialize<GeminiExtractedOrder>(rawJson, JsonOptions)
                     ?? throw new InvalidOperationException("Não foi possível desserializar o JSON retornado pelo Gemini.");

        return (parsed, rawJson);
    }

    /// <summary>
    /// Fallback parser when GEMINI_API_KEY is not configured, allowing /samples and structured B2B PDFs to work out of the box.
    /// </summary>
    private static (GeminiExtractedOrder Order, string RawJson) ExtractFallbackLocal(
        string pdfText,
        IReadOnlyList<SapProduct> sapCatalog)
    {
        var poMatch = Regex.Match(pdfText, @"(PO-\d{4}-\d+)", RegexOptions.IgnoreCase);
        var cnpjMatch = Regex.Match(pdfText, @"\d{2}\.?\d{3}\.?\d{3}/?\d{4}-?\d{2}");
        var clienteMatch = Regex.Match(pdfText, @"Cliente:\s*(.+?)(?=CNPJ:|$)", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        var entregaMatch = Regex.Match(pdfText, @"Entrega Desejada:\s*(\d{4}-\d{2}-\d{2})", RegexOptions.IgnoreCase);

        var numeroPedido = poMatch.Success ? poMatch.Groups[1].Value : $"PO-{DateTime.UtcNow:yyyyMMddHHmm}";
        var cnpj = cnpjMatch.Success ? new string(cnpjMatch.Value.Where(char.IsDigit).ToArray()) : string.Empty;
        var nomeCliente = clienteMatch.Success ? clienteMatch.Groups[1].Value.Trim() : "Cliente B2B";
        var dataEntrega = entregaMatch.Success ? entregaMatch.Groups[1].Value : null;

        var itens = new List<GeminiExtractedItem>();
        var itemRegex = new Regex(@"([A-Z]{2,5}-[A-Z0-9-]+)\s*\|\s*([^|\r\n]+?)\s*\|\s*(\d+(?:[.,]\d+)?)\s*\|\s*(CX|UN|PC|SC|KG)", RegexOptions.IgnoreCase);

        foreach (Match m in itemRegex.Matches(pdfText))
        {
            var sku = m.Groups[1].Value.Trim();
            var desc = m.Groups[2].Value.Trim();
            var qtyRaw = m.Groups[3].Value.Replace(',', '.');
            var qty = decimal.TryParse(qtyRaw, NumberStyles.Any, CultureInfo.InvariantCulture, out var q) ? q : 1m;
            var unit = m.Groups[4].Value.Trim().ToUpperInvariant();

            var (suggestedMat, confidence) = MatchCatalogByKeywords(desc, sapCatalog);
            itens.Add(new GeminiExtractedItem(sku, desc, qty, unit, suggestedMat, confidence));
        }

        var order = new GeminiExtractedOrder(numeroPedido, cnpj, nomeCliente, dataEntrega, itens);
        var rawJson = JsonSerializer.Serialize(order, new JsonSerializerOptions { WriteIndented = true });
        return (order, rawJson);
    }

    private static (string? Material, decimal? Confidence) MatchCatalogByKeywords(string description, IReadOnlyList<SapProduct> catalog)
    {
        var tokens = description.Split([' ', '-', '/', '.'], StringSplitOptions.RemoveEmptyEntries)
            .Where(t => t.Length >= 4)
            .Select(t => RemoveDiacritics(t).ToLowerInvariant())
            .ToHashSet();

        if (tokens.Count == 0 || catalog.Count == 0)
            return (null, null);

        SapProduct? best = null;
        var bestScore = 0;

        foreach (var prod in catalog)
        {
            var prodTokens = RemoveDiacritics(prod.ProductDescription).ToLowerInvariant()
                .Split([' ', '-', '/', '.'], StringSplitOptions.RemoveEmptyEntries);
            var score = prodTokens.Count(t => tokens.Contains(t));
            if (score > bestScore)
            {
                bestScore = score;
                best = prod;
            }
        }

        return best is not null && bestScore > 0
            ? (best.Product, Math.Min(0.95m, 0.50m + bestScore * 0.15m))
            : (null, null);
    }

    private static string RemoveDiacritics(string text)
    {
        var normalized = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(normalized.Length);
        foreach (var c in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sb.Append(c);
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }
}

