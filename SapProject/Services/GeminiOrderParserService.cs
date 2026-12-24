using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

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
            throw new InvalidOperationException(
                "Chave da API do Google Gemini não configurada. Defina Gemini:ApiKey em appsettings.Development.json, User Secrets ou na variável de ambiente Gemini__ApiKey.");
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
}

