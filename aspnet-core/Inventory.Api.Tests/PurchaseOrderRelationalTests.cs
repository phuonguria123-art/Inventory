using Inventory.Application.PurchaseOrders;
using Inventory.Application.PurchaseOrders.Dto;
using Inventory.Application.PurchaseOrders.Dto.Receive;
using Inventory.Application.Users.DTOs;
using Inventory.Domain.Entities;
using Inventory.Domain.Enums;
using Inventory.Domain.Exceptions;
using Inventory.Domain.Interfaces;
using Inventory.Infrastructure.Context;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StackExchange.Redis;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Threading.Tasks;
using Xunit;
using static Inventory.Application.Abstraction.Caching.CacheKeys;
using static System.Runtime.InteropServices.JavaScript.JSType;

namespace Inventory.Api.Tests
{
    [Trait("Category", "Relational")]
    [Collection(RelationalDatabaseCollection.Name)]
    public sealed class PurchaseOrderRelationalTests :
        IClassFixture<SqlServerInventoryApiFactory>,
        IAsyncLifetime
    {
        private readonly SqlServerInventoryApiFactory _factory;
        private readonly HttpClient _client;

        public PurchaseOrderRelationalTests(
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

        [Fact]
        public async Task Database_Should_Connect_And_Apply_Migrations()
        {
            using var scope = _factory.Services.CreateScope();

            var dbContext = scope.ServiceProvider
                .GetRequiredService<ApplicationDbContext>();

            Assert.True(await dbContext.Database.CanConnectAsync());

            var appliedMigrations = await dbContext.Database
                .GetAppliedMigrationsAsync();

            Assert.NotEmpty(appliedMigrations);
        }

        [Fact]
        public async Task Receive_PO_Concurrently_With_Same_Key_Should_Update_Stock_Only_Once()
        {
            // Arrange: tạo User, Warehouse, Product, PO...
            var (request, dataTest) = await CreateReceivePurchaseOrderRequest();
            var idempotencyKey = Guid.NewGuid().ToString();
            //TaskCompletionSource giúp hai request bắt đầu gần cùng thời điểm.
            var startGate = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);

            async Task<HttpResponseMessage> SendReceiveRequestAsync()
            {
                // Cả hai task dừng ở đây
                await startGate.Task;

                using var httpRequest = new HttpRequestMessage(
                    HttpMethod.Put,
                    "/api/PurchaseOrders/receive");

                httpRequest.Headers.Add(
                    "Idempotency-Key",
                    idempotencyKey);

                httpRequest.Content = JsonContent.Create(request);

                return await _client.SendAsync(httpRequest);
            }

            var firstTask = SendReceiveRequestAsync();
            var secondTask = SendReceiveRequestAsync();

            // Mở cổng để hai request bắt đầu gần như đồng thời
            startGate.SetResult();

            var responses = await Task.WhenAll(
                firstTask,
                secondTask);

            // Assert response
            Assert.All(responses, response =>
                Assert.True(response.IsSuccessStatusCode));

            // Assert database bằng DbContext mới
            using var scope = _factory.Services.CreateScope();

            var context = scope.ServiceProvider
                .GetRequiredService<ApplicationDbContext>();
            //kiểm tra chỉ có duy nhất 1 bản ghi có duy nhất(unique) khóa và hành động
            var idempotencyRecordCount =
                await context.IdempotencyRecords.CountAsync(record =>
                    record.Key == idempotencyKey &&
                    record.Operation == "purchase-order.receive");

            Assert.Equal(1, idempotencyRecordCount);
            //kiểm tra trạng thái của PO 
            var purchaseOrder = await context.PurchaseOrders
                .SingleAsync(order =>
                    order.Id == request.PurchaseOrderId);

            Assert.Equal(
                PurchaseOrderStatus.Received,
                purchaseOrder.Status);

            // Kiểm tra tồn kho chỉ tăng đúng một lần
            var inventoryFirtProduct = await context.InventoryBalances
                .SingleAsync(item =>
                    item.ProductId == dataTest.FirstProductId &&
                    item.WarehouseId == dataTest.WarehouseId);
            var inventorySecondProduct = await context.InventoryBalances
                .SingleAsync(item =>
                    item.ProductId == dataTest.SecondProductId &&
                    item.WarehouseId == dataTest.WarehouseId);

            var firstDetail = await context.PurchaseOrdersDetails.SingleAsync(detail =>
                detail.ProductId == dataTest.FirstProductId);
            var secondDetail = await context.PurchaseOrdersDetails.SingleAsync(detail =>
                detail.ProductId == dataTest.SecondProductId);
            Assert.Equal(5, firstDetail.ActualReceivedQuantity);
            Assert.Equal(5, inventoryFirtProduct.QuantityOnHand);

            Assert.Equal(3, secondDetail.ActualReceivedQuantity);
            Assert.Equal(3, inventorySecondProduct.QuantityOnHand); Assert.All(responses, response => Assert.Equal(HttpStatusCode.NoContent, response.StatusCode));

            var transactionCount = await context.InventoryTransactions
          .CountAsync(transaction =>
              transaction.Reference == purchaseOrder.Code &&
              transaction.TransactionType ==
                  InventoryTransactionType.Receipt);

            Assert.Equal(2, transactionCount);

            var items = await context.InventoryItems
                        .Where(item =>
                            item.InventoryId == inventoryFirtProduct.Id ||
                            item.InventoryId == inventorySecondProduct.Id)
                        .ToListAsync();

            Assert.Equal(2, items.Count);
            Assert.Contains(items, item =>
                item.Quantity == 5 &&
                item.InventoryId == inventoryFirtProduct.Id);
            Assert.Contains(items, item =>
                item.Quantity == 3 &&
                item.InventoryId == inventorySecondProduct.Id);
        }

        //lỗi rollback khi nhận PO =>  không xuất hiện thay đổi trong database vì sử dụng transaction

        [Fact]
        public async Task Receive_PO_When_Failure_Occurs_After_Inventory_Update_Should_Rollback_All_Changes()
        {
            // Arrange
            var (request, dataTest) = await CreateReceivePurchaseOrderRequest();

            var idempotencyKey = Guid.NewGuid().ToString();

            using var failingApplication =
                _factory.WithWebHostBuilder(builder =>
                {
                    builder.ConfigureTestServices(services =>
                    {
                        services.RemoveAll<IIdempotencyRepository>();

                        services.AddScoped<
                            IIdempotencyRepository,
                            FailingIdempotencyRepository>();
                    });
                });

            using var failingClient =
                failingApplication.CreateClient();

            failingClient.DefaultRequestHeaders.Authorization =
                _client.DefaultRequestHeaders.Authorization;

            using var httpRequest = new HttpRequestMessage(
                HttpMethod.Put,
                "/api/PurchaseOrders/receive");

            httpRequest.Headers.Add(
                "Idempotency-Key",
                idempotencyKey);

            httpRequest.Content = JsonContent.Create(request);

            // Act: chỉ gửi đúng một lần
            using var response =
                await failingClient.SendAsync(httpRequest);

            var responseBody =
                await response.Content.ReadAsStringAsync();

            // Assert lỗi giả lập đã thực sự xảy ra
            Assert.Equal(
                HttpStatusCode.Conflict,
                response.StatusCode);

            Assert.Contains(
                "Lỗi giả lập sau khi cập nhật tồn kho",
                responseBody);

            // Assert database bằng DbContext mới
            await using var assertionScope =
                _factory.Services.CreateAsyncScope();

            var context = assertionScope.ServiceProvider
                .GetRequiredService<ApplicationDbContext>();

            Assert.False(await context.InventoryBalances.AnyAsync(
                inventory =>
                    inventory.WarehouseId == dataTest.WarehouseId &&
                    (inventory.ProductId == dataTest.FirstProductId ||
                     inventory.ProductId == dataTest.SecondProductId)));

            Assert.False(await context.InventoryItems.AnyAsync());

            Assert.False(await context.IdempotencyRecords.AnyAsync(
                record =>
                    record.Key == idempotencyKey &&
                    record.Operation == "purchase-order.receive"));

            var purchaseOrder = await context.PurchaseOrders
                .AsNoTracking()
                .Include(order => order.OrderDetails)
                .SingleAsync(order =>
                    order.Id == request.PurchaseOrderId);

            Assert.Equal(
                PurchaseOrderStatus.Shipping,
                purchaseOrder.Status);

            Assert.Null(purchaseOrder.ReceivedDate);
            Assert.Null(purchaseOrder.ReceivedTo);

            Assert.All(purchaseOrder.OrderDetails, detail =>
            {
                Assert.Equal(0, detail.ActualReceivedQuantity);
                Assert.Null(detail.ReceiveTime);
            });

            Assert.False(await context.InventoryTransactions.AnyAsync(
                transaction =>
                    transaction.Reference == purchaseOrder.Code));
        }
        [Fact]
        public async Task Receive_PO_Should_Keep_InventoryBalance_Equal_To_Sum_Of_Lots()
        {
            // Arrange
            var (request, data) =
                await CreateReceivePurchaseOrderRequest();

            var firstProductDetail = request.OrderDetails[0];

            firstProductDetail.Lots =
            [
                new ReceivePurchaseOrderLotDto
                {
                    BatchNumber = $"INVARIANT-A-{data.Suffix}",
                    ReceivedQuantity = 2,
                    UnitCost = 9m,
                    Location = "A-01"
                },
                new ReceivePurchaseOrderLotDto
                {
                    BatchNumber = $"INVARIANT-B-{data.Suffix}",
                    ReceivedQuantity = 3,
                    UnitCost = 9m,
                    Location = "A-02"
                }
             ];

            var idempotencyKey = Guid.NewGuid().ToString();

            using var httpRequest = new HttpRequestMessage(
                HttpMethod.Put,
                "/api/PurchaseOrders/receive");

            httpRequest.Headers.Add(
                "Idempotency-Key",
                idempotencyKey);

            httpRequest.Content = JsonContent.Create(request);

            // Act
            using var response =
                await _client.SendAsync(httpRequest);

            Assert.Equal(
                HttpStatusCode.NoContent,
                response.StatusCode);

            // Assert bằng DbContext mới
            await using var assertionScope =
                _factory.Services.CreateAsyncScope();

            var context = assertionScope.ServiceProvider
                .GetRequiredService<ApplicationDbContext>();

            var balances = await context.InventoryBalances
                .AsNoTracking()
                .Include(balance => balance.Items)
                .Where(balance =>
                    balance.WarehouseId == data.WarehouseId &&
                    (balance.ProductId == data.FirstProductId ||
                     balance.ProductId == data.SecondProductId))
                .ToListAsync();

            Assert.Equal(2, balances.Count);

            Assert.All(balances, balance =>
            {
                var totalLotQuantity =
                    balance.Items.Sum(item => item.Quantity);

                Assert.Equal(
                    totalLotQuantity,
                    balance.QuantityOnHand);
            });

            // Kiểm tra thêm giá trị cụ thể để tránh hai nguồn cùng sai
            var firstBalance = balances.Single(balance =>
                balance.ProductId == data.FirstProductId);

            var secondBalance = balances.Single(balance =>
                balance.ProductId == data.SecondProductId);

            Assert.Equal(5, firstBalance.QuantityOnHand);
            Assert.Equal(2, firstBalance.Items.Count);
            Assert.Equal(5, firstBalance.Items.Sum(item => item.Quantity));

            Assert.Equal(3, secondBalance.QuantityOnHand);
            Assert.Single(secondBalance.Items);
            Assert.Equal(3, secondBalance.Items.Sum(item => item.Quantity));
        }

        private async Task<(ReceivePurchaseOrderRequestDto receiveRequest, PurchaseOrderTestData dataTest)> CreateReceivePurchaseOrderRequest()
        {

            var data = await SeedPurchaseOrderDependenciesAsync();
            var firstBatch = $"PO-BATCH-A-{data.Suffix}";
            var secondBatch = $"PO-BATCH-B-{data.Suffix}";

            using var scope = _factory.Services.CreateScope();
            await LoginAsManagerAsync(data.Suffix);

            var service = scope.ServiceProvider.GetRequiredService<IPurchaseOrderService>();
            var order = await service.CreateAsync(new CreatePurchaseOrderDto
            {
                SupplierId = data.SupplierId,
                ReceivingWarehouseId = data.WarehouseId,
                ExpectedReceiveDate = DateTime.UtcNow.Date.AddDays(2),
                Freight = 5m,
                Products =
                [
                    new PurchaseOrderDetailCreateDto
                {
                    ProductId = data.FirstProductId,
                    OrderedQuantity = 5,
                    UnitPrice = 10m
                },
                new PurchaseOrderDetailCreateDto
                {
                    ProductId = data.SecondProductId,
                    OrderedQuantity = 3,
                    UnitPrice = 20m
                }
                ]
            });

            Assert.Equal(PurchaseOrderStatus.Draft, order.Status);
            Assert.Equal(115m, order.TotalPrice);

            await service.UpdateStatusAsync(order.Id, PurchaseOrderStatus.Sent);
            await service.UpdateStatusAsync(order.Id, PurchaseOrderStatus.Confirmed);
            await service.UpdateStatusAsync(order.Id, PurchaseOrderStatus.Shipping);

            var firstDetail = order.OrderDetails.Single(detail =>
                detail.ProductId == data.FirstProductId);
            var secondDetail = order.OrderDetails.Single(detail =>
                detail.ProductId == data.SecondProductId);
            var receiveRequest = new ReceivePurchaseOrderRequestDto
            {
                PurchaseOrderId = order.Id,
                OrderDetails =
           [
               new ReceivePurchaseOrderProductDto
                {
                    PurchaseOrderDetailId = firstDetail.Id,
                    Lots =
                    [
                        new ReceivePurchaseOrderLotDto
                        {
                            BatchNumber = firstBatch,
                            ReceivedQuantity = 5,
                            UnitCost = 9m,
                            Location = "A-01"
                        }
                    ]
                },
                new ReceivePurchaseOrderProductDto
                {
                    PurchaseOrderDetailId = secondDetail.Id,
                    Lots =
                    [
                        new ReceivePurchaseOrderLotDto
                        {
                            BatchNumber = secondBatch,
                            ReceivedQuantity = 3,
                            UnitCost = 18m,
                            Location = "B-01"
                        }
                    ]
                }
           ]
            };
            return (receiveRequest, data);
        }

        //tạo các phụ thuộc của PO: product, warehouse , supplier 
        private async Task<PurchaseOrderTestData> SeedPurchaseOrderDependenciesAsync()
        {
            var suffix = Guid.NewGuid().ToString("N");
            var data = new PurchaseOrderTestData(
                suffix,
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid());

            using var scope = _factory.Services.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            context.Suppliers.Add(new Supplier
            {
                Id = data.SupplierId,
                Name = $"Supplier {suffix}",
                Code = $"SUP-{suffix}",
                Address = "Test address",
                Phone = "0900000000",
                IsActive = true
            });
            context.Warehouses.Add(new Warehouse
            {
                Id = data.WarehouseId,
                Name = $"Warehouse {suffix}",
                Code = $"WH-{suffix}",
                Address = "Test address",
                Phone = "0900000000",
                Capacity = 1000
            });
            context.Products.AddRange(
                CreateProduct(data.FirstProductId, $"P1-{suffix}", data.SupplierId),
                CreateProduct(data.SecondProductId, $"P2-{suffix}", data.SupplierId),
                CreateProduct(data.ThirdProductId, $"P3-{suffix}", data.SupplierId));
            await context.SaveChangesAsync();

            return data;
        }

        private static Product CreateProduct(Guid id, string code, Guid supplierId) => new()
        {
            Id = id,
            Name = $"Product {code}",
            Code = code,
            UnitPrice = 10m,
            SupplierId = supplierId
        };

        private sealed record PurchaseOrderTestData(
            string Suffix,
            Guid SupplierId,
            Guid WarehouseId,
            Guid FirstProductId,
            Guid SecondProductId,
            Guid ThirdProductId);
        private async Task LoginAsManagerAsync(string suffix)
        {
            const string password = "StrongPassword!123";
            var username = $"inventory-{suffix}";

            var registerResponse = await _client.PostAsJsonAsync(
                "/api/auth/register",
                new
                {
                    Email = $"inventory-{suffix}@example.com",
                    Username = username,
                    Password = password
                });

            Assert.Equal(
                HttpStatusCode.Created,
                registerResponse.StatusCode);

            await using (var scope = _factory.Services.CreateAsyncScope())
            {
                var context = scope.ServiceProvider
                    .GetRequiredService<ApplicationDbContext>();

                var user = await context.Users
                    .SingleAsync(item => item.Username == username);

                var managerRole = await context.Roles
                    .SingleAsync(role => role.Name == "Manager");

                context.UserRoles.Add(new UserRole
                {
                    UserId = user.Id,
                    RoleId = managerRole.Id
                });

                await context.SaveChangesAsync();
            }

            var loginResponse = await _client.PostAsJsonAsync(
                "/api/auth/login",
                new
                {
                    Username = username,
                    Password = password
                });

            Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);

            var token = await loginResponse.Content
                .ReadFromJsonAsync<TokenResponseDto>();

            Assert.NotNull(token);

            _client.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue(
                    "Bearer",
                    token.AccessToken);
        }
        private sealed class FailingIdempotencyRepository
           : IIdempotencyRepository
        {
            public Task<IdempotencyRecord?> GetAsync(
                string key,
                string operation)
            {
                return Task.FromResult<IdempotencyRecord?>(null);
            }

            public Task CreateAsync(IdempotencyRecord record)
            {
                throw new ConflictException(
                    "Lỗi giả lập sau khi cập nhật tồn kho.");
            }
        }
    }

}

