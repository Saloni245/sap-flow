using System.Text.Json;
using SapMock.Models;

namespace SapMock.Services;

public class SapMockStore
{
    private readonly string _ordersFilePath;
    private readonly object _lock = new();
    private readonly List<SalesOrderDto> _salesOrders = [];
    private int _nextOrderNumber = 50000001;

    public IReadOnlyList<BusinessPartnerDto> BusinessPartners { get; }
    public IReadOnlyList<ProductDto> Products { get; }
    public IReadOnlyList<MaterialStockDto> MaterialStocks { get; }
    public IReadOnlyList<BatchDto> Batches { get; }

    public SapMockStore(IConfiguration configuration, ILogger<SapMockStore> logger)
    {
        var dataDir = configuration["SapMock:DataDirectory"] ?? Path.Combine(AppContext.BaseDirectory, "data");
        Directory.CreateDirectory(dataDir);
        _ordersFilePath = Path.Combine(dataDir, "sales-orders.json");

        BusinessPartners = SeedBusinessPartners();
        Products = SeedProducts();
        (MaterialStocks, Batches) = SeedStockAndBatches();

        LoadPersistedOrders(logger);
    }

    public IReadOnlyList<SalesOrderDto> GetSalesOrders()
    {
        lock (_lock)
        {
            return _salesOrders.ToList();
        }
    }

    public (SalesOrderDto? Order, string? Error) CreateSalesOrder(SalesOrderCreateRequest request, List<SalesOrderItemInput> items)
    {
        if (string.IsNullOrWhiteSpace(request.SoldToParty))
            return (null, "SoldToParty is required.");

        if (!BusinessPartners.Any(bp => bp.BusinessPartner == request.SoldToParty))
            return (null, $"BusinessPartner '{request.SoldToParty}' not found.");

        if (items.Count == 0)
            return (null, "At least one item in to_Item is required for Deep Insert.");

        foreach (var item in items)
        {
            if (!Products.Any(p => p.Product == item.Material))
                return (null, $"Material '{item.Material}' not found in A_Product.");
            if (item.RequestedQuantity <= 0)
                return (null, $"RequestedQuantity must be > 0 for material '{item.Material}'.");
        }

        lock (_lock)
        {
            var orderId = (_nextOrderNumber++).ToString();
            var itemNumber = 10;
            var orderItems = items.Select(i =>
            {
                var prod = Products.First(p => p.Product == i.Material);
                var dto = new SalesOrderItemDto
                {
                    SalesOrder = orderId,
                    SalesOrderItem = string.IsNullOrWhiteSpace(i.SalesOrderItem) ? itemNumber.ToString("D6") : i.SalesOrderItem,
                    Material = i.Material,
                    RequestedQuantity = i.RequestedQuantity,
                    RequestedQuantityUnit = string.IsNullOrWhiteSpace(i.RequestedQuantityUnit) ? prod.BaseUnit : i.RequestedQuantityUnit
                };
                itemNumber += 10;
                return dto;
            }).ToList();

            var order = new SalesOrderDto
            {
                SalesOrder = orderId,
                SalesOrderType = string.IsNullOrWhiteSpace(request.SalesOrderType) ? "OR" : request.SalesOrderType,
                SalesOrganization = string.IsNullOrWhiteSpace(request.SalesOrganization) ? "1000" : request.SalesOrganization,
                DistributionChannel = string.IsNullOrWhiteSpace(request.DistributionChannel) ? "10" : request.DistributionChannel,
                OrganizationDivision = string.IsNullOrWhiteSpace(request.OrganizationDivision) ? "00" : request.OrganizationDivision,
                SoldToParty = request.SoldToParty,
                PurchaseOrderByCustomer = request.PurchaseOrderByCustomer ?? string.Empty,
                CreationDate = ODataDateHelper.ToODataDate(DateTime.UtcNow),
                RequestedDeliveryDate = string.IsNullOrWhiteSpace(request.RequestedDeliveryDate)
                    ? ODataDateHelper.ToODataDate(DateTime.UtcNow.AddDays(3))
                    : request.RequestedDeliveryDate,
                OverallSDProcessStatus = "A",
                ToItem = new SalesOrderItemsResult { Results = orderItems }
            };

            _salesOrders.Add(order);
            PersistOrders();
            return (order, null);
        }
    }

