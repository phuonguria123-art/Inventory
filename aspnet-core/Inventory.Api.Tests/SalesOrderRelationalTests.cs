using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Inventory.Application.Authorization;
using Inventory.Application.Interfaces;
using Inventory.Application.Inventory.Dto.Issue;
using Inventory.Application.SalesOrders.Dto;
using Inventory.Application.Users.DTOs;
using Inventory.Domain.Entities;
using Inventory.Domain.Enums;
using Inventory.Infrastructure.Context;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Inventory.Api.Tests;

[Trait("Category", "Relational")]
[Collection(RelationalDatabaseCollection.Name)]
public sealed class SalesOrderRelationalTests : IClassFixture<SqlServerInventoryApiFactory>, IAsyncLifetime
{
    private readonly SqlServerInventoryApiFactory _factory;
    private readonly HttpClient _client;

    public SalesOrderRelationalTests(SqlServerInventoryApiFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    public async Task InitializeAsync()
    {
        await _factory.ResetDatabaseAsync();
        await LoginAsStaffAsync();
    }

    public Task DisposeAsync()
    {
        _client.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Staff_WithReadPermission_CannotMutateOrdersOrShipWithOnlyOneOfTheRequiredPermissions()
    {
        var stock = await SeedStockAsync();
        var order = await CreateOrderAsync(stock, secondQuantity: 3);
        var url = $"/api/sales-orders/{order.Id}";
        using var client = _factory.CreateClient();
        await using var scope = _factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var staff = await context.Users.AsNoTracking().SingleAsync(user => user.Username.StartsWith("staff-"));
        var tokenGenerator = scope.ServiceProvider.GetRequiredService<IJwtTokenGenerator>();
        var role = new Role { Name = nameof(RoleName.Staff) };
        staff.UserRoles = [new UserRole { Role = role }];

        foreach (var permission in new[] { PermissionCodes.InventoryIssue, PermissionCodes.SalesOrderComplete })
        {
            var codes = new[] { PermissionCodes.SalesOrderRead, permission };
            role.RolePermissions = await context.Permissions.AsNoTracking()
                .Where(item => codes.Contains(item.Code))
                .Select(item => new RolePermission { Permission = item })
                .ToListAsync();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokenGenerator.CreateToken(staff));

            using var detail = await client.GetAsync(url);
            Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
            using var create = await client.PostAsJsonAsync("/api/sales-orders", new SaveSalesOrderRequest());
            using var edit = await client.PutAsJsonAsync(url, new SaveSalesOrderRequest());
            using var confirm = await client.PutAsync($"{url}/confirm", null);
            using var cancel = await client.PutAsync($"{url}/cancel", null);
            using var suggestion = await client.GetAsync($"{url}/lines/{order.Lines[0].Id}/issue-suggestion");
            using var complete = await client.PostAsJsonAsync($"{url}/complete", new CompleteSalesOrderRequest());
            Assert.All(new[] { create, edit, confirm, cancel, suggestion, complete },
                response => Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode));
        }
    }

