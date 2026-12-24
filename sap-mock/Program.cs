using System.Text.Json;
using System.Text.RegularExpressions;
using SapMock.Middleware;
using SapMock.Models;
using SapMock.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = null;
});
builder.Services.AddSingleton<SapMockStore>();

var app = builder.Build();

app.UseMiddleware<SapGatewayAuthMiddleware>();

app.MapGet("/health", () => Results.Ok(new { status = "healthy", service = "sap-mock-odata-v2" }));

// OData V2 helper for $top, $skip, __next
static IResult ODataCollection<T>(HttpRequest req, IEnumerable<T> source)
{
    var list = source.ToList();
    var skip = int.TryParse(req.Query["$skip"], out var s) && s >= 0 ? s : 0;
    var top = int.TryParse(req.Query["$top"], out var t) && t > 0 ? t : 50;

    var page = list.Skip(skip).Take(top).ToList();
    var hasMore = skip + page.Count < list.Count;

    if (hasMore)
    {
        var baseUrl = $"{req.Scheme}://{req.Host}{req.Path}";
        var nextUrl = $"{baseUrl}?$skip={skip + top}&$top={top}";
        return Results.Ok(new
        {
            d = new
            {
                results = page,
                __next = nextUrl
            }
        });
    }

    return Results.Ok(new
    {
        d = new
        {
            results = page
        }
    });
}

// Simple OData $filter parser for "Field eq 'Value'"
static string? ExtractFilterValue(HttpRequest req, string fieldName)
{
    var filter = req.Query["$filter"].ToString();
    if (string.IsNullOrWhiteSpace(filter)) return null;
    var match = Regex.Match(filter, $@"{Regex.Escape(fieldName)}\s+eq\s+'([^']*)'", RegexOptions.IgnoreCase);
    return match.Success ? match.Groups[1].Value : null;
}

// 1. API_BUSINESS_PARTNER
app.MapGet("/sap/opu/odata/sap/API_BUSINESS_PARTNER/A_BusinessPartner", (HttpRequest req, SapMockStore store) =>
{
    IEnumerable<BusinessPartnerDto> data = store.BusinessPartners;
    if (ExtractFilterValue(req, "TaxNumber1") is { } cnpj)
        data = data.Where(bp => bp.TaxNumber1 == cnpj);
    if (ExtractFilterValue(req, "BusinessPartner") is { } bpId)
        data = data.Where(bp => bp.BusinessPartner == bpId);

    return ODataCollection(req, data);
});

// 2. API_PRODUCT_SRV
app.MapGet("/sap/opu/odata/sap/API_PRODUCT_SRV/A_Product", (HttpRequest req, SapMockStore store) =>
{
    IEnumerable<ProductDto> data = store.Products;
    if (ExtractFilterValue(req, "Product") is { } prodId)
        data = data.Where(p => p.Product == prodId);

    return ODataCollection(req, data);
});

// 3. API_MATERIAL_STOCK_SRV
app.MapGet("/sap/opu/odata/sap/API_MATERIAL_STOCK_SRV/A_MaterialStock", (HttpRequest req, SapMockStore store) =>
{
    IEnumerable<MaterialStockDto> data = store.MaterialStocks;
    if (ExtractFilterValue(req, "Material") is { } mat)
        data = data.Where(s => s.Material == mat);
    if (ExtractFilterValue(req, "Plant") is { } plant)
        data = data.Where(s => s.Plant == plant);

    return ODataCollection(req, data);
});

// 4. API_BATCH_SRV
app.MapGet("/sap/opu/odata/sap/API_BATCH_SRV/Batch", (HttpRequest req, SapMockStore store) =>
{
    IEnumerable<BatchDto> data = store.Batches;
    if (ExtractFilterValue(req, "Material") is { } mat)
        data = data.Where(b => b.Material == mat);
    if (ExtractFilterValue(req, "Batch") is { } batch)
        data = data.Where(b => b.Batch == batch);

    return ODataCollection(req, data);
});

// 5. API_SALES_ORDER_SRV (GET + POST Deep Insert)
app.MapGet("/sap/opu/odata/sap/API_SALES_ORDER_SRV/A_SalesOrder", (HttpRequest req, SapMockStore store) =>
{
    IEnumerable<SalesOrderDto> data = store.GetSalesOrders();
    if (ExtractFilterValue(req, "PurchaseOrderByCustomer") is { } poNumber)
        data = data.Where(o => string.Equals(o.PurchaseOrderByCustomer, poNumber, StringComparison.OrdinalIgnoreCase));
    if (ExtractFilterValue(req, "SoldToParty") is { } soldTo)
        data = data.Where(o => o.SoldToParty == soldTo);

    return ODataCollection(req, data);
});

app.MapPost("/sap/opu/odata/sap/API_SALES_ORDER_SRV/A_SalesOrder", (SalesOrderCreateRequest req, SapMockStore store) =>
{
    var items = new List<SalesOrderItemInput>();
    if (req.ToItemRaw is JsonElement jsonEl)
    {
        if (jsonEl.ValueKind == JsonValueKind.Array)
        {
            items = JsonSerializer.Deserialize<List<SalesOrderItemInput>>(jsonEl.GetRawText(),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];
        }
        else if (jsonEl.ValueKind == JsonValueKind.Object)
        {
            var wrapper = JsonSerializer.Deserialize<SalesOrderToItemWrapper>(jsonEl.GetRawText(),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            items = wrapper?.Results ?? [];
        }
    }

    var (order, error) = store.CreateSalesOrder(req, items);
    if (error is not null || order is null)
    {
        return Results.BadRequest(new
        {
            error = new
            {
                code = "400",
                message = new { lang = "en", value = error ?? "Invalid sales order payload." }
            }
        });
    }

    return Results.Created($"/sap/opu/odata/sap/API_SALES_ORDER_SRV/A_SalesOrder('{order.SalesOrder}')", new { d = order });
});

app.Run();

public partial class Program { }

