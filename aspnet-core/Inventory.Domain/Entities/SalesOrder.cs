using Inventory.Domain.Enums;
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Inventory.Domain.Entities
{
    public class SalesOrder
    {
        public Guid  Id { get; set; }
        public required string Code { get; set; }
        public required string CustomerName { get; set; }
        public required Guid WarehouseId { get; set; }
        public DateTime CreatedAt { get; set; }
        public Guid CreatedByUserId { get; set; }
        public decimal ShippingFee { get; set; }
        public decimal TotalPrice { get; set; }
        public SalesOrderStatus Status { get; set; } = SalesOrderStatus.Draft;
        [Timestamp]
        public byte[] RowVersion { get; set; } = [];
        public Warehouse Warehouse { get; set; } = null!;
        public User User { get; set; } = null!;
        public virtual ICollection<SalesOrderDetail> SalesOrdersDetails { get; set; } = new List<SalesOrderDetail>();
    }
}
