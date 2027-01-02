using Inventory.Application.Inventory.Dto;
using Inventory.Application.Products.DTOs;
using Inventory.Domain.Entities;
using Inventory.Domain.Exceptions;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Inventory.Application.Inventory
{
    //nhận danh sách lô, số lượng cần xuất và thời điểm dùng để xét hạn. Nó chọn các lô đủ điều kiện, sắp xếp theo hạn dùng và trả về đề xuất,
    //ví dụ lô A lấy 5, lô B lấy 7.
    public static class FefoLotAllocator
    {
        public static (List<FefoLotDto> Allocations, int ShortageQuantity ) Allocate(List<InventoryItem> lots, int requestedQuantity, DateTime asOfUtc)
        {
            if(requestedQuantity <= 0)
            {
                throw new ValidationException("Số lượng cần xuất phải lớn hơn 0");
            }
            //bỏ lô hết hàng và lô hết hạn, xếp lô không có hạn dùng xuống cuối, và ưu tiên lô nhập trước khi cùng hạn. Cho phép lô không có hạn dùng cũng khớp với IssueAsync hiện tại.
            var eligibleLots = lots.Where(lot => lot.Quantity > 0 &&
                                                (!lot.ExpiryDate.HasValue || lot.ExpiryDate.Value > asOfUtc))
                                            .OrderBy(lot => !lot.ExpiryDate.HasValue)
                                            .ThenBy(lot => lot.ExpiryDate)
                                            .ThenBy(lot => lot.DateReceived)
                                            .ThenBy(lot => lot.Id);

            var result = new List<FefoLotDto>();
            var remaining = requestedQuantity;
            foreach (var lot in eligibleLots)
            {
                if (remaining == 0) break;
                var take = Math.Min(lot.Quantity, remaining);
                result.Add(new FefoLotDto
                {
                    Id = lot.Id,
                    InventoryId = lot.InventoryId,
                    Quantity = take,
                    BatchNumber = lot.BatchNumber,
                    ExpiryDate = lot.ExpiryDate,
                });
                remaining -= take;
            }
            return (result, remaining);

        }

    }

}
