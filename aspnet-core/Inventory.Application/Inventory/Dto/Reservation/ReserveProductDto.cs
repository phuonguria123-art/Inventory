using System.Text.Json.Serialization;

namespace Inventory.Application.Inventory.Dto.Reservation;

public sealed class ReserveProductDto
{
    [JsonIgnore]
    public Guid? SalesOrderDetailId { get; set; }
    public Guid ProductId { get; set; }
    public int Quantity { get; set; }
}
