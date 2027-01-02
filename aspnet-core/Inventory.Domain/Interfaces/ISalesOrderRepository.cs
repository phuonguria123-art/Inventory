using Inventory.Domain.Entities;
using Inventory.Domain.Enums;

namespace Inventory.Domain.Interfaces;

public interface ISalesOrderRepository
{
    Task<(List<SalesOrder> Items, int TotalCount)> GetPageAsync(
        int pageNumber, int pageSize, SalesOrderStatus? status, Guid? warehouseId);
    Task<SalesOrder?> GetAsync(Guid id, bool trackChanges = false);
    Task<bool> ExistsByCodeAsync(string code);
    Task AddAsync(SalesOrder order);
    Task ExecuteInTransactionAsync(Func<Task> operation);
    Task SaveChangesAsync();
}
