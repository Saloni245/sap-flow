using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using SapProject.Data;
using SapProject.Jobs;
using SapProject.Services;
using Xunit;

namespace SapProject.Tests;

public class SapProjectCoreTests : IClassFixture<SapMockFactory>
{
    private readonly SapMockFactory _mockFactory;

    public SapProjectCoreTests(SapMockFactory mockFactory)
    {
        _mockFactory = mockFactory;
    }

    [Fact]
    public void ODataDateParser_ParsesAndFormatsLegacyDates()
    {
        var original = new DateTime(2026, 12, 30, 0, 0, 0, DateTimeKind.Utc);
        var formatted = ODataDateParser.Format(original);
        Assert.StartsWith("/Date(", formatted);
        Assert.EndsWith(")/", formatted);

        var parsed = ODataDateParser.Parse(formatted);
        Assert.NotNull(parsed);
        Assert.Equal(original, parsed.Value);
    }

    [Fact]
    public void PdfExtractorService_ExtractsTextAndSha256_FromSamplePdf()
    {
        var samplePath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "samples", "pedido_01_vale_verde_novos_skus.pdf"));
        Assert.True(File.Exists(samplePath), $"Sample PDF not found at {samplePath}");

        var bytes = File.ReadAllBytes(samplePath);
        var extractor = new PdfExtractorService();

        var (text1, hash1) = extractor.ExtractTextAndHash(bytes);
        var (_, hash2) = extractor.ExtractTextAndHash(bytes);

        Assert.Equal(hash1, hash2);
        Assert.Equal(64, hash1.Length);
        Assert.Contains("PO-2026-1001", text1);
        Assert.Contains("12.345.678/0001-90", text1);
        Assert.Contains("VV-FRG-10", text1);
    }

    [Fact]
    public async Task SapCsrfDelegatingHandler_FetchesTokenAndCreatesOrder()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SapGateway:Username"] = "sap_integ",
                ["SapGateway:Password"] = "SapFlow2026!"
            })
            .Build();

        var mockInnerHandler = _mockFactory.Server.CreateHandler();
        var csrfHandler = new SapCsrfDelegatingHandler(config)
        {
            InnerHandler = mockInnerHandler
        };

        using var httpClient = new HttpClient(csrfHandler)
        {
            BaseAddress = _mockFactory.Server.BaseAddress
        };
        var odataClient = new SapODataClient(httpClient);

        var result = await odataClient.CreateSalesOrderDeepInsertAsync(
            "100001",
            "PO-HANDLER-01",
            DateTime.UtcNow.AddDays(5),
            [new SapSalesOrderItemPayload("000010", "MAT-FRANGO-001", 20m, "CX")]);

        Assert.True(result.Success, result.RawResponse);
        Assert.Equal(201, result.StatusCode);
        Assert.False(string.IsNullOrWhiteSpace(result.SalesOrderNumber));
    }

    [Fact]
    public async Task SapIntegrationJobs_VerificarEstoqueFefo_GeneratesAlerts()
    {
        var dbOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"sapflow-fefo-{Guid.NewGuid():N}")
            .Options;

        await using var db = new AppDbContext(dbOptions);
        await DbSeeder.SeedAsync(db);

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SapGateway:Username"] = "sap_integ",
                ["SapGateway:Password"] = "SapFlow2026!"
            })
            .Build();

        var csrfHandler = new SapCsrfDelegatingHandler(config)
        {
            InnerHandler = _mockFactory.Server.CreateHandler()
        };
        using var httpClient = new HttpClient(csrfHandler)
        {
            BaseAddress = _mockFactory.Server.BaseAddress
        };
        var odataClient = new SapODataClient(httpClient);

        var job = new SapIntegrationJobs(db, odataClient, NullLogger<SapIntegrationJobs>.Instance);
        await job.VerificarEstoqueFefoAsync();

        var alerts = await db.AlertasFefo.ToListAsync();
        Assert.NotEmpty(alerts);
        Assert.Contains(alerts, a => a.MaterialSap == "MAT-MANTEIGA-009" && a.Severidade == "Critico");
        Assert.Contains(alerts, a => a.MaterialSap == "MAT-OLEO-002" && a.TipoAlerta == "EstoqueMinimo");
    }

    [Fact]
    public async Task OrderProcessingService_ApproveAndEnqueue_SavesDeParaAndEnqueuesJob()
    {
        var dbOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"sapflow-approve-{Guid.NewGuid():N}")
            .Options;

        await using var db = new AppDbContext(dbOptions);
        var pedido = new SapProject.Models.PedidoImportado
        {
            NomeArquivo = "pedido.pdf",
            HashSha256 = "abc123",
            NumeroPedidoCliente = "PO-100",
            CnpjCliente = "12345678000190",
            NomeCliente = "Supermercados Vale Verde Ltda",
            SoldToPartySap = "100001",
            Status = SapProject.Models.StatusPedido.Rascunho,
            Itens =
            [
                new SapProject.Models.PedidoImportadoItem
                {
                    CodigoSkuCliente = "VV-FRG-10",
                    DescricaoCliente = "Frango 10kg",
                    Quantidade = 5,
                    Unidade = "CX"
                }
            ]
        };
        db.PedidosImportados.Add(pedido);
        await db.SaveChangesAsync();

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SapGateway:Username"] = "sap_integ",
                ["SapGateway:Password"] = "SapFlow2026!"
            })
            .Build();

        var csrfHandler = new SapCsrfDelegatingHandler(config)
        {
            InnerHandler = _mockFactory.Server.CreateHandler()
        };
        using var httpClient = new HttpClient(csrfHandler) { BaseAddress = _mockFactory.Server.BaseAddress };
        var odataClient = new SapODataClient(httpClient);
        var gemini = new GeminiOrderParserService(new HttpClient(), config);
        var fakeJobs = new FakeBackgroundJobClient();

        var service = new OrderProcessingService(db, new PdfExtractorService(), gemini, odataClient, fakeJobs);
        var itemId = pedido.Itens[0].Id;

        var (success, error) = await service.ApproveAndEnqueueAsync(
            pedido.Id,
            "100001",
            new Dictionary<int, string> { [itemId] = "MAT-FRANGO-001" });

        Assert.True(success, error);
        Assert.Equal(SapProject.Models.StatusPedido.Aguardando, pedido.Status);
        Assert.Equal(1, fakeJobs.EnqueuedCount);

        var dePara = await db.DeParaClienteMateriais.FirstOrDefaultAsync();
        Assert.NotNull(dePara);
        Assert.Equal("12345678000190", dePara.CnpjCliente);
        Assert.Equal("VV-FRG-10", dePara.CodigoSkuCliente);
        Assert.Equal("MAT-FRANGO-001", dePara.MaterialSap);
    }

    [Fact]
    public async Task GeminiOrderParserService_WithoutApiKey_UsesFallbackForSamplePdf()
    {
        var samplePath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "samples", "pedido_01_vale_verde_novos_skus.pdf"));
        var bytes = await File.ReadAllBytesAsync(samplePath);
        var (pdfText, _) = new PdfExtractorService().ExtractTextAndHash(bytes);

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Gemini:ApiKey"] = "" })
            .Build();
        var parser = new GeminiOrderParserService(new HttpClient(), config);

        List<SapProduct> catalog =
        [
            new("MAT-FRANGO-001", "Peito de Frango Resfriado Caixa 10kg", "CX", "CARNES"),
            new("MAT-OLEO-002", "Óleo de Soja Refinado Balde 20L", "UN", "OLEOS"),
            new("MAT-QUEIJO-005", "Queijo Mussarela Peça 4kg", "PC", "LATICINIOS")
        ];

        var (order, _) = await parser.ExtractOrderAsync(pdfText, catalog);

        Assert.Equal("PO-2026-1001", order.NumeroPedido);
        Assert.Equal("12345678000190", order.Cnpj);
        Assert.Equal(3, order.Itens.Count);
        Assert.Equal("MAT-FRANGO-001", order.Itens[0].MaterialSapSugerido);
        Assert.Equal("MAT-OLEO-002", order.Itens[1].MaterialSapSugerido);
        Assert.Equal("MAT-QUEIJO-005", order.Itens[2].MaterialSapSugerido);
    }

    [Fact]
    public async Task ApproveAndEnqueueAsync_WhenAlreadyApproved_ReturnsFalse()
    {
        var dbOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"sapflow-double-{Guid.NewGuid():N}")
            .Options;

        await using var db = new AppDbContext(dbOptions);
        var pedido = new SapProject.Models.PedidoImportado
        {
            NomeArquivo = "pedido.pdf",
            HashSha256 = "hash-1",
            NumeroPedidoCliente = "PO-200",
            CnpjCliente = "12345678000190",
            NomeCliente = "Supermercados Vale Verde Ltda",
            SoldToPartySap = "100001",
            Status = SapProject.Models.StatusPedido.Rascunho,
            Itens =
            [
                new SapProject.Models.PedidoImportadoItem
                {
                    CodigoSkuCliente = "VV-FRG-10",
                    DescricaoCliente = "Frango 10kg",
                    Quantidade = 5,
                    Unidade = "CX"
                }
            ]
        };
        db.PedidosImportados.Add(pedido);
        await db.SaveChangesAsync();

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SapGateway:Username"] = "sap_integ",
                ["SapGateway:Password"] = "SapFlow2026!"
            })
            .Build();
        var csrfHandler = new SapCsrfDelegatingHandler(config) { InnerHandler = _mockFactory.Server.CreateHandler() };
        using var httpClient = new HttpClient(csrfHandler) { BaseAddress = _mockFactory.Server.BaseAddress };
        var odataClient = new SapODataClient(httpClient);
        var fakeJobs = new FakeBackgroundJobClient();
        var service = new OrderProcessingService(db, new PdfExtractorService(), new GeminiOrderParserService(new HttpClient(), config), odataClient, fakeJobs);

        var itemId = pedido.Itens[0].Id;
        var first = await service.ApproveAndEnqueueAsync(pedido.Id, "100001", new Dictionary<int, string> { [itemId] = "MAT-FRANGO-001" });
        var second = await service.ApproveAndEnqueueAsync(pedido.Id, "100001", new Dictionary<int, string> { [itemId] = "MAT-FRANGO-001" });

        Assert.True(first.Success);
        Assert.False(second.Success);
        Assert.Equal(1, fakeJobs.EnqueuedCount);
    }

    [Fact]
    public async Task ProcessarPedidoSapAsync_WhenOrderAlreadyExistsInSap_SyncsWithoutDuplicatePost()
    {
        var dbOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"sapflow-prepost-{Guid.NewGuid():N}")
            .Options;

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SapGateway:Username"] = "sap_integ",
                ["SapGateway:Password"] = "SapFlow2026!"
            })
            .Build();
        var csrfHandler = new SapCsrfDelegatingHandler(config) { InnerHandler = _mockFactory.Server.CreateHandler() };
        using var httpClient = new HttpClient(csrfHandler) { BaseAddress = _mockFactory.Server.BaseAddress };
        var odataClient = new SapODataClient(httpClient);

        var poNum = $"PO-PREPOST-{Guid.NewGuid():N}"[..18];
        var created = await odataClient.CreateSalesOrderDeepInsertAsync(
            "100001", poNum, DateTime.UtcNow.AddDays(3),
            [new SapSalesOrderItemPayload("000010", "MAT-FRANGO-001", 3m, "CX")]);
        Assert.True(created.Success);

        await using var db = new AppDbContext(dbOptions);
        var pedido = new SapProject.Models.PedidoImportado
        {
            NomeArquivo = "pedido.pdf",
            HashSha256 = "hash-prepost",
            NumeroPedidoCliente = poNum,
            CnpjCliente = "12345678000190",
            SoldToPartySap = "100001",
            Status = SapProject.Models.StatusPedido.Aguardando,
            Itens =
            [
                new SapProject.Models.PedidoImportadoItem
                {
                    CodigoSkuCliente = "VV-FRG-10",
                    MaterialSap = "MAT-FRANGO-001",
                    Quantidade = 3m,
                    Unidade = "CX"
                }
            ]
        };
        db.PedidosImportados.Add(pedido);
        await db.SaveChangesAsync();

        var job = new SapIntegrationJobs(db, odataClient, NullLogger<SapIntegrationJobs>.Instance);
        await job.ProcessarPedidoSapAsync(pedido.Id);

        Assert.Equal(SapProject.Models.StatusPedido.Sincronizado, pedido.Status);
        Assert.Equal(created.SalesOrderNumber, pedido.SalesOrderSap);
    }

    private sealed class FakeBackgroundJobClient : Hangfire.IBackgroundJobClient
    {
        public int EnqueuedCount { get; private set; }

        public string Create(Hangfire.Common.Job job, Hangfire.States.IState state)
        {
            EnqueuedCount++;
            return Guid.NewGuid().ToString("N");
        }

        public bool ChangeState(string jobId, Hangfire.States.IState state, string expectedState) => true;
    }
}

