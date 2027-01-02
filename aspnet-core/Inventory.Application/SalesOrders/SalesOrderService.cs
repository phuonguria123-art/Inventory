using Inventory.Application.Common.Models;
using Inventory.Application.Inventory;
using Inventory.Application.Inventory.Dto.Issue;
using Inventory.Application.Inventory.Dto;
using Inventory.Application.Inventory.Dto.Reservation;
using Inventory.Application.SalesOrders.Dto;
using Inventory.Domain.Entities;
using Inventory.Domain.Enums;
using Inventory.Domain.Exceptions;
using Inventory.Domain.Interfaces;

namespace Inventory.Application.SalesOrders;

public sealed class SalesOrderService(
    ISalesOrderRepository orders,
    IWarehouseRepository warehouses,
    IInventoryService inventoryService,
    IInventoryRepository inventoryRepository,
    IProductRepository products) : ISalesOrderService
{
    private const decimal MaxMoney = 9_999_999_999_999_999.99m;

    public async Task<PagedResult<SalesOrderSummaryDto>> GetPageAsync(
        int pageNumber, int pageSize, SalesOrderStatus? status, Guid? warehouseId)
    {
        if (pageNumber < 1 || pageSize < 1 || pageSize > 100)
            throw new ValidationException("Số trang phải lớn hơn 0 và kích thước trang phải từ 1 đến 100.");
        if (status.HasValue && !Enum.IsDefined(status.Value))
            throw new ValidationException("Trạng thái đơn bán không hợp lệ.");
        if (warehouseId == Guid.Empty)
            throw new ValidationException("Mã kho không hợp lệ.");

        var (items, totalCount) = await orders.GetPageAsync(pageNumber, pageSize, status, warehouseId);
        return new PagedResult<SalesOrderSummaryDto>
        {
            Items = items.Select(order => new SalesOrderSummaryDto
            {
                Id = order.Id,
                Code = order.Code,
                CustomerName = order.CustomerName,
                WarehouseId = order.WarehouseId,
                WarehouseName = order.Warehouse.Name,
                CreatedAt = order.CreatedAt,
                ShippingFee = order.ShippingFee,
                TotalPrice = order.TotalPrice,
                Status = order.Status
            }).ToList(),
            PageNumber = pageNumber,
            PageSize = pageSize,
            TotalCount = totalCount
        };
    }

    public async Task<SalesOrderDto> GetAsync(Guid id)
    {
        var order = await FindOrderAsync(id);
        var lines = order.SalesOrdersDetails
            .OrderBy(line => line.Id)
            .Select(line => new SalesOrderLineDto
            {
                Id = line.Id,
                ProductId = line.ProductId,
                ProductName = line.Product.Name,
                Quantity = line.Quantity,
                UnitPrice = line.UnitPrice,
                Note = line.Note
            })
            .ToList();

        return new SalesOrderDto
        {
            Id = order.Id,
            Code = order.Code,
            CustomerName = order.CustomerName,
            WarehouseId = order.WarehouseId,
            WarehouseName = order.Warehouse.Name,
            CreatedAt = order.CreatedAt,
            CreatedByUserId = order.CreatedByUserId,
            ShippingFee = order.ShippingFee,
            TotalPrice = order.TotalPrice,
            Status = order.Status,
            Lines = lines
        };
    }

    public async Task<SalesOrderDto> CreateAsync(SaveSalesOrderRequest request, Guid userId)
    {
        if (userId == Guid.Empty)
            throw new ValidationException("Người tạo đơn là bắt buộc.");

        var totalPrice = await ValidateAndCalculateTotalAsync(request);
        var id = Guid.NewGuid();
        var order = new SalesOrder
        {
            Id = id,
            Code = $"SO-{id:N}",
            CustomerName = request.CustomerName!.Trim(),
            WarehouseId = request.WarehouseId,
            CreatedAt = DateTime.UtcNow,
            CreatedByUserId = userId,
            ShippingFee = request.ShippingFee,
            TotalPrice = totalPrice,
            Status = SalesOrderStatus.Draft
        };

        UpdateLines(order, request.Lines!);
        await orders.AddAsync(order);
        return await GetAsync(id);
    }

    public async Task UpdateAsync(Guid id, SaveSalesOrderRequest request)
    {
        var order = await FindOrderAsync(id, trackChanges: true);
        if (order.Status != SalesOrderStatus.Draft)
            throw new ConflictException("Chỉ được sửa đơn bán ở trạng thái nháp.");

        var totalPrice = await ValidateAndCalculateTotalAsync(request);
        order.CustomerName = request.CustomerName!.Trim();
        order.WarehouseId = request.WarehouseId;
        order.ShippingFee = request.ShippingFee;
        order.TotalPrice = totalPrice;
        UpdateLines(order, request.Lines!);
        await orders.SaveChangesAsync();
    }
    public async Task ConfirmAsync(Guid id, Guid userId)
    {

        await orders.ExecuteInTransactionAsync(async () =>
        {
            var order = await FindOrderAsync(id, trackChanges: true);
            if (order == null) throw new NotFoundException("Không tìm thấy đơn đặt hàng");
            if (order.Status != SalesOrderStatus.Draft)
                throw new ConflictException("Đơn hàng chỉ được xác nhận khi ở trạng thái nháp.");
            //tạo reservation cho từng dòng đơn => giữ hàng cho từng dòng
            await inventoryService.CreateReservationAsync(new ReserveInventoryRequestDto
            {
                WarehouseId = order.WarehouseId,
                ExpiresAt = null,
                Reference = order.Code,

                Products = order.SalesOrdersDetails.Select(x => new ReserveProductDto
                {
                    ProductId = x.ProductId,
                    Quantity = x.Quantity,
                    SalesOrderDetailId = x.Id,
                }).ToList()

            }, userId);
            order.Status = SalesOrderStatus.Confirmed;
        });

    }
    public async Task CancelAsync(Guid id, Guid userId)
    {
        if (userId == Guid.Empty)
            throw new ValidationException("Người thực hiện là bắt buộc.");

        var releasedReservations = false;
        await orders.ExecuteInTransactionAsync(async () =>
        {
            var order = await FindOrderAsync(id, trackChanges: true);
            if (order.Status == SalesOrderStatus.Completed)
                throw new ConflictException("Không thể hủy đơn hàng đã hoàn thành.");
            if (order.Status == SalesOrderStatus.Cancelled)
                throw new ConflictException("Đơn hàng đã bị hủy trước đó.");
            if (order.Status == SalesOrderStatus.Confirmed)
            {
                var releasedAt = DateTime.UtcNow;
                foreach (var detail in order.SalesOrdersDetails)
                {
                    var reservation = await inventoryRepository.GetActiveReservationBySaleOrderDetailIdAsync(detail.Id, order.Code)
                        ?? throw new ConflictException("Không tìm thấy lượt giữ hàng đang hoạt động của dòng đơn bán.");

                    if (reservation.Inventory.WarehouseId != order.WarehouseId ||
                        reservation.Inventory.ProductId != detail.ProductId ||
                        reservation.Quantity != detail.Quantity)
                    {
                        throw new ConflictException("Dữ liệu giữ hàng không khớp với dòng đơn bán.");
                    }

                    reservation.Release(releasedAt);
                    releasedReservations = true;
                }
            }
            order.Status = SalesOrderStatus.Cancelled;
        });

        if (releasedReservations)
            await inventoryService.InvalidateInventoryAlertCacheAsync();
    }
    public async Task<IssueLotSuggestionDto> SuggestIssueLotsAsync(Guid id, Guid detailId)
    {
        var order = await FindOrderAsync(id);
        EnsureConfirmed(order);
        var detail = order.SalesOrdersDetails.SingleOrDefault(line => line.Id == detailId)
            ?? throw new NotFoundException("Không tìm thấy dòng sản phẩm trong đơn bán.");
        var reservation = await inventoryRepository.GetActiveReservationBySaleOrderDetailIdAsync(detail.Id, order.Code);
        var asOfUtc = DateTime.UtcNow;
        if (reservation == null || reservation.Inventory.WarehouseId != order.WarehouseId ||
            reservation.Inventory.ProductId != detail.ProductId || reservation.Quantity != detail.Quantity ||
            reservation.Inventory.ReservedQuantity < reservation.Quantity || reservation.ExpiresAt <= asOfUtc)
        {
            throw new ConflictException("Lượt giữ hàng của dòng đơn bán không còn hợp lệ.");
        }

        var lots = await inventoryRepository.GetListItemAsync(order.WarehouseId, detail.ProductId);
        var eligibleQuantity = lots.Where(lot => lot.Quantity > 0 &&
            (!lot.ExpiryDate.HasValue || lot.ExpiryDate.Value > asOfUtc)).Sum(lot => lot.Quantity);
        var reservedForOthers = reservation.Inventory.ReservedQuantity - reservation.Quantity;
        var quantityToAllocate = Math.Min(detail.Quantity, Math.Max(0, eligibleQuantity - reservedForOthers));
        if (quantityToAllocate == 0)
            return new IssueLotSuggestionDto([], detail.Quantity);

        var (allocations, shortage) = FefoLotAllocator.Allocate(lots, quantityToAllocate, asOfUtc);
        return new IssueLotSuggestionDto(allocations, detail.Quantity - quantityToAllocate + shortage);
    }

    public async Task CompleteAsync(Guid id, CompleteSalesOrderRequest request, Guid userId)
    {

        if (request == null || request.Lines == null || request.Lines.Count == 0 || request.Lines.Any(line => line == null))
            throw new ValidationException("Phiếu xuất phải có các dòng của đơn bán.");
        //so sánh danh sách trước khi và sau khi lọc trùng => nếu khác nhau là đang gửi trùng dòng đơn bán(1 sp chỉ có 1 dòng) 
        if (request.Lines.Select(line => line.SalesOrderDetailId).Distinct().Count() != request.Lines.Count)
            throw new ValidationException("Dòng đơn bán bị trùng trong phiếu xuất.");

        await orders.ExecuteInTransactionAsync(async () =>
        {
            
            var order = await FindOrderAsync(id, trackChanges: true);
            EnsureConfirmed(order);
            //đơn bán có bao nhiêu dòng thì phải xuất bấy nhiêu dòng
            if (request.Lines.Count != order.SalesOrdersDetails.Count)
                throw new ValidationException("Phải xuất đủ tất cả các dòng của đơn bán.");

            var requestedLines = request.Lines.ToDictionary(line => line.SalesOrderDetailId);
            var productsToIssue = new List<IssueProductDto>();
            var detailIdsByProduct = new Dictionary<Guid, Guid>();
            foreach (var detail in order.SalesOrdersDetails)
            {
                //tra cứu danh sách dạng (key,value) nếu có bất kỳ dòng xuất nào có sản phẩm không tồn tại trong đơn bán thì báo lỗi
                if (!requestedLines.TryGetValue(detail.Id, out var line))
                    throw new ValidationException("Dòng xuất không thuộc đơn bán.");
                var lots = line.Lots;
                if (lots == null || lots.Count == 0 || lots.Any(lot => lot == null || lot.Quantity <= 0) ||
                    lots.Sum(lot => (long)lot.Quantity) != detail.Quantity)
                {
                    throw new ValidationException($"Tổng số lượng xuất của sản phẩm '{detail.Product.Name}' phải bằng {detail.Quantity}.");
                }

                productsToIssue.Add(new IssueProductDto { ProductId = detail.ProductId, Lots = lots });
                detailIdsByProduct.Add(detail.ProductId, detail.Id);
            }
            //gọi service xuất kho chứa danh sách dòng xuất hợp lệ
            await inventoryService.IssueSalesOrderAsync(new IssueInventoryRequestDto
            {
                WarehouseId = order.WarehouseId,
                Reference = order.Code,
                Notes = request.Notes,
                Products = productsToIssue
            }, detailIdsByProduct, userId);

            order.Status = SalesOrderStatus.Completed;
        });

        await inventoryService.InvalidateInventoryAlertCacheAsync();
    }

    private static void EnsureConfirmed(SalesOrder order)
    {
        if (order.Status != SalesOrderStatus.Confirmed)
            throw new ConflictException("Chỉ được xuất hàng cho đơn bán đã xác nhận.");
    }

    private async Task ValidateInventory(SalesOrder order, SalesOrderDetail detail)
    {

        var inventories = await inventoryService.GetByWarehouseAndProductAsync(order.WarehouseId, detail.ProductId);
        var lots = await inventoryService.GetLotsById(order.WarehouseId, detail.ProductId);
        var quantityAvalid = lots.Where(x => x.ExpiryDate > DateTime.UtcNow || x.ExpiryDate == null).Sum(x => x.Quantity) - inventories.ReservedQuantity;
        if (quantityAvalid < detail.Quantity)
        {
            throw new ValidationException("Số lượng tồn hiện tại không đủ . Hiện tại ch còn thiếu" + (detail.Quantity - quantityAvalid));
        }
    }
    private async Task<SalesOrder> FindOrderAsync(Guid id, bool trackChanges = false)
    {
        return await orders.GetAsync(id, trackChanges)
            ?? throw new NotFoundException("Không tìm thấy đơn bán.");
    }

    private async Task<decimal> ValidateAndCalculateTotalAsync(SaveSalesOrderRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.CustomerName))
            throw new ValidationException("Tên khách hàng là bắt buộc.");
        if (request.WarehouseId == Guid.Empty)
            throw new ValidationException("Kho xuất là bắt buộc.");
        var lines = request.Lines;
        if (lines == null || lines.Count == 0)
            throw new ValidationException("Đơn bán phải có ít nhất một sản phẩm.");

        ValidateMoney(request.ShippingFee, "Phí vận chuyển");
        var totalPrice = request.ShippingFee;
        var productIds = new HashSet<Guid>();
        foreach (var line in lines)
        {
            if (line == null || line.ProductId == Guid.Empty)
                throw new ValidationException("Sản phẩm của dòng đơn không hợp lệ.");
            if (!productIds.Add(line.ProductId))
                throw new ValidationException("Mỗi sản phẩm chỉ được xuất hiện một lần trong đơn bán.");
            if (line.Quantity <= 0)
                throw new ValidationException("Số lượng bán phải lớn hơn 0.");

            ValidateMoney(line.UnitPrice, "Đơn giá");
            totalPrice += line.Quantity * line.UnitPrice;
            if (totalPrice > MaxMoney)
                throw new ValidationException("Tổng tiền đơn bán vượt giới hạn lưu trữ.");
        }

        if (!await warehouses.ExistsByIdAsync(request.WarehouseId))
            throw new NotFoundException("Không tìm thấy kho xuất.");
        var missingProducts = await products.NotExits(productIds.ToList());
        if (missingProducts.Count > 0)
            throw new NotFoundException($"Không tìm thấy sản phẩm '{missingProducts[0]}'.");

        return totalPrice;
    }

    private static void ValidateMoney(decimal value, string field)
    {
        if (value < 0 || value > MaxMoney || decimal.Round(value, 2) != value)
            throw new ValidationException($"{field} phải không âm, trong giới hạn lưu trữ và có tối đa hai chữ số thập phân.");
    }

    private static void UpdateLines(SalesOrder order, IReadOnlyCollection<SaveSalesOrderLineRequest> requestedLines)
    {
        //requestedLines: danh sách sản phẩm update và order là đơn hàng đã tạo nháp
        //chuyển kiểu requestedProductIds thành Hashset(tập hợp phần tử không trùng )
        var requestedProductIds = requestedLines.Select(line => line.ProductId).ToHashSet();
        //lặp vào từng chi tiết đơn hàng(sale order) để  kiểm tra từng sản phẩm update có đúng sp đã tạo đơn trước đó k, nếu sp lạ thì loại bỏ 
        foreach (var detail in order.SalesOrdersDetails.Where(line => !requestedProductIds.Contains(line.ProductId)).ToList())
            order.SalesOrdersDetails.Remove(detail);
        //chuyển kiểu existingLines thành Dictionary(mảng chi tiết chưa <key,value> = <productId, saleOrderDetail> dễ dàng truy suất chi tiết đơn(value) theo productId(key)
        var existingLines = order.SalesOrdersDetails.ToDictionary(detail => detail.ProductId);
        //lặp qua list sản phẩm update => kiểm tra nếu sản phẩm nào chưa có trong đơn thì thêm vào(thêm dòng mã đơn và productid) . Sau đó cập nhật data mới(số lượng, giá,note)
        foreach (var requestedLine in requestedLines)
        {
            if (!existingLines.TryGetValue(requestedLine.ProductId, out var detail))
            {
                detail = new SalesOrderDetail { SalesOrderId = order.Id, ProductId = requestedLine.ProductId };
                order.SalesOrdersDetails.Add(detail);
            }

            detail.Quantity = requestedLine.Quantity;
            detail.UnitPrice = requestedLine.UnitPrice;
            detail.Note = requestedLine.Note?.Trim();
        }
    }
}
