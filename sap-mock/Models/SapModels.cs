using System.Text.Json.Serialization;

namespace SapMock.Models;

public static class ODataDateHelper
{
    public static string ToODataDate(DateTime utcDate)
    {
        var ms = new DateTimeOffset(DateTime.SpecifyKind(utcDate, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
        return $"/Date({ms})/";
    }
}

public class BusinessPartnerDto
{
    public string BusinessPartner { get; set; } = string.Empty;
    public string BusinessPartnerFullName { get; set; } = string.Empty;
    public string TaxNumber1 { get; set; } = string.Empty;
    public string SalesOrganization { get; set; } = "1000";
    public string DistributionChannel { get; set; } = "10";
    public string OrganizationDivision { get; set; } = "00";
    public string CityName { get; set; } = string.Empty;
    public string Region { get; set; } = "SP";
}

public class ProductDto
{
    public string Product { get; set; } = string.Empty;
    public string ProductDescription { get; set; } = string.Empty;
    public string BaseUnit { get; set; } = "KG";
    public string ProductGroup { get; set; } = string.Empty;
    public decimal GrossWeight { get; set; }
    public decimal NetWeight { get; set; }
}

public class MaterialStockDto
{
    public string Material { get; set; } = string.Empty;
    public string Plant { get; set; } = "1000";
    public string StorageLocation { get; set; } = "0001";
    public string Batch { get; set; } = string.Empty;
    public decimal MatlWrhsStkQtyInMatlBaseUnit { get; set; }
    public string MaterialBaseUnit { get; set; } = "KG";
}

public class BatchDto
{
    public string Material { get; set; } = string.Empty;
    public string BatchIdentifyingPlant { get; set; } = "1000";
    public string Batch { get; set; } = string.Empty;
    public string ShelfLifeExpirationDate { get; set; } = string.Empty;
    public string ManufactureDate { get; set; } = string.Empty;
    public string BatchBySupplier { get; set; } = string.Empty;
}

public class SalesOrderItemInput
{
    public string? SalesOrderItem { get; set; }
    public string Material { get; set; } = string.Empty;
    public decimal RequestedQuantity { get; set; }
    public string? RequestedQuantityUnit { get; set; }
}

public class SalesOrderToItemWrapper
{
    [JsonPropertyName("results")]
    public List<SalesOrderItemInput>? Results { get; set; }
}

public class SalesOrderCreateRequest
{
    public string? SalesOrderType { get; set; }
    public string? SalesOrganization { get; set; }
    public string? DistributionChannel { get; set; }
    public string? OrganizationDivision { get; set; }
    public string SoldToParty { get; set; } = string.Empty;
    public string? PurchaseOrderByCustomer { get; set; }
    public string? RequestedDeliveryDate { get; set; }

    // Supports both OData V2 { "results": [...] } and direct array [...]
    [JsonPropertyName("to_Item")]
    public object? ToItemRaw { get; set; }
}

public class SalesOrderItemDto
{
    public string SalesOrder { get; set; } = string.Empty;
    public string SalesOrderItem { get; set; } = string.Empty;
    public string Material { get; set; } = string.Empty;
    public decimal RequestedQuantity { get; set; }
    public string RequestedQuantityUnit { get; set; } = "KG";
}

public class SalesOrderDto
{
    public string SalesOrder { get; set; } = string.Empty;
    public string SalesOrderType { get; set; } = "OR";
    public string SalesOrganization { get; set; } = "1000";
    public string DistributionChannel { get; set; } = "10";
    public string OrganizationDivision { get; set; } = "00";
    public string SoldToParty { get; set; } = string.Empty;
    public string PurchaseOrderByCustomer { get; set; } = string.Empty;
    public string CreationDate { get; set; } = string.Empty;
    public string RequestedDeliveryDate { get; set; } = string.Empty;
    public string OverallSDProcessStatus { get; set; } = "A";

    [JsonPropertyName("to_Item")]
    public SalesOrderItemsResult ToItem { get; set; } = new();
}

public class SalesOrderItemsResult
{
    [JsonPropertyName("results")]
    public List<SalesOrderItemDto> Results { get; set; } = [];
}