    [Fact]
    public async Task Confirm_WhenOneLineLacksStock_KeepsDraftWithoutReservations()
    {
        var stock = await SeedStockAsync();
        var order = await CreateOrderAsync(stock, secondQuantity: 9);

        using var response = await _client.PutAsync($"/api/sales-orders/{order.Id}/confirm", null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var state = await ReadStateAsync(order);
        Assert.Equal(SalesOrderStatus.Draft, state.Status);
        Assert.Empty(state.Reservations);
        Assert.Empty(state.Transactions);
        AssertStockUnchanged(stock, state, firstReserved: 0, secondReserved: 0);
    }

    [Fact]
    public async Task Confirm_ConcurrentRequests_ConflictOnRowVersionAndReserveOnlyOnce()
    {
        var stock = await SeedStockAsync();
        var order = await CreateOrderAsync(stock, secondQuantity: 3);
        var gate = new ConfirmSaveGate(order.Code, stock);

        using var concurrentFactory = await CreateConcurrentFactoryAsync(gate);
        using var client = concurrentFactory.CreateClient();
        client.DefaultRequestHeaders.Authorization = _client.DefaultRequestHeaders.Authorization;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var url = $"/api/sales-orders/{order.Id}/confirm";

        try
        {
            // Dừng cả hai request trước SaveChanges để chúng đều giữ cùng phiên bản tồn gốc.
            var firstRequest = client.PutAsync(url, null, timeout.Token);
            var firstVersion = await gate.FirstReady.Task.WaitAsync(timeout.Token);
            var secondRequest = client.PutAsync(url, null, timeout.Token);
            var secondVersion = await gate.SecondReady.Task.WaitAsync(timeout.Token);
            Assert.NotEmpty(firstVersion);
            Assert.Equal(firstVersion, secondVersion);

            // Cho request đầu commit, rồi cho request còn lại thử lưu với RowVersion cũ.
            gate.AllowFirstSave.SetResult(true);
            using var firstResponse = await firstRequest;
            Assert.Equal(HttpStatusCode.NoContent, firstResponse.StatusCode);

            gate.AllowSecondSave.SetResult(true);
            using var secondResponse = await secondRequest;
            Assert.Equal(HttpStatusCode.Conflict, secondResponse.StatusCode);
            Assert.True(gate.StockRowVersionConflict.Task.IsCompletedSuccessfully,
                "Phải có DbUpdateConcurrencyException trên RowVersion của tồn kho, không chỉ HTTP 409.");

            var state = await ReadStateAsync(order);
            Assert.Equal(SalesOrderStatus.Confirmed, state.Status);
            AssertOrderReservations(order, stock, state, InventoryReservationStatus.Active);
            AssertStockUnchanged(stock, state, firstReserved: 12, secondReserved: 3);
            Assert.Empty(state.Transactions);
        }
        finally
        {
            timeout.Cancel();
        }
    }

    [Fact]
    public async Task Confirm_AndCancelDraftConcurrently_ConflictOnOrderRowVersionAndRollbackHold()
    {
        var stock = await SeedStockAsync();
        var order = await CreateOrderAsync(stock, secondQuantity: 3);
        var gate = new ConfirmCancelOrderSaveGate(order.Id, order.Code);
        using var concurrentFactory = await CreateConcurrentFactoryAsync(gate);
        using var client = concurrentFactory.CreateClient();
        client.DefaultRequestHeaders.Authorization = _client.DefaultRequestHeaders.Authorization;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        try
        {
            var cancelRequest = client.PutAsync($"/api/sales-orders/{order.Id}/cancel", null, timeout.Token);
            var cancelVersion = await gate.CancelReady.Task.WaitAsync(timeout.Token);
            var confirmRequest = client.PutAsync($"/api/sales-orders/{order.Id}/confirm", null, timeout.Token);
            var confirmVersion = await gate.ConfirmReady.Task.WaitAsync(timeout.Token);
            Assert.NotEmpty(cancelVersion);
            Assert.Equal(cancelVersion, confirmVersion);
            Assert.True(gate.HoldSaved.Task.IsCompletedSuccessfully,
                "Request xác nhận phải ghi phần giữ hàng vào transaction trước khi thử lưu trạng thái đơn.");

            // Hủy chỉ cập nhật đơn nháp. Sau khi hủy commit, xác nhận vẫn giữ RowVersion cũ.
            gate.AllowCancelSave.SetResult(true);
            using var cancelled = await cancelRequest;
            Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);

            gate.AllowConfirmSave.SetResult(true);
            using var confirmed = await confirmRequest;
            Assert.Equal(HttpStatusCode.Conflict, confirmed.StatusCode);
            Assert.True(gate.OrderRowVersionConflict.Task.IsCompletedSuccessfully,
                "Phải có DbUpdateConcurrencyException trên SalesOrder.RowVersion, không chỉ HTTP 409.");

            var state = await ReadStateAsync(order);
            Assert.Equal(SalesOrderStatus.Cancelled, state.Status);
            Assert.Empty(state.Reservations);
            Assert.Empty(state.Transactions);
            AssertStockUnchanged(stock, state, firstReserved: 0, secondReserved: 0);
        }
        finally
        {
            timeout.Cancel();
        }
    }

