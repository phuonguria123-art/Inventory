using Inventory.Application.Inventory;
using Inventory.Application.Inventory.Dto;
using Inventory.Application.Inventory.Dto.Adjust;
using Inventory.Application.Inventory.Dto.Issue;
using Inventory.Application.Users.DTOs;
using Inventory.Domain.Entities;
using Inventory.Infrastructure.Context;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Threading.Tasks;
using Xunit;
using static System.Runtime.InteropServices.JavaScript.JSType;

namespace Inventory.Api.Tests
{
    [Trait("Category", "Relational")]
    [Collection(RelationalDatabaseCollection.Name)]
    public class InventoryRelationTests : IClassFixture<SqlServerInventoryApiFactory>, IAsyncLifetime
    {
        private readonly SqlServerInventoryApiFactory _factory;
        private readonly HttpClient _client;

        public InventoryRelationTests(
            SqlServerInventoryApiFactory factory)
        {
            _factory = factory;
            _client = factory.CreateClient();
        }

        public Task InitializeAsync()
        {
            return _factory.ResetDatabaseAsync();
        }

        public Task DisposeAsync()
        {
            return Task.CompletedTask;
        }
        //optimistic concerentcy => gửi 2 request đồng thời chỉnh sửa 1 bản ghi, cùng đọc nhưng rquest xong trước thì ghi thành công còn tới sau thì lỗi => tránh lỗi ghi đè dữ liệu
        [Fact]
        public async Task Two_Contexts_Update_Same_InventoryBalance_Second_Update_Should_Throw_Concurrency_Exception()
        {
            // Arrange
            var suffix = Guid.NewGuid().ToString("N");
            var productId = Guid.NewGuid();
            var warehouseId = Guid.NewGuid();
            await SeedProductAndWarehouseAsync(productId, warehouseId, suffix);
            var inventoryId = Guid.NewGuid();

            await using (var arrangeScope = _factory.Services.CreateAsyncScope())
            {
                var context = arrangeScope.ServiceProvider
                    .GetRequiredService<ApplicationDbContext>();

                context.InventoryBalances.Add(new InventoryBalance
                {
                    Id = inventoryId,
                    WarehouseId = warehouseId,
                    ProductId = productId,
                    QuantityOnHand = 10,
                    ReservedQuantity = 0,
                    LastUpdatedAt = DateTime.UtcNow
                });

                context.InventoryItems.Add(new InventoryItem
                {
                    Id = Guid.NewGuid(),
                    InventoryId = inventoryId,
                    BatchNumber = $"CONCURRENCY-{suffix}",
                    Quantity = 10,
                    UnitCost = 10m,
                    Location = "A-01",
                    DateReceived = DateTime.UtcNow
                });

                await context.SaveChangesAsync();
            }

            // Hai scope tạo ra hai DbContext độc lập
            await using var firstScope =
                _factory.Services.CreateAsyncScope();

            await using var secondScope =
                _factory.Services.CreateAsyncScope();

            var firstContext = firstScope.ServiceProvider
                .GetRequiredService<ApplicationDbContext>();

            var secondContext = secondScope.ServiceProvider
                .GetRequiredService<ApplicationDbContext>();

            // Cả hai cùng đọc một phiên bản
            var firstInventory = await firstContext.InventoryBalances
                .SingleAsync(inventory =>
                    inventory.Id == inventoryId);

            var secondInventory = await secondContext.InventoryBalances
                .SingleAsync(inventory =>
                    inventory.Id == inventoryId);

            Assert.True(
                firstInventory.RowVersion.SequenceEqual(
                    secondInventory.RowVersion));

            var originalRowVersion =
                firstInventory.RowVersion.ToArray();

            // Act 1: request/context đầu tiên cập nhật thành công
            firstInventory.ReservedQuantity = 3;
            firstInventory.LastUpdatedAt = DateTime.UtcNow;

            await firstContext.SaveChangesAsync();

            Assert.False(
                originalRowVersion.SequenceEqual(
                    firstInventory.RowVersion));

            // Act 2: context thứ hai vẫn giữ RowVersion cũ
            secondInventory.ReservedQuantity = 4;
            secondInventory.LastUpdatedAt = DateTime.UtcNow;
            // kiểm tra xem một phương thức bất đồng bộ (async) có ném ra một ngoại lệ (exception) cụ thể hay không
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(
                () => secondContext.SaveChangesAsync());

            // Assert bằng DbContext mới
            await using var assertionScope =
                _factory.Services.CreateAsyncScope();

            var assertionContext = assertionScope.ServiceProvider
                .GetRequiredService<ApplicationDbContext>();

            var storedInventory = await assertionContext.InventoryBalances
                .AsNoTracking()
                .SingleAsync(inventory =>
                    inventory.Id == inventoryId);

            // Giá trị của context đầu tiên được giữ nguyên,
            // context thứ hai không ghi đè được
            Assert.Equal(3, storedInventory.ReservedQuantity);
            Assert.Equal(10, storedInventory.QuantityOnHand);
        }
        [Fact]
        public async Task Issue_Should_Keep_InventoryBalance_Equal_To_Sum_Of_Lots()
        {
            var suffix = Guid.NewGuid().ToString("N");
            var productId = Guid.NewGuid();
            var warehouseId = Guid.NewGuid();
            var userId = Guid.NewGuid();

            await SeedProductAndWarehouseAsync(productId, warehouseId, suffix);
            var inventoryId = Guid.NewGuid();

            await using (var arrangeScope = _factory.Services.CreateAsyncScope())
            {
                var context = arrangeScope.ServiceProvider
                    .GetRequiredService<ApplicationDbContext>();
                await SeedUserAsync(userId, suffix);
                context.InventoryBalances.Add(new InventoryBalance
                {
                    Id = inventoryId,
                    WarehouseId = warehouseId,
                    ProductId = productId,
                    QuantityOnHand = 10,
                    ReservedQuantity = 0,
                    LastUpdatedAt = DateTime.UtcNow
                });

                context.InventoryItems.AddRange(new InventoryItem
                {
                    Id = Guid.NewGuid(),
                    InventoryId = inventoryId,
                    BatchNumber = $"INVARIANT-A-{suffix}",
                    Quantity = 6,
                    UnitCost = 10m,
                    Location = "A-01",
                    DateReceived = DateTime.UtcNow
                },
                new InventoryItem
                {
                    Id = Guid.NewGuid(),
                    InventoryId = inventoryId,
                    BatchNumber = $"INVARIANT-B-{suffix}",
                    Quantity = 4,
                    UnitCost = 10m,
                    Location = "A-01",
                    DateReceived = DateTime.UtcNow
                }

                );

                await context.SaveChangesAsync();

                using var scope = _factory.Services.CreateScope();

                var service = scope.ServiceProvider.GetRequiredService<IInventoryService>();
                var result = await service.IssueAsync(new IssueInventoryRequestDto
                {
                    WarehouseId = warehouseId,
                    Notes = "test xuất kho",
                    Products =
                    [
                        new IssueProductDto
                {
                    ProductId = productId,
                    Lots =
                    [
                        new IssueLotDto
                        {
                            BatchNumber = $"INVARIANT-A-{suffix}",
                             Quantity = 4
                        },
                        new IssueLotDto
                        {
                            BatchNumber = $"INVARIANT-B-{suffix}",
                             Quantity = 3
                        }
                    ]
                }
                    ]
                }, userId);


            }
            await AssertInventoryInvariantAsync(warehouseId, productId, suffix);
        }

