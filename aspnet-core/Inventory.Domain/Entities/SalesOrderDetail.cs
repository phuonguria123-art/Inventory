using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Inventory.Domain.Entities
{
    public class SalesOrderDetail
    {
        public Guid Id { get; set; }
        public required Guid SalesOrderId { get; set; }
        public required Guid ProductId { get; set; }
        public int Quantity { get; set; }
        public decimal UnitPrice { get; set; }
        public string? Note { get; set; }
        public Product Product { get; set; } = null!;
        public SalesOrder SalesOrder { get; set; } = null!;
        public InventoryReservation? InventoryReservation { get; set; }
    }
}
