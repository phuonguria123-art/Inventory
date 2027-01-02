using Inventory.Application.Inventory.Dto.Issue;

namespace Inventory.Application.SalesOrders.Dto;

public class CompleteSalesOrderRequest
{
    public string? Notes { get; set; }
    public List<CompleteSalesOrderLineRequest> Lines { get; set; } = [];
}

public class CompleteSalesOrderLineRequest
{
    public Guid SalesOrderDetailId { get; set; }
    public List<IssueLotDto> Lots { get; set; } = [];
}
