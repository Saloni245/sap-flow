using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using SapMock.Services;
using Xunit;

namespace SapProject.Tests;

public class SapMockFactory : WebApplicationFactory<SapMockStore>
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"sapmock-tests-{Guid.NewGuid():N}");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("SapMock:DataDirectory", _tempDir);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, true); } catch { }
        }
    }
}

public class SapMockODataTests : IClassFixture<SapMockFactory>
{
    private readonly SapMockFactory _factory;

    public SapMockODataTests(SapMockFactory factory)
    {
        _factory = factory;
    }

    private static void AddBasicAuth(HttpClient client)
    {
        var creds = Convert.ToBase64String(Encoding.UTF8.GetBytes("sap_integ:SapFlow2026!"));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", creds);
    }

    [Fact]
    public async Task GetProducts_WithoutBasicAuth_Returns401()
    {
        using var client = _factory.CreateClient();
        var res = await client.GetAsync("/sap/opu/odata/sap/API_PRODUCT_SRV/A_Product");
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task PostSalesOrder_WithoutCsrfToken_Returns403()
    {
        using var client = _factory.CreateClient();
        AddBasicAuth(client);

        var content = new StringContent("{}", Encoding.UTF8, "application/json");
        var res = await client.PostAsync("/sap/opu/odata/sap/API_SALES_ORDER_SRV/A_SalesOrder", content);

        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.True(res.Headers.TryGetValues("X-CSRF-Token", out var vals));
        Assert.Contains("Required", vals);
    }

    [Fact]
    public async Task CsrfFetchAndDeepInsert_CreatesSalesOrderAndPersists()
    {
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            HandleCookies = true
        });
        AddBasicAuth(client);

        // 1. Fetch CSRF token
        using var fetchReq = new HttpRequestMessage(HttpMethod.Get, "/sap/opu/odata/sap/API_SALES_ORDER_SRV/A_SalesOrder?$top=1");
        fetchReq.Headers.Add("X-CSRF-Token", "Fetch");
        var fetchRes = await client.SendAsync(fetchReq);
        fetchRes.EnsureSuccessStatusCode();

        var token = fetchRes.Headers.GetValues("X-CSRF-Token").First();
        Assert.False(string.IsNullOrWhiteSpace(token));

        // 2. POST Deep Insert
        var payload = new
        {
            SalesOrderType = "OR",
            SoldToParty = "100001",
            PurchaseOrderByCustomer = "PO-TEST-999",
            to_Item = new
            {
                results = new[]
                {
                    new { SalesOrderItem = "000010", Material = "MAT-FRANGO-001", RequestedQuantity = 10m, RequestedQuantityUnit = "CX" },
                    new { SalesOrderItem = "000020", Material = "MAT-OLEO-002", RequestedQuantity = 5m, RequestedQuantityUnit = "UN" }
                }
            }
        };

        using var postReq = new HttpRequestMessage(HttpMethod.Post, "/sap/opu/odata/sap/API_SALES_ORDER_SRV/A_SalesOrder");
        postReq.Headers.Add("X-CSRF-Token", token);
        postReq.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        var postRes = await client.SendAsync(postReq);
        Assert.Equal(HttpStatusCode.Created, postRes.StatusCode);

        var body = await postRes.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var salesOrder = doc.RootElement.GetProperty("d").GetProperty("SalesOrder").GetString();
        Assert.StartsWith("5000", salesOrder);

        var items = doc.RootElement.GetProperty("d").GetProperty("to_Item").GetProperty("results");
        Assert.Equal(2, items.GetArrayLength());
    }

    [Fact]
    public async Task GetProducts_PaginationWithTopAndSkip_ReturnsNextLink()
    {
        using var client = _factory.CreateClient();
        AddBasicAuth(client);

        var res = await client.GetAsync("/sap/opu/odata/sap/API_PRODUCT_SRV/A_Product?$top=3&$skip=0");
        res.EnsureSuccessStatusCode();

        var json = await res.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        var d = doc.RootElement.GetProperty("d");

        Assert.Equal(3, d.GetProperty("results").GetArrayLength());
        Assert.True(d.TryGetProperty("__next", out var nextEl));
        Assert.Contains("$skip=3", nextEl.GetString());
    }

    [Fact]
    public async Task GetBusinessPartner_FilterByTaxNumber1_ReturnsMatchingPartner()
    {
        using var client = _factory.CreateClient();
        AddBasicAuth(client);

        var res = await client.GetAsync("/sap/opu/odata/sap/API_BUSINESS_PARTNER/A_BusinessPartner?$filter=TaxNumber1 eq '12345678000190'");
        res.EnsureSuccessStatusCode();

        var json = await res.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        var results = doc.RootElement.GetProperty("d").GetProperty("results");

        Assert.Equal(1, results.GetArrayLength());
        Assert.Equal("100001", results[0].GetProperty("BusinessPartner").GetString());
    }

    [Fact]
    public async Task GetSalesOrder_FilterByPurchaseOrderByCustomer_ReturnsMatchingOrder()
    {
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        AddBasicAuth(client);

        using var fetchReq = new HttpRequestMessage(HttpMethod.Get, "/sap/opu/odata/sap/API_SALES_ORDER_SRV/A_SalesOrder?$top=1");
        fetchReq.Headers.Add("X-CSRF-Token", "Fetch");
        var fetchRes = await client.SendAsync(fetchReq);
        var token = fetchRes.Headers.GetValues("X-CSRF-Token").First();

        var poNum = $"PO-FILTER-{Guid.NewGuid():N}"[..18];
        var payload = new
        {
            SoldToParty = "100001",
            PurchaseOrderByCustomer = poNum,
            to_Item = new { results = new[] { new { Material = "MAT-FRANGO-001", RequestedQuantity = 2m } } }
        };

        using var postReq = new HttpRequestMessage(HttpMethod.Post, "/sap/opu/odata/sap/API_SALES_ORDER_SRV/A_SalesOrder");
        postReq.Headers.Add("X-CSRF-Token", token);
        postReq.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        var postRes = await client.SendAsync(postReq);
        Assert.Equal(HttpStatusCode.Created, postRes.StatusCode);

        var filterRes = await client.GetAsync($"/sap/opu/odata/sap/API_SALES_ORDER_SRV/A_SalesOrder?$filter=PurchaseOrderByCustomer eq '{poNum}'");
        filterRes.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await filterRes.Content.ReadAsStringAsync());
        var results = doc.RootElement.GetProperty("d").GetProperty("results");
        Assert.Equal(1, results.GetArrayLength());
        Assert.Equal(poNum, results[0].GetProperty("PurchaseOrderByCustomer").GetString());
    }
}

