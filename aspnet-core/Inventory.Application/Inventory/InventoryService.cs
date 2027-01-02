using AutoMapper;
using Inventory.Application.Abstraction.Caching;
using Inventory.Application.Common.Models;
using Inventory.Application.Inventory.Dto;
using Inventory.Application.Inventory.Dto.Adjust;
using Inventory.Application.Inventory.Dto.Issue;
using Inventory.Application.Inventory.Dto.Receive;
using Inventory.Application.Inventory.Dto.Reservation;
using Inventory.Application.Inventory.Dto.Transfer;
using Inventory.Application.Products.DTOs;
using Inventory.Domain.Entities;
using Inventory.Domain.Enums;
using Inventory.Domain.Exceptions;
using Inventory.Domain.Interfaces;

namespace Inventory.Application.Inventory;

public sealed class InventoryService(
    IInventoryRepository inventoryRepository,
    IProductRepository productRepository,
    IWarehouseRepository warehouseRepository,
    IMapper mapper,
    ISalesOrderRepository salesOrders,
ICacheService cacheService
    ) : IInventoryService
{
    public async Task<InventoryDto> GetByWarehouseAndProductAsync(Guid warehouseId, Guid productId)
    {
        if (warehouseId == Guid.Empty || productId == Guid.Empty)
            throw new ValidationException("Kho và sản phẩm là bắt buộc.");

        var inventory = await inventoryRepository.GetReadOnlyByWarehouseAndProductAsync(warehouseId, productId);
        if (inventory is null)
            throw new NotFoundException("Không tìm thấy tồn kho của sản phẩm tại kho này.");

        return mapper.Map<InventoryDto>(inventory);
    }

    public async Task<PagedResult<InventoryDto>> GetPagedAsync(
        int pageSize,
        int pageNumber,
        Guid? warehouseId,
        Guid? productId,
        string? warehouseSearch,
        string? productSearch,
        string? sortBy,
        bool sortDescending)
    {
        ValidatePagination(pageSize, pageNumber);
        ValidateOptionalId(warehouseId, "Mã định danh kho không hợp lệ.");
        ValidateOptionalId(productId, "Mã định danh sản phẩm không hợp lệ.");

        var (inventoryBalances, totalCount) = await inventoryRepository.GetPagedAsync(
            pageSize,
            pageNumber,
            warehouseId,
            productId,
            warehouseSearch,
            productSearch,
            sortBy,
            sortDescending);

        return new PagedResult<InventoryDto>
        {
            PageNumber = pageNumber,
            PageSize = pageSize,
            TotalCount = totalCount,
            Items = mapper.Map<List<InventoryDto>>(inventoryBalances)
        };
    }

    public async Task<List<InventoryItemDto>> GetLotsById(Guid warehouseId, Guid productId)
    {
        return mapper.Map<List<InventoryItemDto>>(await GetInventoryLotsAsync(warehouseId, productId));
    }

    public async Task<IssueLotSuggestionDto> SuggestIssueLotsAsync(
        Guid warehouseId, Guid productId, int requestedQuantity)
    {
        if (requestedQuantity <= 0)
            throw new ValidationException("Số lượng cần xuất phải lớn hơn 0.");

        var lots = await GetInventoryLotsAsync(warehouseId, productId);
        var inventory = await inventoryRepository.GetReadOnlyByWarehouseAndProductAsync(warehouseId, productId);
        if (inventory is null)
        {
            return new IssueLotSuggestionDto([], requestedQuantity);
        }
        var asOfUtc = DateTime.UtcNow;
        var eligibleQuantity = lots
            .Where(lot => lot.Quantity > 0 &&
                (!lot.ExpiryDate.HasValue || lot.ExpiryDate.Value > asOfUtc))
            .Sum(lot => lot.Quantity);

        var availableToIssue = eligibleQuantity - inventory.ReservedQuantity;
        // Xuất thủ công chỉ được dùng lượng khả dụng sau khi trừ lượng giữ.
        var quantityToAllocate = Math.Min(requestedQuantity, Math.Max(0, availableToIssue));
        if (quantityToAllocate == 0)
            return new IssueLotSuggestionDto([], requestedQuantity);

        var (allocations, shortage) = FefoLotAllocator.Allocate(lots, quantityToAllocate, asOfUtc);
        return new IssueLotSuggestionDto(allocations, requestedQuantity - quantityToAllocate + shortage);
    }

    private async Task<List<InventoryItem>> GetInventoryLotsAsync(Guid warehouseId, Guid productId)
    {
        if (!await warehouseRepository.ExistsByIdAsync(warehouseId))
            throw new NotFoundException("Kho không tồn tại.");
        if (!await productRepository.ExistByIdAsync(productId))
            throw new NotFoundException("Sản phẩm không tồn tại.");
        return await inventoryRepository.GetListItemAsync(warehouseId, productId);
    }

    public async Task<PagedResult<InventoryTransactionDto>> GetTransactionsAsync(int pageSize, int pageNumber, Guid? warehouseId, Guid? productId, InventoryTransactionType? transactionType, Guid? createdByUserId, string? reference)
    {
        ValidatePagination(pageSize, pageNumber);

        var (inventoryTransactions, totalCount) = await inventoryRepository.GetTransactionsAsync(
            pageSize,
            pageNumber,
            warehouseId,
            productId,
            transactionType,
            createdByUserId,
            reference);

        return new PagedResult<InventoryTransactionDto>
        {
            Items = mapper.Map<List<InventoryTransactionDto>>(inventoryTransactions),
            TotalCount = totalCount,
            PageNumber = pageNumber,
            PageSize = pageSize,
        };
    }
    public async Task UpdateStockLevelsAsync(Guid inventoryId, UpdateStockLevelsRequest request)
    {
        if (inventoryId == Guid.Empty) throw new ValidationException("Mã tồn kho là bắt buộc");
        if (request.MinStock < 0)
            throw new ValidationException("Mức tồn tối thiểu không được âm.");

        if (request.MaxStock <= request.MinStock)
            throw new ValidationException(
                "Mức tồn tối đa phải lớn hơn mức tồn tối thiểu.");
        var inventory = await inventoryRepository.GetByIdAsync(inventoryId);
        if (inventory is null)
            throw new NotFoundException("Không tìm thấy tồn kho cần cập nhật");
        inventory.MaxStock = request.MaxStock;
        inventory.MinStock = request.MinStock;
        await inventoryRepository.UpdateInventoryAsync(inventory);
        await cacheService.RemoveAsync(CacheKeys.Inventory.LowStock);
        await cacheService.RemoveAsync(CacheKeys.Inventory.ExcessStock);
    }
    public async Task TransferAsync(TransferInventoryRequestDto request, Guid userId)
    {
        if (request is null)
            throw new ValidationException("Thông tin phiếu chuyển kho là bắt buộc.");

        ValidateTransferRequest(request, userId);

        if (!await warehouseRepository.ExistsByIdAsync(request.SourceWarehouseId))
            throw new NotFoundException("Kho nguồn không tồn tại.");
        if (!await warehouseRepository.ExistsByIdAsync(request.DestinationWarehouseId))
            throw new NotFoundException("Kho đích không tồn tại.");
        var hasClientReference = !string.IsNullOrWhiteSpace(request.Reference);

        var reference = NormalizeOrCreateReference(request.Reference);

        await inventoryRepository.ExecuteInTransactionAsync(async () =>
        {
            if (hasClientReference &&
                     await inventoryRepository.TransactionReferenceExistsAsync(
                         request.SourceWarehouseId,
                         InventoryTransactionType.TransferOut,
                         reference))
            {
                throw new ConflictException("Phiếu chuyển kho này đã được thực hiện trước đó.");
            }
            foreach (var product in request.Products)
            {
                if (product.ProductId == Guid.Empty) { throw new ValidationException("Mã sản phảm là bắt buộc"); }
                if (!await productRepository.ExistByIdAsync(product.ProductId))
                    throw new NotFoundException("Sản phẩm không tồn tại.");
                var sourceInventory = await inventoryRepository.GetByWarehouseAndProductAsync(
                    request.SourceWarehouseId,
                    product.ProductId);
                if (sourceInventory is null)
                    throw new NotFoundException("Kho nguồn chưa có tồn kho của sản phẩm này.");
                var requestedQuantity = product.Lots.Sum(lot => lot.Quantity);
                if (sourceInventory.AvailableQuantity < requestedQuantity)
                    throw new ConflictException("Số lượng khả dụng tại kho nguồn không đủ để chuyển.");

                var destinationInventory = await inventoryRepository.GetByWarehouseAndProductAsync(
                   request.DestinationWarehouseId,
                   product.ProductId);
                if (destinationInventory is null)
                {
                    destinationInventory = CreateInventoryBalance(request.DestinationWarehouseId, product.ProductId);
                    await inventoryRepository.AddInventoryAsync(destinationInventory);
                }


                foreach (var lotRequest in product.Lots)
                {
                    var batchNumber = lotRequest.BatchNumber.Trim();
                    var sourceLot = await inventoryRepository.GetInventoryItemAsync(sourceInventory.Id, batchNumber);
                    if (sourceLot is null)
                    {
                        throw new NotFoundException("Kho nguồn không tồn tại lô hàng này");
                    }
                    if (sourceLot.Quantity < lotRequest.Quantity)
                    {
                        throw new ConflictException("Số lượng khả dụng trong lô tại kho nguồn không đủ để chuyển.");
                    }
                    sourceLot.Quantity -= lotRequest.Quantity;

                    var destinationLot = await inventoryRepository.GetInventoryItemAsync(destinationInventory.Id, batchNumber);
                    if (destinationLot is null)
                    {
                        destinationLot = CreateTransferredInventoryItem(
                        sourceLot,
                        destinationInventory.Id,
                        lotRequest.Quantity,
                        lotRequest.DestinationLocation);
                        await inventoryRepository.AddInventoryItemAsync(destinationLot);
                    }
                    else
                    {
                        if (destinationLot.ManufactureDate != sourceLot.ManufactureDate || destinationLot.ExpiryDate != sourceLot.ExpiryDate)
                        {
                            throw new ConflictException($"Lô '{sourceLot.BatchNumber}' tại kho đích có ngày sản xuất hoặc hạn sử dụng không khớp.");
                        }
                        var newQuantity = checked(destinationLot.Quantity + lotRequest.Quantity);

                        destinationLot.UnitCost =
                            ((destinationLot.Quantity * destinationLot.UnitCost) +
                             (lotRequest.Quantity * sourceLot.UnitCost))
                            / newQuantity;

                        destinationLot.Quantity = newQuantity;
                        destinationLot.Quantity = checked(
                            destinationLot.Quantity + lotRequest.Quantity);
                    }
                    await inventoryRepository.AddTransactionAsync(CreateTransaction(
                  request.SourceWarehouseId,
                  product.ProductId,
                  userId,
                  InventoryTransactionType.TransferOut,
                  lotRequest.Quantity,
                  reference,
                  request.Notes,
                  sourceLot.Id));

                    await inventoryRepository.AddTransactionAsync(CreateTransaction(
                        request.DestinationWarehouseId,
                        product.ProductId,
                        userId,
                        InventoryTransactionType.TransferIn,
                        lotRequest.Quantity,
                        reference,
                        request.Notes,
                        destinationLot.Id));

                }
                sourceInventory.QuantityOnHand -= requestedQuantity;
                sourceInventory.LastUpdatedAt = DateTime.UtcNow;

                destinationInventory.QuantityOnHand = checked(destinationInventory.QuantityOnHand + requestedQuantity);
                destinationInventory.LastUpdatedAt = DateTime.UtcNow;

            }
        });

        await InvalidateInventoryAlertCacheAsync();
    }
    private static InventoryItem CreateTransferredInventoryItem(
    InventoryItem sourceLot,
    Guid destinationInventoryId,
    int quantity,
    string? destinationLocation) => new()
    {
        Id = Guid.NewGuid(),
        InventoryId = destinationInventoryId,
        BatchNumber = sourceLot.BatchNumber,
        Quantity = quantity,
        UnitCost = sourceLot.UnitCost,
        ManufactureDate = sourceLot.ManufactureDate,
        ExpiryDate = sourceLot.ExpiryDate,
        DateReceived = DateTime.UtcNow,
        Location = destinationLocation?.Trim() ?? string.Empty
    };

    private static void ValidateTransferRequest(
        TransferInventoryRequestDto request,
        Guid userId)
    {
        if (userId == Guid.Empty)
            throw new ValidationException("Người thực hiện phiếu chuyển kho không hợp lệ.");
        if (request.SourceWarehouseId == Guid.Empty || request.DestinationWarehouseId == Guid.Empty)
            throw new ValidationException("Kho nguồn và kho đích là bắt buộc.");
        if (request.SourceWarehouseId == request.DestinationWarehouseId)
            throw new ValidationException("Kho nguồn và kho đích phải khác nhau.");
        if (request.Products is null || request.Products.Count == 0)
            throw new ValidationException("Phiếu chuyển kho phải có ít nhất một sản phẩm.");
        if (request.Reference?.Trim().Length > 100)
            throw new ValidationException("Mã tham chiếu không được vượt quá 100 ký tự.");
        if (request.Notes?.Trim().Length > 500)
            throw new ValidationException("Ghi chú không được vượt quá 500 ký tự.");

        foreach (var product in request.Products)
        {
            if (product.ProductId == Guid.Empty)
                throw new ValidationException("Sản phẩm trong phiếu chuyển kho không hợp lệ.");
            if (product.Lots is null || product.Lots.Count == 0)
                throw new ValidationException("Mỗi sản phẩm phải có ít nhất một lô cần chuyển.");

            foreach (var lot in product.Lots)
            {
                if (string.IsNullOrWhiteSpace(lot.BatchNumber))
                    throw new ValidationException("Mã lô là bắt buộc.");
                if (lot.BatchNumber.Trim().Length > 100)
                    throw new ValidationException("Mã lô không được vượt quá 100 ký tự.");
                if (lot.Quantity <= 0)
                    throw new ValidationException("Số lượng chuyển của lô phải lớn hơn 0.");
            }

            var duplicateLot = product.Lots
                .GroupBy(lot => lot.BatchNumber.Trim(), StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault(group => group.Count() > 1);
            if (duplicateLot is not null)
            {
                throw new ValidationException(
                    $"Lô '{duplicateLot.Key}' bị lặp trong cùng một sản phẩm.");
            }

            var totalQuantity = product.Lots.Sum(lot => (long)lot.Quantity);
            if (totalQuantity > int.MaxValue)
                throw new ValidationException("Tổng số lượng chuyển của sản phẩm vượt quá giới hạn cho phép.");
        }

        var duplicateProduct = request.Products
            .GroupBy(product => product.ProductId)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicateProduct is not null)
            throw new ValidationException("Mỗi sản phẩm chỉ được xuất hiện một lần trong phiếu chuyển kho.");
    }
    private static void ValidateReservationRequest(ReserveInventoryRequestDto request, Guid userId)
    {
        if (request.WarehouseId == Guid.Empty)
            throw new ValidationException("Mã kho là bắt buộc");
        if (request.Products is null || request.Products.Count == 0)
        {
            throw new ValidationException("Danh sách phải có ít nhất một sản phẩm");
        }
        foreach (var product in request.Products)
        {
            if (product.ProductId == Guid.Empty)
                throw new ValidationException("Mã sản phẩm là bắt buộc");
            if (product.Quantity <= 0)
                throw new ValidationException("Số lượng phải lớn hơn 0.");
        }
        if (userId == Guid.Empty)
            throw new ValidationException("Người thực hiện là bắt buộc.");
        if (request.ExpiresAt.HasValue && request.ExpiresAt.Value <= DateTime.UtcNow)
            throw new ValidationException("Thời hạn giữ hàng phải lớn hơn thời điểm hiện tại.");

        var duplicateProduct = request.Products
            .GroupBy(product => product.ProductId)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicateProduct is not null)
            throw new ValidationException("Mỗi sản phẩm chỉ được xuất hiện một lần trong yêu cầu giữ hàng.");

    }

    public async Task<CreateReservationResultDto> CreateReservationAsync(
        ReserveInventoryRequestDto request,
        Guid userId)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateReservationRequest(request, userId);
        var code = CreateReservationCode(request.Reference);
        var createdAt = DateTime.UtcNow;
        var createdReservations = new List<ReservationItemDto>();

        await inventoryRepository.ExecuteInTransactionAsync(async () =>
        {
            foreach (var product in request.Products)
            {
                await EnsureProductAndWarehouseExistAsync(product.ProductId, request.WarehouseId);
                var inventory = await inventoryRepository.GetByWarehouseAndProductAsync(request.WarehouseId, product.ProductId);
                if (inventory is null)
                    throw new NotFoundException("Không tìm thấy tồn kho của sản phẩm tại kho này.");
                var lotAvailable = await inventoryRepository.GetListItemAsync(request.WarehouseId, product.ProductId);
                var asOfUtc = DateTime.UtcNow;
                var eligibleQuantity = lotAvailable
                    .Where(lot => lot.Quantity > 0 &&
                        (!lot.ExpiryDate.HasValue || lot.ExpiryDate.Value > asOfUtc))
                    .Sum(lot => lot.Quantity);
                var availableToIssue = eligibleQuantity - inventory.ReservedQuantity;
                if (availableToIssue < product.Quantity)
                    throw new ConflictException("Số lượng khả dụng không đủ để giữ hàng.");

                var reservationId = Guid.NewGuid();
                inventory.ReservedQuantity = checked(inventory.ReservedQuantity + product.Quantity);
                await inventoryRepository.AddReservationAsync(new InventoryReservation
                {
                    Id = reservationId,
                    InventoryId = inventory.Id,
                    Reference = code,
                    Quantity = product.Quantity,
                    Status = InventoryReservationStatus.Active,
                    CreatedByUserId = userId,
                    CreatedAt = createdAt,
                    ExpiresAt = request.ExpiresAt,
                    SalesOrderDetailId = product.SalesOrderDetailId,
                });
                inventory.LastUpdatedAt = DateTime.UtcNow;
                createdReservations.Add(new ReservationItemDto
                {
                    ReservationId = reservationId,
                    WarehouseId = request.WarehouseId,
                    ProductId = product.ProductId,
                    Quantity = product.Quantity,
                    Status = InventoryReservationStatus.Active
                });
            }

        });
        await InvalidateInventoryAlertCacheAsync();

        return new CreateReservationResultDto
        {
            Code = code,
            CreatedAt = createdAt,
            ExpiresAt = request.ExpiresAt,
            Items = createdReservations
        };
    }

    public async Task<InventoryDto> ReleaseReservationAsync(Guid reservationId, Guid userId)
    {
        if (reservationId == Guid.Empty)
            throw new ValidationException("Mã reservation là bắt buộc.");
        if (userId == Guid.Empty)
            throw new ValidationException("Người thực hiện là bắt buộc.");
        InventoryBalance? updatedInventory = null;
        await inventoryRepository.ExecuteInTransactionAsync(async () =>
        {
            var reservation = await inventoryRepository.GetReservationByIdAsync(reservationId)
                ?? throw new NotFoundException("Không tìm thấy lượt giữ hàng.");

            if (reservation.SalesOrderDetailId.HasValue)
                throw new ConflictException("Lượt giữ này thuộc đơn bán. Vui lòng hủy đơn bán để giải phóng hàng.");

            reservation.Release(DateTime.UtcNow);
            updatedInventory = reservation.Inventory;
        });

        await InvalidateInventoryAlertCacheAsync();
        return MapToDto(updatedInventory!);
    }


    //nhập kho
    public async Task<List<InventoryDto>> ReceiveAsync(
        ReceiveInventoryRequestDto request,
        Guid userId)
    {
        ValidateReceiveRequest(request, userId);

        var hasClientReference = !string.IsNullOrWhiteSpace(request.Reference);
        var reference = NormalizeOrCreateReference(request.Reference);
        var updatedInventories = new List<InventoryBalance>();

        await inventoryRepository.ExecuteInTransactionAsync(async () =>
        {
            // Một mã tham chiếu đại diện cho toàn bộ phiếu nhập. Nếu mã này đã có
            // giao dịch nhập thì từ chối để tránh cộng tồn hai lần khi client gửi lại.
            if (hasClientReference &&
                await inventoryRepository.TransactionReferenceExistsAsync(
                    request.WarehouseId,
                    InventoryTransactionType.Receipt,
                    reference))
            {
                throw new ConflictException("Phiếu nhập này đã được thực hiện trước đó.");
            }

            foreach (var product in request.Products)
            {
                await EnsureProductAndWarehouseExistAsync(product.ProductId, request.WarehouseId);
                var inventory = await ReceiveProductAsync(
                    request,
                    product,
                    userId,
                    reference);

                updatedInventories.Add(inventory);
            }
        });
        await InvalidateInventoryAlertCacheAsync();

        return updatedInventories.Select(MapToDto).ToList();
    }

    private async Task<InventoryBalance> ReceiveProductAsync(
        ReceiveInventoryRequestDto request,
        ReceiveProductDto productRequest,
        Guid userId,
        string reference)
    {
        var inventory = await inventoryRepository.GetByWarehouseAndProductAsync(
            request.WarehouseId,
            productRequest.ProductId);

        if (inventory is null)
        {
            inventory = CreateInventoryBalance(request.WarehouseId, productRequest.ProductId);
            await inventoryRepository.AddInventoryAsync(inventory);
        }

        foreach (var lot in productRequest.Lots)
        {
            var batchNumber = lot.BatchNumber.Trim();
            var inventoryItem = await inventoryRepository.GetInventoryItemAsync(
                inventory.Id,
                batchNumber);

            if (inventoryItem is null)
            {
                inventoryItem = CreateInventoryItem(lot, inventory.Id, batchNumber);
                await inventoryRepository.AddInventoryItemAsync(inventoryItem);
            }
            else
            {
                EnsureLotMetadataMatches(inventoryItem, lot);
                inventoryItem.Quantity = checked(inventoryItem.Quantity + lot.Quantity);
            }

            await inventoryRepository.AddTransactionAsync(CreateTransaction(
                request.WarehouseId,
                productRequest.ProductId,
                userId,
                InventoryTransactionType.Receipt,
                lot.Quantity,
                reference,
                request.Notes,
                inventoryItem.Id));
        }

        var receivedQuantity = productRequest.Lots.Sum(lot => lot.Quantity);
        inventory.QuantityOnHand = checked(inventory.QuantityOnHand + receivedQuantity);
        inventory.LastUpdatedAt = DateTime.UtcNow;

        return inventory;
    }

    private static InventoryItem CreateInventoryItem(
        ReceiveLotDto receiveLotDto,
        Guid inventoryId,
        string batchNumber) => new()
        {
            Id = Guid.NewGuid(),
            InventoryId = inventoryId,
            Quantity = receiveLotDto.Quantity,
            UnitCost = receiveLotDto.UnitCost,
            BatchNumber = batchNumber,
            ManufactureDate = receiveLotDto.ManufactureDate,
            ExpiryDate = receiveLotDto.ExpiryDate,
            DateReceived = DateTime.UtcNow,
            Location = receiveLotDto.Location?.Trim() ?? string.Empty
        };

    private static void EnsureLotMetadataMatches(
        InventoryItem inventoryItem,
        ReceiveLotDto receiveLotDto)
    {
        if (inventoryItem.ManufactureDate != receiveLotDto.ManufactureDate || inventoryItem.ExpiryDate != receiveLotDto.ExpiryDate)
        {
            throw new ConflictException(
                $"Lô '{inventoryItem.BatchNumber}' đã tồn tại nhưng ngày sản xuất hoặc hạn sử dụng không khớp.");
        }
    }

    private static void ValidateReceiveRequest(
        ReceiveInventoryRequestDto request,
        Guid userId)
    {
        if (request is null)
            throw new ValidationException("Thông tin phiếu nhập là bắt buộc.");
        if (request.WarehouseId == Guid.Empty)
            throw new ValidationException("Kho nhập là bắt buộc.");
        if (userId == Guid.Empty)
            throw new ValidationException("Người thực hiện phiếu nhập không hợp lệ.");
        if (request.PurchaseOrderId.HasValue && request.PurchaseOrderId == Guid.Empty)
            throw new ValidationException("Mã đơn mua không hợp lệ.");
        if (request.Products is null || request.Products.Count == 0)
            throw new ValidationException("Phiếu nhập phải có ít nhất một sản phẩm.");
        if (request.Reference?.Trim().Length > 100)
            throw new ValidationException("Mã tham chiếu không được vượt quá 100 ký tự.");
        if (request.Notes?.Trim().Length > 500)
            throw new ValidationException("Ghi chú không được vượt quá 500 ký tự.");

        var duplicateProduct = request.Products
            .GroupBy(product => product.ProductId)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicateProduct is not null)
            throw new ValidationException("Mỗi sản phẩm chỉ được xuất hiện một lần trong phiếu nhập.");

        foreach (var product in request.Products)
        {
            if (product.ProductId == Guid.Empty)
                throw new ValidationException("Sản phẩm trong phiếu nhập không hợp lệ.");
            if (product.Lots is null || product.Lots.Count == 0)
                throw new ValidationException("Mỗi sản phẩm phải có ít nhất một lô.");

            var duplicateBatch = product.Lots
                .Where(lot => !string.IsNullOrWhiteSpace(lot.BatchNumber))
                .GroupBy(lot => lot.BatchNumber.Trim(), StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault(group => group.Count() > 1);
            if (duplicateBatch is not null)
                throw new ValidationException(
                    $"Mã lô '{duplicateBatch.Key}' bị lặp trong cùng một sản phẩm.");

            foreach (var lot in product.Lots)
            {
                if (string.IsNullOrWhiteSpace(lot.BatchNumber))
                    throw new ValidationException("Mã lô là bắt buộc.");
                if (lot.BatchNumber.Trim().Length > 100)
                    throw new ValidationException("Mã lô không được vượt quá 100 ký tự.");
                if (lot.Quantity <= 0)
                    throw new ValidationException("Số lượng của lô phải lớn hơn 0.");
                if (lot.UnitCost < 0)
                    throw new ValidationException("Giá vốn của lô không được âm.");
                if (lot.ManufactureDate.HasValue &&
                    lot.ExpiryDate.HasValue &&
                    lot.ExpiryDate.Value < lot.ManufactureDate.Value)
                {
                    throw new ValidationException(
                        "Hạn sử dụng của lô không được trước ngày sản xuất.");
                }
            }
        }
    }
    //xuất kho
    public Task<List<InventoryDto>> IssueAsync(IssueInventoryRequestDto request, Guid userId) =>
        IssueAsyncCore(request, userId, null);

    public Task IssueSalesOrderAsync(
        IssueInventoryRequestDto request, IReadOnlyDictionary<Guid, Guid> detailIdsByProduct, Guid userId) =>
        IssueAsyncCore(request, userId, detailIdsByProduct);

    private async Task<List<InventoryDto>> IssueAsyncCore(
        IssueInventoryRequestDto request,
        Guid userId,
        IReadOnlyDictionary<Guid, Guid>? detailIdsByProduct)
    {
        if (request == null)
            throw new ValidationException("Thông tin phiếu xuất là bắt buộc.");

        await ValidateIssueRequest(request, userId);
        //nếu request.reference null thì hasClientReference = false | request.reference not null thì hasClientReference = true
        //=>hasClientReference cho biết request có cung cấp một giá trị Reference hợp lệ (không null, không rỗng, không chỉ chứa khoảng trắng) hay không.
        var hasClientReference = !string.IsNullOrWhiteSpace(request.Reference);
        var reference = NormalizeOrCreateReference(request.Reference);

        var updatedInventories = new List<InventoryBalance>();
        await inventoryRepository.ExecuteInTransactionAsync(async () =>
        {
            //nêu request.reference hợp lệ
            if (hasClientReference)
            {
                //trường hợp này lọc việc xuất lẻ dòng đơn mua => nên kiểm tra nếu có có reference là saleOrderCOde nhưng lại không truyền cặp giá trị Dictiontory thì là xuất ngoài saleOrder
                if (detailIdsByProduct == null && await salesOrders.ExistsByCodeAsync(reference))
                    throw new ConflictException("Hãy chọn chế độ xuất theo đơn bán để xuất cho mã đơn này.");

                //tìm reference trong giao dịch xem đã được thực hiện trước đó chưa => rồi thì báo lỗi
                await ValidateTransactionReferenceExistsAsync(
                    request.WarehouseId,
                    InventoryTransactionType.Issue,
                    reference);
            }

            foreach (var product in request.Products)
            {
                InventoryReservation? activeReservation = null;
                var inventory = await inventoryRepository.GetByWarehouseAndProductAsync(request.WarehouseId, product.ProductId);
                if (inventory == null)
                    throw new NotFoundException("Không tìm thấy tồn kho của sản phẩm tại kho này.");
                //trường hợp duyệt theo đơn mua
                if (detailIdsByProduct != null)
                {
                    //tìm lượt giữ hàng tương ứng
                    activeReservation = await inventoryRepository.GetActiveReservationBySaleOrderDetailIdAsync(
                        detailIdsByProduct[product.ProductId], reference);
                    if (activeReservation == null || activeReservation.InventoryId != inventory.Id)
                        throw new ConflictException("Không tìm thấy lượt giữ hàng phù hợp của dòng đơn bán.");
                }
                else if (hasClientReference)//có vẻ là trường hợp xuất thủ công => cũng tìm lượt giữ hàng
                {
                    activeReservation = await inventoryRepository.GetActiveReservationAsync(
                        inventory.Id,
                        reference);
                }

                var requestedQuantity = product.Lots.Sum(lot => lot.Quantity);//tổng số lượng xuất theo lô
                var lotAvailable = await inventoryRepository.GetListItemAsync(request.WarehouseId, product.ProductId);//tổng số lượng tồn 
                var asOfUtc = DateTime.UtcNow;
                //lấy ra số lượng hợp lệ(chưa hết hạn hoặc không có hạn)
                var eligibleQuantity = lotAvailable
                    .Where(lot => lot.Quantity > 0 &&
                        (!lot.ExpiryDate.HasValue || lot.ExpiryDate.Value > asOfUtc))
                    .Sum(lot => lot.Quantity);

                //nếu mà đơn xuất có lượt giữ đang active thì validate tính hợp lệ
                if (activeReservation != null)
                {
                    if (activeReservation.ExpiresAt.HasValue &&
                        activeReservation.ExpiresAt.Value <= asOfUtc)
                    {
                        throw new ConflictException("Lượt giữ hàng đã hết hạn.");
                    }

                    if (activeReservation.Quantity != requestedQuantity)
                        throw new ConflictException("Số lượng xuất phải bằng số lượng đang được giữ.");
                    if (inventory.QuantityOnHand < requestedQuantity ||
                        inventory.ReservedQuantity < requestedQuantity)
                    {
                        throw new ConflictException("Dữ liệu số lượng giữ hàng không nhất quán.");
                    }

                }
                //số lượng giữ trong inventory phải bằng lượng giữ trong reservation
                var reservedForOthers = inventory.ReservedQuantity - (activeReservation?.Quantity ?? 0);//số lẹch 
                //eligibleQuantity: là tổng tồn hợp lệ theo lô(còn hạn) - reservedForOthers: tổng lượt giữ
                if (requestedQuantity > eligibleQuantity - reservedForOthers)
                    throw new ConflictException("Số lượng khả dụng không đủ để xuất kho.");
                //lặp qua từng lô để trừ lượng xuất và tạo transaction
                foreach (var lot in product.Lots)
                {
                    var batchNumber = lot.BatchNumber.Trim();
                    var inventoryItem = await inventoryRepository.GetInventoryItemAsync(
                        inventory.Id,
                        batchNumber);
                    if (inventoryItem == null)
                        throw new NotFoundException($"Không tìm thấy lô hàng '{batchNumber}' tương ứng.");

                    if (inventoryItem.Quantity < lot.Quantity)
                    {
                        throw new ConflictException($"Số lượng khả dụng trong lô '{batchNumber}' không đủ để xuất kho.");
                    }
                    if (inventoryItem.ExpiryDate.HasValue && inventoryItem.ExpiryDate.Value <= asOfUtc)
                    {
                        throw new ConflictException($"Lô hàng '{batchNumber}' đã hết hạn sử dụng.");
                    }

                    inventoryItem.Quantity -= lot.Quantity;

                    await inventoryRepository.AddTransactionAsync(CreateTransaction(
                    request.WarehouseId,
                    product.ProductId,
                    userId,
                    InventoryTransactionType.Issue,
                    lot.Quantity,
                    reference,
                    request.Notes,
                    inventoryItem.Id));
                }
                //nếu đơn xuất có tồn thì giải phóng tồn 
                if (activeReservation != null)
                {
                    inventory.ReservedQuantity -= requestedQuantity;
                    activeReservation.Status = InventoryReservationStatus.Fulfilled;
                }

                inventory.QuantityOnHand -= requestedQuantity;
                inventory.LastUpdatedAt = asOfUtc;

                updatedInventories.Add(inventory);
            }
        });

        if (detailIdsByProduct == null)
            await InvalidateInventoryAlertCacheAsync();
        return updatedInventories.Select(MapToDto).ToList();
    }
    public async Task<List<InventoryDto>> AdjustAsync(
        AdjustInventoryRequestDto request,
        Guid userId)
    {
        var reference = NormalizeOrCreateReference(request.Reference);
        var updatedInventories = new List<InventoryBalance>();
        await inventoryRepository.ExecuteInTransactionAsync(async () =>
        {
            foreach (var product in request.Products)
            {
                if (request.WarehouseId == Guid.Empty || product.ProductId == Guid.Empty || request.Notes is null)
                    throw new ValidationException("Kho, sản phẩm và lý do là bắt buộc.");
                await EnsureProductAndWarehouseExistAsync(product.ProductId, request.WarehouseId);
                var inventory = await inventoryRepository.GetByWarehouseAndProductAsync(request.WarehouseId, product.ProductId);
                if (inventory is null)
                {
                    throw new NotFoundException("Không tìm thấy tồn kho cần kiểm kê.");
                }
                var totalDifference = 0;
                foreach (var lotRequest in product.Lots)
                {
                    if (lotRequest.ActualQuantity < 0)
                        throw new ValidationException("Số lượng kiểm kê không được âm.");
                    var lot = await inventoryRepository.GetInventoryItemAsync(inventory.Id, lotRequest.BatchNumber);
                    if (lot is null)
                    { throw new NotFoundException("Lô hàng không tồn tại"); }
                    var quantityDifference = lotRequest.ActualQuantity - lot.Quantity;
                    lot.Quantity = lotRequest.ActualQuantity;

                    if (quantityDifference != 0)
                    {
                        await inventoryRepository.AddTransactionAsync(CreateTransaction(
                            request.WarehouseId,
                            product.ProductId,
                            userId,
                            quantityDifference > 0
                                ? InventoryTransactionType.AdjustmentIncrease
                                : InventoryTransactionType.AdjustmentDecrease,
                            Math.Abs(quantityDifference),
                            reference,
                            request.Notes,
                            lot.Id));
                    }
                    totalDifference += quantityDifference;
                }
                var newQuantityOnHand = inventory.QuantityOnHand + totalDifference;
                if (newQuantityOnHand < inventory.ReservedQuantity)
                {
                    throw new ConflictException("Số lượng kiểm kê không được nhỏ hơn số lượng đang giữ");
                }
                inventory.QuantityOnHand = newQuantityOnHand;
                inventory.LastUpdatedAt = DateTime.UtcNow;
                updatedInventories.Add(inventory);
            }
        });
        await InvalidateInventoryAlertCacheAsync();
        return updatedInventories.Select(MapToDto).ToList();
    }

    public async Task<List<InventoryDto>> GetLowStockAsync(CancellationToken cancellationToken = default)
    {

        var cachedData = await cacheService.GetAsync<List<InventoryDto>>(CacheKeys.Inventory.LowStock, cancellationToken);

        if (cachedData is not null)
        {
            return cachedData;
        }

        var inventories = await inventoryRepository.GetLowStockAsync();
        var inventoryDtos = mapper.Map<List<InventoryDto>>(inventories);
        await cacheService.SetAsync(
            CacheKeys.Inventory.LowStock,
            inventoryDtos,
            CacheTtl.Inventory,
            cancellationToken
          );

        return inventoryDtos;
    }

    public async Task<List<InventoryDto>> GetExcessStockAsync(CancellationToken cancellationToken = default)
    {
        var cachedData = await cacheService.GetAsync<List<InventoryDto>>(CacheKeys.Inventory.ExcessStock, cancellationToken);
        if (cachedData is not null)
        {
            return cachedData;
        }

        var inventories = await inventoryRepository.GetExcessStockAsync();
        var inventoryDtos = mapper.Map<List<InventoryDto>>(inventories);

        await cacheService.SetAsync(
            CacheKeys.Inventory.ExcessStock,
            inventoryDtos,
                       CacheTtl.Inventory,
                       cancellationToken
              );

        return inventoryDtos;
    }
    private async Task ValidateIssueRequest(IssueInventoryRequestDto request,
            Guid userId)
    {
        if (request.WarehouseId == Guid.Empty)
            throw new ValidationException("Kho xuất là bắt buộc.");
        if (userId == Guid.Empty)
            throw new ValidationException("Người thực hiện là bắt buộc.");
        if (request.Products == null || request.Products.Count == 0)
            throw new ValidationException("Phiếu xuất phải có ít nhất một sản phẩm.");
        if (request.Reference?.Trim().Length > 100)
            throw new ValidationException("Mã tham chiếu không được vượt quá 100 ký tự.");
        if (request.Notes?.Trim().Length > 500)
            throw new ValidationException("Ghi chú không được vượt quá 500 ký tự.");
        if (request.Products.Any(product => product == null))
            throw new ValidationException("Sản phẩm trong phiếu xuất không hợp lệ.");
        var duplicateProduct = request.Products
                 .GroupBy(product => product.ProductId)
                 .FirstOrDefault(group => group.Count() > 1);
        if (duplicateProduct != null)
            throw new ValidationException("Mỗi sản phẩm chỉ được xuất hiện một lần trong phiếu xuất.");

        foreach (var product in request.Products)
        {

            if (product.ProductId == Guid.Empty)
                throw new ValidationException("Sản phẩm trong phiếu xuất không hợp lệ.");
            if (product.Lots == null || product.Lots.Count == 0)
                throw new ValidationException("Mỗi sản phẩm phải có ít nhất một lô.");
            if (product.Lots.Any(lot => lot == null))
                throw new ValidationException("Lô trong phiếu xuất không hợp lệ.");
            await EnsureProductAndWarehouseExistAsync(product.ProductId, request.WarehouseId);
            var duplicateLot = product.Lots
              .Where(lot => !string.IsNullOrWhiteSpace(lot.BatchNumber))
                 .GroupBy(lot => lot.BatchNumber.Trim(), StringComparer.OrdinalIgnoreCase)
                 .FirstOrDefault(group => group.Count() > 1);
            if (duplicateLot != null)
                throw new ValidationException("Mỗi lô chỉ được xuất hiện một lần trong 1 sản phẩm.");

            foreach (var lot in product.Lots)
            {
                if (string.IsNullOrWhiteSpace(lot.BatchNumber))
                    throw new ValidationException("Mã lô là bắt buộc.");
                if (lot.BatchNumber.Trim().Length > 100)
                    throw new ValidationException("Mã lô không được vượt quá 100 ký tự.");
                if (lot.Quantity <= 0)
                    throw new ValidationException("Số lượng của lô phải lớn hơn 0.");
            }
        }
    }
    private async Task ValidateTransactionReferenceExistsAsync(Guid warehouseId, InventoryTransactionType type, string? reference)
    {
        if (!string.IsNullOrWhiteSpace(reference))
        {
            var isExists = await inventoryRepository.TransactionReferenceExistsAsync(warehouseId, type, reference);
            if (isExists)
            {
                throw new ConflictException("Yêu cầu đã được thực hiện trước đó");
            }
        }

    }

    private async Task EnsureProductAndWarehouseExistAsync(Guid productId, Guid warehouseId)
    {
        if (!await productRepository.ExistByIdAsync(productId))
            throw new NotFoundException("Sản phẩm không tồn tại.");
        if (!await warehouseRepository.ExistsByIdAsync(warehouseId))
            throw new NotFoundException("Kho hàng không tồn tại.");
    }
    private static void ValidatePagination(int pageSize, int pageNumber)
    {
        if (pageNumber < 1)
            throw new ValidationException("Số trang phải lớn hơn 0.");
        if (pageSize < 1 || pageSize > 100)
            throw new ValidationException("Kích thước trang phải từ 1 đến 100.");
    }

    private static void ValidateOptionalId(Guid? id, string message)
    {
        if (id.HasValue && id.Value == Guid.Empty)
            throw new ValidationException(message);
    }

    private static InventoryBalance CreateInventoryBalance(Guid warehouseId, Guid productId) => new()
    {
        Id = Guid.NewGuid(),
        WarehouseId = warehouseId,
        ProductId = productId,
        QuantityOnHand = 0,
        ReservedQuantity = 0,
        LastUpdatedAt = DateTime.UtcNow
    };

    private static InventoryTransaction CreateTransaction(
        Guid warehouseId,
        Guid productId,
        Guid userId,
        InventoryTransactionType type,
        int quantity,
        string? reference,
        string? notes,
        Guid? inventoryItemId = null) => new()
        {
            Id = Guid.NewGuid(),
            WarehouseId = warehouseId,
            ProductId = productId,
            CreatedByUserId = userId,
            TransactionType = type,
            Quantity = quantity,
            InventoryItemId = inventoryItemId,
            Reference = NormalizeOrCreateReference(reference),
            Notes = notes?.Trim(),
            TransactionDate = DateTime.UtcNow
        };

    private static string NormalizeOrCreateReference(string? reference)
    {
        return string.IsNullOrWhiteSpace(reference)
            ? $"INV-{DateTime.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid():N}"[..31]
            : reference.Trim();
    }

    private static string CreateReservationCode(string? reference)
    {
        return string.IsNullOrWhiteSpace(reference)
            ? $"RSV-{DateTime.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid():N}"[..31].ToUpperInvariant()
            : reference.Trim();
    }

    private static InventoryDto MapToDto(InventoryBalance inventory) => new()
    {
        Id = inventory.Id,
        WarehouseId = inventory.WarehouseId,
        ProductId = inventory.ProductId,
        MinStock = inventory.MinStock,
        MaxStock = inventory.MaxStock,
        QuantityOnHand = inventory.QuantityOnHand,
        ReservedQuantity = inventory.ReservedQuantity,
        AvailableQuantity = inventory.AvailableQuantity,
        LastUpdatedAt = inventory.LastUpdatedAt
    };
    public async Task InvalidateInventoryAlertCacheAsync(
    CancellationToken cancellationToken = default)
    {
        await cacheService.RemoveAsync(
            CacheKeys.Inventory.LowStock,
            cancellationToken);

        await cacheService.RemoveAsync(
            CacheKeys.Inventory.ExcessStock,
            cancellationToken);
    }
    public async Task<InventoryMovementSummaryDto> GetMovementByMonthById(Guid productId, DateTime startDate, DateTime endDate, CancellationToken cancellationToken = default)
    {
        if (productId == Guid.Empty)
            throw new ValidationException("sản phẩm là bắt buộc.");
        if (startDate.Date > endDate.Date)
        {
            throw new ValidationException(
                "Ngày bắt đầu không được sau ngày kết thúc.");
        }
        if (!await productRepository.ExistByIdAsync(productId))
        {
            throw new NotFoundException("Sản phẩm không tồn tại.");
        }
        var inventories = await inventoryRepository.GetMovementSummaryAsync(
            productId,
            startDate,
            endDate,
            cancellationToken);

        return new InventoryMovementSummaryDto
        {
            ProductId = productId,
            FromDate = startDate,
            ToDate = endDate,
            Items = inventories.Select(item => new InventoryMovementByMonthDto
            {
                Year = item.Year,
                Month = item.Month,
                TotalStockIn = item.TotalStockIn,
                TotalStockOut = item.TotalStockOut
            }).ToList()
        };

    }
}
