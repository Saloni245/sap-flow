using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SapProject.Services;

public record SapBusinessPartner(
    string BusinessPartner,
    string BusinessPartnerFullName,
    string TaxNumber1,
    string SalesOrganization,
    string DistributionChannel,
    string OrganizationDivision);

public record SapProduct(
    string Product,
    string ProductDescription,
    string BaseUnit,
    string ProductGroup);

public record SapMaterialStock(
    string Material,
    string Plant,
    string StorageLocation,
    string Batch,
    decimal MatlWrhsStkQtyInMatlBaseUnit,
    string MaterialBaseUnit);

public record SapBatch(
    string Material,
    string BatchIdentifyingPlant,
    string Batch,
    string ShelfLifeExpirationDate,
    string ManufactureDate);

public record SapSalesOrderItemPayload(
    string SalesOrderItem,
    string Material,
    decimal RequestedQuantity,
    string RequestedQuantityUnit);

public record SapSalesOrderLookup(
    string SalesOrder,
    string SoldToParty,
    string PurchaseOrderByCustomer);

public record SapSalesOrderDeepInsertResult(
    bool Success,
    int StatusCode,
    string? SalesOrderNumber,
    string PayloadSent,
    string RawResponse);

public class SapODataClient(HttpClient httpClient)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public async Task<SapBusinessPartner?> GetBusinessPartnerByCnpjAsync(string cnpjDigits, CancellationToken ct = default)
    {
        var cleanCnpj = new string(cnpjDigits.Where(char.IsDigit).ToArray());
        if (string.IsNullOrWhiteSpace(cleanCnpj)) return null;

        var url = $"/sap/opu/odata/sap/API_BUSINESS_PARTNER/A_BusinessPartner?$filter=TaxNumber1 eq '{cleanCnpj}'";
        var items = await GetAllPaginatedAsync<SapBusinessPartner>(url, ct);
        return items.FirstOrDefault();
    }

    public Task<List<SapProduct>> GetProductsAsync(CancellationToken ct = default)
        => GetAllPaginatedAsync<SapProduct>("/sap/opu/odata/sap/API_PRODUCT_SRV/A_Product", ct);

    public Task<List<SapMaterialStock>> GetMaterialStocksAsync(CancellationToken ct = default)
        => GetAllPaginatedAsync<SapMaterialStock>("/sap/opu/odata/sap/API_MATERIAL_STOCK_SRV/A_MaterialStock", ct);

    public Task<List<SapBatch>> GetBatchesAsync(CancellationToken ct = default)
        => GetAllPaginatedAsync<SapBatch>("/sap/opu/odata/sap/API_BATCH_SRV/Batch", ct);

    public async Task<SapSalesOrderLookup?> FindSalesOrderByCustomerPoAsync(
        string purchaseOrderByCustomer,
        string? soldToParty = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(purchaseOrderByCustomer)) return null;

        var escapedPo = purchaseOrderByCustomer.Replace("'", "''");
        var url = $"/sap/opu/odata/sap/API_SALES_ORDER_SRV/A_SalesOrder?$filter=PurchaseOrderByCustomer eq '{Uri.EscapeDataString(escapedPo)}'";
        var orders = await GetAllPaginatedAsync<SapSalesOrderLookup>(url, ct);

        return string.IsNullOrWhiteSpace(soldToParty)
            ? orders.FirstOrDefault()
            : orders.FirstOrDefault(o => o.SoldToParty == soldToParty);
    }

    public async Task<SapSalesOrderDeepInsertResult> CreateSalesOrderDeepInsertAsync(
        string soldToParty,
        string purchaseOrderByCustomer,
        DateTime? requestedDeliveryDate,
        List<SapSalesOrderItemPayload> items,
        CancellationToken ct = default)
    {
        var payloadObj = new
        {
            SalesOrderType = "OR",
            SalesOrganization = "1000",
            DistributionChannel = "10",
            OrganizationDivision = "00",
            SoldToParty = soldToParty,
            PurchaseOrderByCustomer = purchaseOrderByCustomer,
            RequestedDeliveryDate = ODataDateParser.Format(requestedDeliveryDate ?? DateTime.UtcNow.AddDays(3)),
            to_Item = new
            {
                results = items
            }
        };

        var jsonPayload = JsonSerializer.Serialize(payloadObj, new JsonSerializerOptions { WriteIndented = true });
        using var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
        using var response = await httpClient.PostAsync("/sap/opu/odata/sap/API_SALES_ORDER_SRV/A_SalesOrder", content, ct);
        var rawResponse = await response.Content.ReadAsStringAsync(ct);

        if (!response.IsSuccessStatusCode)
        {
            return new SapSalesOrderDeepInsertResult(false, (int)response.StatusCode, null, jsonPayload, rawResponse);
        }

        string? salesOrderNumber = null;
        try
        {
            using var doc = JsonDocument.Parse(rawResponse);
            if (doc.RootElement.TryGetProperty("d", out var dEl) &&
                dEl.TryGetProperty("SalesOrder", out var soEl))
            {
                salesOrderNumber = soEl.GetString();
            }
        }
        catch
        {
            // Keep rawResponse for diagnostics
        }

        return new SapSalesOrderDeepInsertResult(true, (int)response.StatusCode, salesOrderNumber, jsonPayload, rawResponse);
    }

    private async Task<List<T>> GetAllPaginatedAsync<T>(string initialUrl, CancellationToken ct)
    {
        var results = new List<T>();
        string? nextUrl = initialUrl;

        while (!string.IsNullOrWhiteSpace(nextUrl))
        {
            using var response = await httpClient.GetAsync(nextUrl, ct);
            response.EnsureSuccessStatusCode();
            var json = await response.Content.ReadAsStringAsync(ct);
            var envelope = JsonSerializer.Deserialize<ODataV2Response<T>>(json, JsonOptions);

            if (envelope?.D?.Results is { Count: > 0 })
                results.AddRange(envelope.D.Results);

            nextUrl = envelope?.D?.Next;
        }

        return results;
    }

    private class ODataV2Response<T>
    {
        [JsonPropertyName("d")]
        public ODataV2Data<T>? D { get; set; }
    }

    private class ODataV2Data<T>
    {
        [JsonPropertyName("results")]
        public List<T> Results { get; set; } = [];

        [JsonPropertyName("__next")]
        public string? Next { get; set; }
    }
}

