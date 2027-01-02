using Inventory.Application.Common.Models;
using Inventory.Application.Inventory.Dto;
using Inventory.Application.Inventory.Dto.Issue;
using Inventory.Application.Inventory.Dto.Receive;
using Inventory.Application.Inventory.Dto.Reservation;
using Inventory.Application.Inventory.Dto.Transfer;
using Inventory.Domain.Entities;
using Inventory.Domain.Enums;
using Inventory.Domain.Models;

namespace Inventory.Application.Inventory;

public interface IInventoryService
{
    Task<InventoryDto> GetByWarehouseAndProductAsync(Guid warehouseId, Guid productId);
    Task<PagedResult<InventoryDto>> GetPagedAsync(
        int pageSize,
        int pageNumber,
        Guid? warehouseId,
        Guid? productId,
        string? warehouseSearch,
        string? productSearch,
        string? sortBy,
        bool sortDescending);
    Task<List<InventoryItemDto>> GetLotsById(Guid warehouseId, Guid productId);
    Task<IssueLotSuggestionDto> SuggestIssueLotsAsync(Guid warehouseId, Guid productId, int requestedQuantity);
    Task<PagedResult<InventoryTransactionDto>> GetTransactionsAsync(int pageSize, int pageNumber, Guid? warehouseId, Guid? productId, InventoryTransactionType? transactionType, Guid? createdByUserId, string? reference);
    Task<InventoryMovementSummaryDto> GetMovementByMonthById(Guid productId, DateTime startDate, DateTime endDate, CancellationToken cancellationToken = default);
    Task<List<InventoryDto>> GetLowStockAsync(CancellationToken cancellationToken = default);
    Task<List<InventoryDto>> GetExcessStockAsync(CancellationToken cancellationToken = default);
    Task UpdateStockLevelsAsync(Guid inventoryId, UpdateStockLevelsRequest request);
    Task<List<InventoryDto>> ReceiveAsync(ReceiveInventoryRequestDto request, Guid userId);
    Task<List<InventoryDto>> IssueAsync(IssueInventoryRequestDto request, Guid userId);
    Task IssueSalesOrderAsync(IssueInventoryRequestDto request, IReadOnlyDictionary<Guid, Guid> detailIdsByProduct, Guid userId);
    Task<List<InventoryDto>> AdjustAsync(AdjustInventoryRequestDto request, Guid userId);
    Task TransferAsync(TransferInventoryRequestDto request, Guid userId);
    Task<CreateReservationResultDto> CreateReservationAsync(ReserveInventoryRequestDto request, Guid userId);
    Task<InventoryDto> ReleaseReservationAsync(Guid reservationId, Guid userId);
    Task InvalidateInventoryAlertCacheAsync(CancellationToken cancellationToken = default);
}
