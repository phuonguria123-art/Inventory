using Inventory.Application.Inventory.Dto.Reservation;

namespace Inventory.Application.Inventory.Dto;

public sealed class ReserveInventoryRequestDto
{
    public Guid WarehouseId { get; set; }
    public DateTime? ExpiresAt { get; set; }
    public string Reference { get; set; } = string.Empty;
    public List<ReserveProductDto> Products { get; set; } = [];
}