    private void LoadPersistedOrders(ILogger logger)
    {
        if (!File.Exists(_ordersFilePath)) return;
        try
        {
            var json = File.ReadAllText(_ordersFilePath);
            var loaded = JsonSerializer.Deserialize<List<SalesOrderDto>>(json);
            if (loaded is { Count: > 0 })
            {
                _salesOrders.AddRange(loaded);
                var maxId = loaded
                    .Select(o => int.TryParse(o.SalesOrder, out var n) ? n : 50000000)
                    .Max();
                _nextOrderNumber = Math.Max(_nextOrderNumber, maxId + 1);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to load persisted sales orders from {Path}", _ordersFilePath);
        }
    }

    private void PersistOrders()
    {
        var json = JsonSerializer.Serialize(_salesOrders, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(_ordersFilePath, json);
    }

    private static List<BusinessPartnerDto> SeedBusinessPartners() =>
    [
        new()
        {
            BusinessPartner = "100001",
            BusinessPartnerFullName = "Supermercados Vale Verde Ltda",
            TaxNumber1 = "12345678000190",
            CityName = "Jundiaí",
            Region = "SP"
        },
        new()
        {
            BusinessPartner = "100002",
            BusinessPartnerFullName = "Distribuidora Alimentos Paulista S/A",
            TaxNumber1 = "98765432000110",
            CityName = "Várzea Paulista",
            Region = "SP"
        },
        new()
        {
            BusinessPartner = "100003",
            BusinessPartnerFullName = "Indústria Alimentícia Jundiaí Ltda",
            TaxNumber1 = "45678912000155",
            CityName = "Campo Limpo Paulista",
            Region = "SP"
        }
    ];

    private static List<ProductDto> SeedProducts() =>
    [
        new() { Product = "MAT-FRANGO-001", ProductDescription = "Peito de Frango Resfriado Caixa 10kg", BaseUnit = "CX", ProductGroup = "CARNES", GrossWeight = 10.5m, NetWeight = 10.0m },
        new() { Product = "MAT-OLEO-002", ProductDescription = "Óleo de Soja Refinado Balde 20L", BaseUnit = "UN", ProductGroup = "OLEOS", GrossWeight = 18.8m, NetWeight = 18.4m },
        new() { Product = "MAT-FARINHA-003", ProductDescription = "Farinha de Trigo Especial Saco 25kg", BaseUnit = "SC", ProductGroup = "FARINHAS", GrossWeight = 25.2m, NetWeight = 25.0m },
        new() { Product = "MAT-ACUCAR-004", ProductDescription = "Açúcar Cristal Tipo 1 Saco 50kg", BaseUnit = "SC", ProductGroup = "ACUCAR", GrossWeight = 50.3m, NetWeight = 50.0m },
        new() { Product = "MAT-QUEIJO-005", ProductDescription = "Queijo Mussarela Peça 4kg", BaseUnit = "PC", ProductGroup = "LATICINIOS", GrossWeight = 4.1m, NetWeight = 4.0m },
        new() { Product = "MAT-MOLHO-006", ProductDescription = "Molho de Tomate Industrial Bag 5kg", BaseUnit = "UN", ProductGroup = "MOLHOS", GrossWeight = 5.1m, NetWeight = 5.0m },
        new() { Product = "MAT-EMBAL-007", ProductDescription = "Caixa Papelão Ondulado 40x30x25", BaseUnit = "UN", ProductGroup = "EMBALAGENS", GrossWeight = 0.6m, NetWeight = 0.6m },
        new() { Product = "MAT-SAL-008", ProductDescription = "Sal Refinado Iodado Saco 25kg", BaseUnit = "SC", ProductGroup = "CONDIMENTOS", GrossWeight = 25.2m, NetWeight = 25.0m },
        new() { Product = "MAT-MANTEIGA-009", ProductDescription = "Manteiga Sem Sal Bloco 5kg", BaseUnit = "CX", ProductGroup = "LATICINIOS", GrossWeight = 5.2m, NetWeight = 5.0m },
        new() { Product = "MAT-SUCO-010", ProductDescription = "Concentrado de Laranja Tambor 200kg", BaseUnit = "UN", ProductGroup = "BEBIDAS", GrossWeight = 212.0m, NetWeight = 200.0m }
    ];

    private static (List<MaterialStockDto>, List<BatchDto>) SeedStockAndBatches()
    {
        var today = DateTime.UtcNow.Date;
        var stocks = new List<MaterialStockDto>
        {
            new() { Material = "MAT-FRANGO-001", Batch = "LOT-FR-2601", MatlWrhsStkQtyInMatlBaseUnit = 42m, MaterialBaseUnit = "CX" },
            new() { Material = "MAT-FRANGO-001", Batch = "LOT-FR-2602", MatlWrhsStkQtyInMatlBaseUnit = 150m, MaterialBaseUnit = "CX" },
            new() { Material = "MAT-OLEO-002", Batch = "LOT-OL-2601", MatlWrhsStkQtyInMatlBaseUnit = 18m, MaterialBaseUnit = "UN" }, // Low stock (< 30)
            new() { Material = "MAT-FARINHA-003", Batch = "LOT-FA-2601", MatlWrhsStkQtyInMatlBaseUnit = 85m, MaterialBaseUnit = "SC" },
            new() { Material = "MAT-QUEIJO-005", Batch = "LOT-QJ-2601", MatlWrhsStkQtyInMatlBaseUnit = 25m, MaterialBaseUnit = "PC" }, // Expiring soon + low stock
            new() { Material = "MAT-MOLHO-006", Batch = "LOT-ML-2601", MatlWrhsStkQtyInMatlBaseUnit = 60m, MaterialBaseUnit = "UN" },
            new() { Material = "MAT-MANTEIGA-009", Batch = "LOT-MT-2601", MatlWrhsStkQtyInMatlBaseUnit = 12m, MaterialBaseUnit = "CX" }, // Expiring soon + low stock
            new() { Material = "MAT-SUCO-010", Batch = "LOT-SC-2601", MatlWrhsStkQtyInMatlBaseUnit = 35m, MaterialBaseUnit = "UN" }
        };

        var batches = new List<BatchDto>
        {
            new() { Material = "MAT-FRANGO-001", Batch = "LOT-FR-2601", ShelfLifeExpirationDate = ODataDateHelper.ToODataDate(today.AddDays(4)), ManufactureDate = ODataDateHelper.ToODataDate(today.AddDays(-11)), BatchBySupplier = "AD2601" },
            new() { Material = "MAT-FRANGO-001", Batch = "LOT-FR-2602", ShelfLifeExpirationDate = ODataDateHelper.ToODataDate(today.AddDays(45)), ManufactureDate = ODataDateHelper.ToODataDate(today.AddDays(-2)), BatchBySupplier = "AD2602" },
            new() { Material = "MAT-OLEO-002", Batch = "LOT-OL-2601", ShelfLifeExpirationDate = ODataDateHelper.ToODataDate(today.AddDays(120)), ManufactureDate = ODataDateHelper.ToODataDate(today.AddDays(-30)), BatchBySupplier = "OL2601" },
            new() { Material = "MAT-FARINHA-003", Batch = "LOT-FA-2601", ShelfLifeExpirationDate = ODataDateHelper.ToODataDate(today.AddDays(90)), ManufactureDate = ODataDateHelper.ToODataDate(today.AddDays(-15)), BatchBySupplier = "FA2601" },
            new() { Material = "MAT-QUEIJO-005", Batch = "LOT-QJ-2601", ShelfLifeExpirationDate = ODataDateHelper.ToODataDate(today.AddDays(8)), ManufactureDate = ODataDateHelper.ToODataDate(today.AddDays(-22)), BatchBySupplier = "QJ2601" },
            new() { Material = "MAT-MOLHO-006", Batch = "LOT-ML-2601", ShelfLifeExpirationDate = ODataDateHelper.ToODataDate(today.AddDays(12)), ManufactureDate = ODataDateHelper.ToODataDate(today.AddDays(-48)), BatchBySupplier = "ML2601" },
            new() { Material = "MAT-MANTEIGA-009", Batch = "LOT-MT-2601", ShelfLifeExpirationDate = ODataDateHelper.ToODataDate(today.AddDays(2)), ManufactureDate = ODataDateHelper.ToODataDate(today.AddDays(-28)), BatchBySupplier = "MT2601" },
            new() { Material = "MAT-SUCO-010", Batch = "LOT-SC-2601", ShelfLifeExpirationDate = ODataDateHelper.ToODataDate(today.AddDays(180)), ManufactureDate = ODataDateHelper.ToODataDate(today.AddDays(-10)), BatchBySupplier = "SC2601" }
        };

        return (stocks, batches);
    }
}

