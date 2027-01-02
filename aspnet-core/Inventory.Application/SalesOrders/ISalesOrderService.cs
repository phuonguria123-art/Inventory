using Inventory.Application.Common.Models;
using Inventory.Application.Inventory.Dto.Issue;
using Inventory.Application.SalesOrders.Dto;
using Inventory.Domain.Enums;

namespace Inventory.Application.SalesOrders;

public interface ISalesOrderService
{
    Task<PagedResult<SalesOrderSummaryDto>> GetPageAsync(
        int pageNumber, int pageSize, SalesOrderStatus? status, Guid? warehouseId);
    Task<SalesOrderDto> GetAsync(Guid id);
    Task<SalesOrderDto> CreateAsync(SaveSalesOrderRequest request, Guid userId);
    Task UpdateAsync(Guid id, SaveSalesOrderRequest request);
    Task ConfirmAsync(Guid id, Guid userId);
    Task CancelAsync(Guid id, Guid userId);
    Task<IssueLotSuggestionDto> SuggestIssueLotsAsync(Guid id, Guid detailId);
    Task CompleteAsync(Guid id, CompleteSalesOrderRequest request, Guid userId);
}
