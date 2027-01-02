
using Inventory.Infrastructure.Context;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Respawn;
using Respawn.Graph;


namespace Inventory.Api.Tests
{
    //tích hợp Respawn để làm sạch SQL Server trước mỗi relational test.
    public class SqlServerInventoryApiFactory : WebApplicationFactory<Inventory.Api.Program>
    {
        private readonly string _connectionString;
        private Respawner? _respawner;
        //SemaphoreSlim để tránh hai lần reset chạy đồng thời.
        private readonly SemaphoreSlim _resetLock = new(1, 1);

        public SqlServerInventoryApiFactory()
        {
            var configuration = new ConfigurationBuilder()
                .SetBasePath(AppContext.BaseDirectory)
                .AddJsonFile(
                    "appsettings.IntegrationTests.local.json",
                    optional: true)
                .AddEnvironmentVariables()
                .Build();

            _connectionString = configuration
                .GetConnectionString("IntegrationTestDatabase")
                ?? throw new InvalidOperationException(
                    "Integration test database connection is missing.");

            Environment.SetEnvironmentVariable(
                "ConnectionStrings__DBConnection",
                _connectionString);

            Environment.SetEnvironmentVariable(
                "AppSettings__Token",
                "integration-test-signing-key-with-at-least-32-characters");

            Environment.SetEnvironmentVariable(
                "Redis__Configuration",
                "localhost:6379,abortConnect=false");
        }
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((context, config) =>
            {
                config.SetBasePath(AppContext.BaseDirectory);

                config.AddJsonFile(
                    "appsettings.IntegrationTests.local.json",
                    optional: true,
                    reloadOnChange: false);

                config.AddEnvironmentVariables();
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    // Migration chạy sau khi host khởi động. Các test tự tạo tài khoản cần dùng.
                    ["SeedAdmin:Enabled"] = "false"
                });
            });

            builder.ConfigureServices((context, services) =>
            {

                services.RemoveAll<ApplicationDbContext>();
                services.RemoveAll<DbContextOptions<ApplicationDbContext>>();

                services.AddDbContext<ApplicationDbContext>(options =>
                    options.UseSqlServer(_connectionString));

                // Giữ cache trong bộ nhớ cho nhóm test SQL.
                services.RemoveAll<IDistributedCache>();
                services.AddDistributedMemoryCache();
            });
        }
        protected override IHost CreateHost(IHostBuilder builder)
        {
            var host = base.CreateHost(builder);

            using var scope = host.Services.CreateScope();

            var dbContext = scope.ServiceProvider
                .GetRequiredService<ApplicationDbContext>();

            dbContext.Database.Migrate();

            return host;
        }
        //Xóa dữ liệu nghiệp vụ bằng Respawn.
        public async Task ResetDatabaseAsync()
        {
            await _resetLock.WaitAsync();

            try
            {
                // Tạo kết nối SQL Server và mở nó.
                await using var connection = new SqlConnection(_connectionString);
                await connection.OpenAsync();

                _respawner ??= await Respawner.CreateAsync(
                    connection,
                    new RespawnerOptions
                    {
                        DbAdapter = DbAdapter.SqlServer,
                        SchemasToInclude = ["dbo"],
                        //Giữ lại __EFMigrationsHistory. và dữ liệu seed trong Roles, Permissions, RolePermissions.
                        TablesToIgnore =
                        [
                            new Table("__EFMigrationsHistory"),
                            new Table("Roles"),
                            new Table("Permissions"),
                            new Table("RolePermissions")
                        ]
                    });

                await _respawner.ResetAsync(connection);
            }
            finally
            {
                _resetLock.Release();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _resetLock.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}


