using Inventory.Domain.Enums;
using Inventory.Domain.Exceptions;

namespace Inventory.Domain.Entities;

public sealed class InventoryReservation
{
    public Guid Id { get; set; }
    public Guid InventoryId { get; set; }
    public string Reference { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public InventoryReservationStatus Status { get; set; } = InventoryReservationStatus.Active;
    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ExpiresAt { get; set; }
    public Guid? SalesOrderDetailId { get; set; }
    public InventoryBalance Inventory { get; set; } = null!;
    public SalesOrderDetail? SalesOrderDetail { get; set; }
    public User CreatedByUser { get; set; } = null!;

    public void Release(DateTime releasedAt)
    {
        if (Status != InventoryReservationStatus.Active)
            throw new ConflictException("Lượt giữ hàng không còn ở trạng thái hoạt động.");
        if (Inventory.ReservedQuantity < Quantity)
            throw new ConflictException("Dữ liệu số lượng giữ hàng không nhất quán.");

        Inventory.ReservedQuantity -= Quantity;
        Inventory.LastUpdatedAt = releasedAt;
        Status = InventoryReservationStatus.Released;
    }
}
