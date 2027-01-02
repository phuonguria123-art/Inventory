using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Inventory.Domain.Enums
{
    public enum SalesOrderStatus
    {
        Draft = 0,
        Confirmed = 1,
        Completed = 2,
        Cancelled = 3
    }
}
