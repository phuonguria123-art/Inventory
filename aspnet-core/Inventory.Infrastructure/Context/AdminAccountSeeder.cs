using Inventory.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Inventory.Infrastructure.Context
{
    public static class AdminAccountSeeder
    {
        public static async Task SeedAsync(
            ApplicationDbContext context,
            IConfiguration configuration)
        {
            var enabledText = configuration["SeedAdmin:Enabled"];

            var enabled =
                bool.TryParse(enabledText, out var parsedEnabled) &&
                parsedEnabled;

            if (!enabled)
                return;

            var username = configuration["SeedAdmin:Username"];
            var email = configuration["SeedAdmin:Email"];
            var password = configuration["SeedAdmin:Password"];

            if (string.IsNullOrWhiteSpace(username) ||
                string.IsNullOrWhiteSpace(email) ||
                string.IsNullOrWhiteSpace(password))
            {
                throw new InvalidOperationException(
                    "Cấu hình tài khoản admin chưa đầy đủ.");
            }

            var adminExists = await context.Users.AnyAsync(user =>
                user.Username == username || user.Email == email);

            if (adminExists)
                return;

            var adminRole = await context.Roles.SingleAsync(
                role => role.Name == "Admin");

            var user = new User
            {
                Id = Guid.NewGuid(),
                Username = username,
                Email = email,
                PasswordHash = BCrypt.Net.BCrypt.HashPassword(password)
            };

            user.UserRoles.Add(new UserRole
            {
                UserId = user.Id,
                RoleId = adminRole.Id
            });

            context.Users.Add(user);
            await context.SaveChangesAsync();
        }
    }
}