    [Fact]
    public async Task Cancel_ConfirmedOrder_ReleasesOnlyItsReservationsAndRejectsRetry()
    {
        var stock = await SeedStockAsync();
        using var manualHold = await _client.PostAsJsonAsync("/api/inventory/reservations", new
        {
            warehouseId = stock.WarehouseId,
            products = new[] { new { productId = stock.FirstProductId, quantity = 2 } }
        });
        Assert.Equal(HttpStatusCode.Created, manualHold.StatusCode);

        var order = await CreateOrderAsync(stock, secondQuantity: 3);
        await ConfirmAsync(order.Id);
        var confirmed = await ReadStateAsync(order);
        Assert.Equal(SalesOrderStatus.Confirmed, confirmed.Status);
        AssertOrderReservations(order, stock, confirmed, InventoryReservationStatus.Active);
        AssertStockUnchanged(stock, confirmed, firstReserved: 14, secondReserved: 3);

        using var cancelled = await _client.PutAsync($"/api/sales-orders/{order.Id}/cancel", null);
        Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);

        var state = await ReadStateAsync(order);
        Assert.Equal(SalesOrderStatus.Cancelled, state.Status);
        AssertOrderReservations(order, stock, state, InventoryReservationStatus.Released);
        AssertStockUnchanged(stock, state, firstReserved: 2, secondReserved: 0);
        Assert.Empty(state.Transactions);

        using var repeat = await _client.PutAsync($"/api/sales-orders/{order.Id}/cancel", null);
        Assert.Equal(HttpStatusCode.Conflict, repeat.StatusCode);

        var afterRepeat = await ReadStateAsync(order);
        Assert.Equal(SalesOrderStatus.Cancelled, afterRepeat.Status);
        AssertOrderReservations(order, stock, afterRepeat, InventoryReservationStatus.Released);
        AssertStockUnchanged(stock, afterRepeat, firstReserved: 2, secondReserved: 0);
        Assert.Empty(afterRepeat.Transactions);

