using Inventory.Domain.Entities;
using Inventory.Domain.Exceptions;
using Inventory.Domain.Interfaces;
using Inventory.Infrastructure.Context;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Inventory.Infrastructure.Repositories
{
    public class IdempotencyRepository : IIdempotencyRepository
    {
        readonly ApplicationDbContext _context;
        public IdempotencyRepository(ApplicationDbContext context)
        {
            _context = context;
        }
        public async Task<IdempotencyRecord?> GetAsync(string key, string operation)
        {
            return await _context.IdempotencyRecords
                .AsNoTracking()
                .FirstOrDefaultAsync(record =>
                    record.Key == key &&
                    record.Operation == operation);
        }

        public async Task CreateAsync(IdempotencyRecord idempotencyRecord)
        {
            _context.IdempotencyRecords.Add(idempotencyRecord);
            await _context.SaveChangesAsync();
        }
    }
}
