using Inventory.Domain.Enums;

namespace Inventory.Application.Inventory.Dto.Reservation;

public sealed class CreateReservationResultDto
{
    public string Code { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public DateTime? ExpiresAt { get; set; }
    public List<ReservationItemDto> Items { get; set; } = [];
}

public sealed class ReservationItemDto
{
    public Guid ReservationId { get; set; }
    public Guid WarehouseId { get; set; }
    public Guid ProductId { get; set; }
    public int Quantity { get; set; }
    public InventoryReservationStatus Status { get; set; }
}
