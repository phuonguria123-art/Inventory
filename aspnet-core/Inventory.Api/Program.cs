using HealthChecks.UI.Client;
using Inventory.Api.Authorization;
using Inventory.Api.ExceptionHandlers;
using Inventory.Application;
using Inventory.Application.Inventory.Reservation;
using Inventory.Application.Mappings;
using Inventory.Application.Users;
using Inventory.Domain.Interfaces;
using Inventory.Infrastructure;
using Inventory.Infrastructure.Context;
using Inventory.Infrastructure.Repositories;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using System.Text;

namespace Inventory.Api
{
    public class Program
    {
        public static async Task Main(string[] args)
        {
            var builder = WebApplication.CreateBuilder(args);
            const string frontendCorsPolicy = "Frontend";
            var jwtToken = builder.Configuration["AppSettings:Token"];
            if (string.IsNullOrWhiteSpace(jwtToken) || jwtToken.Length < 32)
                throw new InvalidOperationException(
                    "JWT signing key is missing or too short. Set AppSettings__Token or use .NET User Secrets.");

            builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                            .AddJwtBearer(options =>
                            {
                                options.TokenValidationParameters = new TokenValidationParameters
                                {
                                    ValidateIssuer = true,
                                    ValidIssuer = builder.Configuration["AppSettings:Issuer"],
                                    ValidateAudience = true,
                                    ValidAudience = builder.Configuration["AppSettings:Audience"],
                                    ValidateLifetime = true,
                                    ClockSkew = TimeSpan.FromSeconds(30),
                                    IssuerSigningKey = new SymmetricSecurityKey(
                                        Encoding.UTF8.GetBytes(jwtToken)),
                                    ValidateIssuerSigningKey = true
                                };
                            });
            builder.Services.AddPermissionAuthorization();

            var allowedOrigins = builder.Configuration
                .GetSection("Cors:AllowedOrigins")
                .Get<string[]>() ?? [];

            builder.Services.AddCors(options =>
            {
                options.AddPolicy(frontendCorsPolicy, policy =>
                {
                    policy
                        .WithOrigins(allowedOrigins)
                        .AllowAnyHeader()
                        .AllowAnyMethod();
                });
            });
            builder.Services.AddOptions<ReservationExpirationOptions>()
                            .Bind(builder.Configuration.GetSection(ReservationExpirationOptions.SectionName))
                            .Validate(options => options.CheckIntervalMinutes > 0, "CheckIntervalMinutes phải lớn hơn 0.")
                            .Validate(options => options.BatchSize > 0, "BatchSize phải lớn hơn 0.")
                            .ValidateOnStart();

            builder.Services.AddScoped<IReservationExpirationService, ReservationExpirationService>();
            // Ứng dụng khởi động → framework tạo worker và gọi ExecuteAsync.Worker chạy song song với Web API.
            builder.Services.AddHostedService<
                ReservationExpirationWorker>();
            builder.Services.AddScoped<IRoleRepository, RoleRepository>();
            builder.Services.AddScoped<IUserRoleRepository, UserRoleRepository>();
            // Cách hiểu chính xác hơn là: Đăng ký UserService để DI cung cấp nó thông qua interface IUserService, với lifetime là Scoped.
            builder.Services.AddScoped<IUserService, UserService>();

            builder.Services.AddAutoMapper(cfg =>
            {
                cfg.AddProfile<MappingProfile>();
            });

            builder.Services.AddControllers();
            builder.Services.AddEndpointsApiExplorer();
            builder.Services.AddProblemDetails();
            builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
            builder.Services.AddSwaggerGen(options =>
            {
                options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
                {
                    Name = "Authorization",
                    Type = SecuritySchemeType.Http,
                    Scheme = "bearer",
                    BearerFormat = "JWT",
                    In = ParameterLocation.Header,
                    Description = "Nhập access token JWT"
                });
                options.AddSecurityRequirement(new OpenApiSecurityRequirement
                {
                    {
                        new OpenApiSecurityScheme
                        {
                            Reference = new OpenApiReference
                            {
                                Type = ReferenceType.SecurityScheme,
                                Id = "Bearer"
                            }
                        },
                        Array.Empty<string>()
                    }
                });
            });

            builder.Services.AddInfrastructure(builder.Configuration);
            builder.Services.AddApplication();

            var app = builder.Build();
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var context = scope.ServiceProvider
                    .GetRequiredService<ApplicationDbContext>();

                await AdminAccountSeeder.SeedAsync(
                    context,
                    app.Configuration);
            }

            if (app.Environment.IsDevelopment())
            {
                app.UseSwagger();
                app.UseSwaggerUI();
            }
            app.MapHealthChecks("/health", new HealthCheckOptions
            {
                ResponseWriter = UIResponseWriter.WriteHealthCheckUIResponse
            });
            //tiến trình API còn chạy.
            app.MapHealthChecks("/health/live", new HealthCheckOptions
            {
                Predicate = _ => false
            });
            //API và các dependency đã sẵn sàng.
            app.MapHealthChecks("/health/ready", new HealthCheckOptions
            {
                Predicate = check => check.Tags.Contains("ready")
            });
            //map exception sang JSON
            app.UseExceptionHandler();

            app.UseHttpsRedirection();
            app.UseCors(frontendCorsPolicy);
            app.UseAuthentication();
            app.UseAuthorization();

            app.MapControllers();

            app.Run();
        }
    }
}