        private async Task SeedProductAndWarehouseAsync(Guid productId, Guid warehouseId, string suffiz)
        {
            using var scope = _factory.Services.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            context.Products.Add(new Product
            {
                Id = productId,
                Name = $"Product {suffiz}",
                Code = $"p-{suffiz}",
                UnitPrice = 1200
            });
            context.Warehouses.Add(new Warehouse
            {
                Id = warehouseId,
                Name = $"Warehouse {suffiz}",
                Code = $"w-{suffiz}",
                Phone = "0911222222",
                Address = "Test Address",
                Capacity = 500
            });
            await context.SaveChangesAsync();
        }

        private async Task SeedUserAsync(Guid userId, string suffix)
        {
            await using var scope = _factory.Services.CreateAsyncScope();

            var context = scope.ServiceProvider
                .GetRequiredService<ApplicationDbContext>();

            context.Users.Add(new User
            {
                Id = userId,
                Username = $"test-user-{suffix}",
                Email = $"test-user-{suffix}@example.com",
                PasswordHash = "not-used-in-test"
            });

            await context.SaveChangesAsync();
        }
        private async Task AssertInventoryInvariantAsync(Guid warehouseId, Guid productId, string suffix)
        {
            await using var assertionScope =
    _factory.Services.CreateAsyncScope();

            var assertionContext = assertionScope.ServiceProvider
                .GetRequiredService<ApplicationDbContext>();

            var storedBalance = await assertionContext.InventoryBalances
                .AsNoTracking()
                .Include(balance => balance.Items)
                .SingleAsync(balance =>
                    balance.WarehouseId == warehouseId &&
                    balance.ProductId == productId);

            Assert.Equal(3, storedBalance.QuantityOnHand);
            Assert.Equal(3, storedBalance.Items.Sum(item => item.Quantity));

            Assert.Equal(2, storedBalance.Items.Single(item =>
                item.BatchNumber == $"INVARIANT-A-{suffix}").Quantity);

            Assert.Equal(1, storedBalance.Items.Single(item =>
                item.BatchNumber == $"INVARIANT-B-{suffix}").Quantity);
        }
    }
}
