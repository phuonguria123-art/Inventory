using Inventory.Domain.Entities;
using Inventory.Domain.Enums;
using Inventory.Domain.Interfaces;
using Inventory.Infrastructure.Context;
using Microsoft.EntityFrameworkCore;

namespace Inventory.Infrastructure.Repositories;

public sealed class SalesOrderRepository(ApplicationDbContext context) : ISalesOrderRepository
{
    public async Task<(List<SalesOrder> Items, int TotalCount)> GetPageAsync(
        int pageNumber, int pageSize, SalesOrderStatus? status, Guid? warehouseId)
    {
        var query = context.SalesOrders.AsNoTracking();
        if (status.HasValue)
            query = query.Where(order => order.Status == status.Value);
        if (warehouseId.HasValue)
            query = query.Where(order => order.WarehouseId == warehouseId.Value);

        var totalCount = await query.CountAsync();
        var offset = (long)(pageNumber - 1) * pageSize;
        if (offset >= totalCount)
            return ([], totalCount);

        var items = await query.Include(order => order.Warehouse)
            .OrderByDescending(order => order.CreatedAt)
            .ThenByDescending(order => order.Id)
            .Skip((int)offset)
            .Take(pageSize)
            .ToListAsync();

        return (items, totalCount);
    }

    public Task<SalesOrder?> GetAsync(Guid id, bool trackChanges = false)
    {
        var query = trackChanges
            ? context.SalesOrders.AsTracking()
            : context.SalesOrders.AsNoTracking();

        return query
            .Include(order => order.Warehouse)
            .Include(order => order.SalesOrdersDetails)
                .ThenInclude(detail => detail.Product)
            .SingleOrDefaultAsync(order => order.Id == id);
    }

    public Task<bool> ExistsByCodeAsync(string code) =>
        context.SalesOrders.AnyAsync(order => order.Code == code);

    public async Task AddAsync(SalesOrder order)
    {
        context.SalesOrders.Add(order);
        await context.SaveChangesAsync();
    }
    public async Task ExecuteInTransactionAsync(Func<Task> operation)
    {
        if (!context.Database.IsRelational() ||
            context.Database.CurrentTransaction != null)
        {
            await operation();
            await context.SaveChangesAsync();
            return;
        }

        await using var transaction = await context.Database.BeginTransactionAsync();
        try
        {
            await operation();
            await context.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        catch
        {
            await transaction.RollbackAsync();
            context.ChangeTracker.Clear();
            throw;
        }
    }
    public async Task SaveChangesAsync() => await context.SaveChangesAsync();
}