        await using var scope = _factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var manualReservation = await context.InventoryReservations.AsNoTracking()
            .SingleAsync(item => item.InventoryId == stock.FirstInventoryId && item.SalesOrderDetailId == null);
        Assert.Equal(InventoryReservationStatus.Active, manualReservation.Status);
        Assert.Equal(2, manualReservation.Quantity);
    }

    [Fact]
    public async Task Complete_InvalidLotRollsBack_AndEditedAllocationCompletesOrder()
    {
        var stock = await SeedStockAsync();
        var order = await CreateOrderAsync(stock, secondQuantity: 3);
        await ConfirmAsync(order.Id);

        var firstLine = order.Lines.Single(line => line.ProductId == stock.FirstProductId);
        var suggestion = await _client.GetFromJsonAsync<IssueLotSuggestionDto>(
            $"/api/sales-orders/{order.Id}/lines/{firstLine.Id}/issue-suggestion");
        Assert.NotNull(suggestion);
        Assert.Equal(0, suggestion.ShortageQuantity);
        Assert.Collection(suggestion.Allocations,
            lot => Assert.Equal((stock.EarlyBatch, 5), (lot.BatchNumber, lot.Quantity)),
            lot => Assert.Equal((stock.LateBatch, 7), (lot.BatchNumber, lot.Quantity)));

        var url = $"/api/sales-orders/{order.Id}/complete";
        // Tổng vẫn là 12. Lô sau lấy 4 được, nhưng lô sớm chỉ có 5 nên không thể lấy 8.
        var invalid = IssueRequest(order, stock, Lot(stock.LateBatch, 4), Lot(stock.EarlyBatch, 8));
        using var failed = await _client.PostAsJsonAsync(url, invalid);
        Assert.Equal(HttpStatusCode.Conflict, failed.StatusCode);

        var rolledBack = await ReadStateAsync(order);
        Assert.Equal(SalesOrderStatus.Confirmed, rolledBack.Status);
        AssertOrderReservations(order, stock, rolledBack, InventoryReservationStatus.Active);
        AssertStockUnchanged(stock, rolledBack, firstReserved: 12, secondReserved: 3);
        Assert.Empty(rolledBack.Transactions);

        var edited = IssueRequest(order, stock, Lot(stock.EarlyBatch, 4), Lot(stock.LateBatch, 8));
        using var completed = await _client.PostAsJsonAsync(url, edited);
        Assert.Equal(HttpStatusCode.NoContent, completed.StatusCode);

        var state = await ReadStateAsync(order);
        Assert.Equal(SalesOrderStatus.Completed, state.Status);
        AssertOrderReservations(order, stock, state, InventoryReservationStatus.Fulfilled);
        Assert.Equal((3, 0), state.Balances[stock.FirstProductId]);
        Assert.Equal((5, 0), state.Balances[stock.SecondProductId]);
        Assert.Equal(1, state.Lots[stock.EarlyBatch].Quantity);
        Assert.Equal(2, state.Lots[stock.LateBatch].Quantity);
        Assert.Equal(5, state.Lots[stock.SecondBatch].Quantity);

        Assert.Equal(3, state.Transactions.Count);
        var byLot = state.Transactions.ToDictionary(item => item.InventoryItemId!.Value);
        AssertIssue(byLot[state.Lots[stock.EarlyBatch].Id], stock, stock.FirstProductId, order.Code, 4);
        AssertIssue(byLot[state.Lots[stock.LateBatch].Id], stock, stock.FirstProductId, order.Code, 8);
        AssertIssue(byLot[state.Lots[stock.SecondBatch].Id], stock, stock.SecondProductId, order.Code, 3);
    }

    private async Task LoginAsStaffAsync()
    {
        var username = $"staff-{Guid.NewGuid():N}";
        const string password = "StrongPassword!123";
        using var register = await _client.PostAsJsonAsync("/api/auth/register", new
        {
            username,
            email = $"{username}@example.com",
            password
        });
        Assert.Equal(HttpStatusCode.Created, register.StatusCode);

        using var login = await _client.PostAsJsonAsync("/api/auth/login", new { username, password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var token = await login.Content.ReadFromJsonAsync<TokenResponseDto>();
        Assert.NotNull(token);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
    }

    private async Task<TestStock> SeedStockAsync()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var stock = new TestStock
        {
            EarlyBatch = $"EARLY-{suffix}",
            LateBatch = $"LATE-{suffix}",
            SecondBatch = $"SECOND-{suffix}"
        };

        await using var scope = _factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        context.Warehouses.Add(new Warehouse
        {
            Id = stock.WarehouseId, Name = "Kho kiểm thử", Code = $"WH-{suffix}",
            Address = "Test address", Phone = "0900000000", Capacity = 100
        });
        context.Products.AddRange(
            new Product { Id = stock.FirstProductId, Name = "Sản phẩm A", Code = $"A-{suffix}", UnitPrice = 10m },
            new Product { Id = stock.SecondProductId, Name = "Sản phẩm B", Code = $"B-{suffix}", UnitPrice = 10m });
        context.InventoryBalances.AddRange(
            new InventoryBalance { Id = stock.FirstInventoryId, WarehouseId = stock.WarehouseId, ProductId = stock.FirstProductId, QuantityOnHand = 15 },
            new InventoryBalance { Id = stock.SecondInventoryId, WarehouseId = stock.WarehouseId, ProductId = stock.SecondProductId, QuantityOnHand = 8 });

        var now = DateTime.UtcNow;
        context.InventoryItems.AddRange(
            CreateLot(stock.FirstInventoryId, stock.EarlyBatch, 5, now, now.AddDays(10)),
            CreateLot(stock.FirstInventoryId, stock.LateBatch, 10, now, now.AddDays(20)),
            CreateLot(stock.SecondInventoryId, stock.SecondBatch, 8, now, now.AddDays(10)));
        await context.SaveChangesAsync();
        return stock;
    }

    private async Task<SalesOrderDto> CreateOrderAsync(TestStock stock, int secondQuantity)
    {
        using var response = await _client.PostAsJsonAsync("/api/sales-orders", new SaveSalesOrderRequest
        {
            CustomerName = "Khách kiểm thử",
            WarehouseId = stock.WarehouseId,
            Lines =
            [
                new SaveSalesOrderLineRequest { ProductId = stock.FirstProductId, Quantity = 12, UnitPrice = 10m },
                new SaveSalesOrderLineRequest { ProductId = stock.SecondProductId, Quantity = secondQuantity, UnitPrice = 10m }
            ]
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var order = await response.Content.ReadFromJsonAsync<SalesOrderDto>();
        Assert.NotNull(order);
        Assert.Equal(SalesOrderStatus.Draft, order.Status);
        Assert.Equal(2, order.Lines.Count);
        return order;
    }

    private async Task ConfirmAsync(Guid orderId)
    {
        using var response = await _client.PutAsync($"/api/sales-orders/{orderId}/confirm", null);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private async Task<OrderState> ReadStateAsync(SalesOrderDto order)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var savedOrder = await context.SalesOrders.AsNoTracking().SingleAsync(item => item.Id == order.Id);
        var detailIds = order.Lines.Select(line => line.Id).ToList();
        return new OrderState
        {
            Status = savedOrder.Status,
            Reservations = await context.InventoryReservations.AsNoTracking().Where(item =>
                item.Reference == order.Code ||
                (item.SalesOrderDetailId.HasValue && detailIds.Contains(item.SalesOrderDetailId.Value))).ToListAsync(),
            Balances = await context.InventoryBalances.AsNoTracking().Where(item => item.WarehouseId == order.WarehouseId)
                .ToDictionaryAsync(item => item.ProductId, item => (item.QuantityOnHand, item.ReservedQuantity)),
            Lots = await context.InventoryItems.AsNoTracking().Where(item => item.Inventory.WarehouseId == order.WarehouseId)
                .ToDictionaryAsync(item => item.BatchNumber),
            Transactions = await context.InventoryTransactions.AsNoTracking().Where(item => item.WarehouseId == order.WarehouseId)
                .ToListAsync()
        };
    }

    private static void AssertStockUnchanged(TestStock stock, OrderState state, int firstReserved, int secondReserved)
    {
        Assert.Equal((15, firstReserved), state.Balances[stock.FirstProductId]);
        Assert.Equal((8, secondReserved), state.Balances[stock.SecondProductId]);
        Assert.Equal(5, state.Lots[stock.EarlyBatch].Quantity);
        Assert.Equal(10, state.Lots[stock.LateBatch].Quantity);
        Assert.Equal(8, state.Lots[stock.SecondBatch].Quantity);
    }

    private static void AssertOrderReservations(SalesOrderDto order, TestStock stock, OrderState state, InventoryReservationStatus expected)
    {
        Assert.Equal(order.Lines.Count, state.Reservations.Count);
        foreach (var line in order.Lines)
        {
            var reservation = Assert.Single(state.Reservations, item => item.SalesOrderDetailId == line.Id);
            var inventoryId = line.ProductId == stock.FirstProductId ? stock.FirstInventoryId : stock.SecondInventoryId;
            Assert.Equal(inventoryId, reservation.InventoryId);
            Assert.Equal(order.Code, reservation.Reference);
            Assert.Equal(line.Quantity, reservation.Quantity);
            Assert.Equal(expected, reservation.Status);
        }
    }

    private static InventoryItem CreateLot(Guid inventoryId, string batch, int quantity, DateTime received, DateTime expiry) =>
        new() { Id = Guid.NewGuid(), InventoryId = inventoryId, BatchNumber = batch, Quantity = quantity,
            UnitCost = 5m, Location = "A-01", DateReceived = received, ExpiryDate = expiry };

    private static IssueLotDto Lot(string batch, int quantity) => new() { BatchNumber = batch, Quantity = quantity };

    private static CompleteSalesOrderRequest IssueRequest(SalesOrderDto order, TestStock stock, params IssueLotDto[] firstLots) =>
        new()
        {
            Lines = order.Lines.Select(line => new CompleteSalesOrderLineRequest
            {
                SalesOrderDetailId = line.Id,
                Lots = line.ProductId == stock.FirstProductId ? firstLots.ToList() : [Lot(stock.SecondBatch, line.Quantity)]
            }).ToList()
        };

    private static void AssertIssue(InventoryTransaction transaction, TestStock stock, Guid productId, string code, int quantity)
    {
        Assert.Equal(stock.WarehouseId, transaction.WarehouseId);
        Assert.Equal(productId, transaction.ProductId);
        Assert.Equal(InventoryTransactionType.Issue, transaction.TransactionType);
        Assert.Equal(code, transaction.Reference);
        Assert.Equal(quantity, transaction.Quantity);
    }

    private async Task<Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Inventory.Api.Program>>
        CreateConcurrentFactoryAsync(SaveChangesInterceptor gate)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var connectionString = context.Database.GetConnectionString()!;
        return _factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<DbContextOptions<ApplicationDbContext>>();
                services.AddScoped(_ => new DbContextOptionsBuilder<ApplicationDbContext>()
                    .UseSqlServer(connectionString)
                    .AddInterceptors(gate)
                    .Options);
            }));
    }

    private sealed class ConfirmCancelOrderSaveGate(Guid orderId, string orderCode) : SaveChangesInterceptor
    {
        public TaskCompletionSource<byte[]> CancelReady { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<byte[]> ConfirmReady { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> AllowCancelSave { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> AllowConfirmSave { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> HoldSaved { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> OrderRowVersionConflict { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var order = eventData.Context!.ChangeTracker.Entries<SalesOrder>()
                .SingleOrDefault(entry => entry.Entity.Id == orderId && entry.State == EntityState.Modified);
            if (order == null)
                return result;

            Assert.Equal(SalesOrderStatus.Draft, order.Property(item => item.Status).OriginalValue);
            var originalVersion = order.Property(item => item.RowVersion).OriginalValue.ToArray();
            if (order.Entity.Status == SalesOrderStatus.Cancelled)
            {
                CancelReady.SetResult(originalVersion);
                await AllowCancelSave.Task.WaitAsync(cancellationToken);
            }
            else if (order.Entity.Status == SalesOrderStatus.Confirmed)
            {
                ConfirmReady.SetResult(originalVersion);
                await AllowConfirmSave.Task.WaitAsync(cancellationToken);
            }

            return result;
        }

        public override ValueTask<int> SavedChangesAsync(
            SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            var context = eventData.Context!;
            if (result > 0 && context.Database.CurrentTransaction != null &&
                context.ChangeTracker.Entries<InventoryReservation>().Any(entry =>
                    entry.State == EntityState.Unchanged && entry.Entity.Reference == orderCode))
            {
                HoldSaved.TrySetResult(true);
            }

            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult> ThrowingConcurrencyExceptionAsync(
            ConcurrencyExceptionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (eventData.Entries.Any(entry => entry.Entity is SalesOrder order && order.Id == orderId &&
                    entry.Property(nameof(SalesOrder.RowVersion)).Metadata.IsConcurrencyToken))
            {
                OrderRowVersionConflict.TrySetResult(true);
            }

            return ValueTask.FromResult(result);
        }
    }

    private sealed class ConfirmSaveGate(string orderCode, TestStock stock) : SaveChangesInterceptor
    {
        private int _attempts;

        public TaskCompletionSource<byte[]> FirstReady { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<byte[]> SecondReady { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> AllowFirstSave { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> AllowSecondSave { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> StockRowVersionConflict { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var tracker = eventData.Context!.ChangeTracker;
            if (!tracker.Entries<InventoryReservation>().Any(entry => entry.State == EntityState.Added &&
                    entry.Entity.Reference == orderCode))
                return result;

            var balance = tracker.Entries<InventoryBalance>().Single(entry => entry.Entity.Id == stock.FirstInventoryId);
            var version = balance.Property(item => item.RowVersion).OriginalValue.ToArray();
            if (Interlocked.Increment(ref _attempts) == 1)
            {
                FirstReady.SetResult(version);
                await AllowFirstSave.Task.WaitAsync(cancellationToken);
            }
            else
            {
                SecondReady.SetResult(version);
                await AllowSecondSave.Task.WaitAsync(cancellationToken);
            }

            return result;
        }

        public override ValueTask<InterceptionResult> ThrowingConcurrencyExceptionAsync(
            ConcurrencyExceptionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            foreach (var entry in eventData.Entries)
            {
                var balance = entry.Entity as InventoryBalance;
                if (balance != null && (balance.Id == stock.FirstInventoryId || balance.Id == stock.SecondInventoryId) &&
                    entry.Property(nameof(InventoryBalance.RowVersion)).Metadata.IsConcurrencyToken)
                {
                    StockRowVersionConflict.TrySetResult(true);
                }
            }

            return ValueTask.FromResult(result);
        }
    }

    private sealed class TestStock
    {
        public Guid WarehouseId { get; } = Guid.NewGuid();
        public Guid FirstProductId { get; } = Guid.NewGuid();
        public Guid SecondProductId { get; } = Guid.NewGuid();
        public Guid FirstInventoryId { get; } = Guid.NewGuid();
        public Guid SecondInventoryId { get; } = Guid.NewGuid();
        public required string EarlyBatch { get; init; }
        public required string LateBatch { get; init; }
        public required string SecondBatch { get; init; }
    }

    private sealed class OrderState
    {
        public SalesOrderStatus Status { get; init; }
        public required List<InventoryReservation> Reservations { get; init; }
        public required Dictionary<Guid, (int OnHand, int Reserved)> Balances { get; init; }
        public required Dictionary<string, InventoryItem> Lots { get; init; }
        public required List<InventoryTransaction> Transactions { get; init; }
    }
}
