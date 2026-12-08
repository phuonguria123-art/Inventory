using Inventory.Application.Inventory.Dto.Reservation;

namespace Inventory.Application.Inventory.Dto;

public sealed class ReserveInventoryRequestDto
{
    public Guid WarehouseId { get; set; }
    public DateTime? ExpiresAt { get; set; }
    public List<ReserveProductDto> Products { get; set; } = [];
}
