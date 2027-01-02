using Inventory.Domain.Enums;

namespace Inventory.Application.SalesOrders.Dto;

public class SaveSalesOrderRequest
{
    public string? CustomerName { get; set; }
    public Guid WarehouseId { get; set; }
    public decimal ShippingFee { get; set; }
    public List<SaveSalesOrderLineRequest>? Lines { get; set; }
}

public class SaveSalesOrderLineRequest
{
    public Guid ProductId { get; set; }
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public string? Note { get; set; }
}

public class SalesOrderSummaryDto
{
    public Guid Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string CustomerName { get; set; } = string.Empty;
    public Guid WarehouseId { get; set; }
    public string WarehouseName { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public decimal ShippingFee { get; set; }
    public decimal TotalPrice { get; set; }
    public SalesOrderStatus Status { get; set; }
}

public class SalesOrderDto
{
    public Guid Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string CustomerName { get; set; } = string.Empty;
    public Guid WarehouseId { get; set; }
    public string WarehouseName { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public Guid CreatedByUserId { get; set; }
    public decimal ShippingFee { get; set; }
    public decimal TotalPrice { get; set; }
    public SalesOrderStatus Status { get; set; }
    public IReadOnlyList<SalesOrderLineDto> Lines { get; set; } = [];
}

public class SalesOrderLineDto
{
    public Guid Id { get; set; }
    public Guid ProductId { get; set; }
    public string ProductName { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public string? Note { get; set; }
}
