using Inventory.Application.Products.DTOs;
using Inventory.Application.Products.Services;
using Inventory.Application.PurchaseOrders;
using Inventory.Application.Users.DTOs;
using Inventory.Domain.Entities;
using Inventory.Infrastructure.Context;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Xunit;

namespace Inventory.Api.Tests;

public sealed class AuthFlowTests : IClassFixture<InventoryApiFactory>
{
    private readonly HttpClient _client;
    private readonly InventoryApiFactory _factory;

    public AuthFlowTests(InventoryApiFactory factory)
    {
        _client = factory.CreateClient();
        _factory = factory;
    }

    [Fact]
    public async Task Register_Login_And_Get_Profile_Should_Succeed()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var username = $"staff-{suffix}";
        var password = "StrongPassword!123";
        //??ng ký 
        var registerResponse = await _client.PostAsJsonAsync("/api/auth/register", new
        {
            Email = $"{suffix}@example.com",
            Username = username,
            Password = password
        });
        Assert.Equal(HttpStatusCode.Created, registerResponse.StatusCode);
        //??ng nh?p
        var loginResponse = await _client.PostAsJsonAsync("/api/auth/login", new
        {
            Username = username,
            Password = password
        });
        Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);
        //gán token vào header
        var token = await loginResponse.Content.ReadFromJsonAsync<TokenResponseDto>();
        Assert.False(string.IsNullOrWhiteSpace(token?.AccessToken));
        Assert.False(string.IsNullOrWhiteSpace(token?.RefreshToken));

        _client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", token!.AccessToken);
        var profileResponse = await _client.GetAsync("/api/auth/profile");

        Assert.Equal(HttpStatusCode.OK, profileResponse.StatusCode);
    }

    [Fact]
    public async Task Register_With_Duplicate_Email_Should_Return_Conflict()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var email = $"duplicate-{suffix}@example.com";

        var firstResponse = await _client.PostAsJsonAsync("/api/auth/register", new
        {
            Email = email,
            Username = $"first-{suffix}",
            Password = "StrongPassword!123"
        });
        Assert.Equal(HttpStatusCode.Created, firstResponse.StatusCode);

        var duplicateResponse = await _client.PostAsJsonAsync("/api/auth/register", new
        {
            Email = email.ToUpperInvariant(),
            Username = $"second-{suffix}",
            Password = "StrongPassword!123"
        });

        Assert.Equal(HttpStatusCode.Conflict, duplicateResponse.StatusCode);
    }
    //Không có token => 401
    [Fact]
    public async Task Create_Product_Without_Token_Should_Return_Unauthorized()
    {
        var suffix = Guid.NewGuid().ToString("N");

        var response = await _client.PostAsJsonAsync(
            "/api/products",
            new
            {
                Name = $"Product {suffix}",
                Code = $"P-{suffix}",
                UnitPrice = 3000m
            });

        Assert.Equal(
            HttpStatusCode.Unauthorized,
            response.StatusCode);
    }
    //Có token nhưng thiếu quyền => 403
    [Fact]
    public async Task Create_Product_With_Staff_Token_Should_Return_Forbidden()
    {

        var suffix = Guid.NewGuid().ToString("N");
        var username = $"staff-{suffix}";
        var password = "StrongPassword!123";
        var registerResponse = await _client.PostAsJsonAsync("/api/auth/register", new
        {
            Email = $"{suffix}@example.com",
            Username = username,
            Password = password
        });
        Assert.Equal(HttpStatusCode.Created, registerResponse.StatusCode);
        var loginResponse = await _client.PostAsJsonAsync("/api/auth/login", new
        {
            Username = username,
            Password = password
        });
        Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);
        var token = await loginResponse.Content.ReadFromJsonAsync<TokenResponseDto>();
        Assert.False(string.IsNullOrWhiteSpace(token?.AccessToken));
        Assert.False(string.IsNullOrWhiteSpace(token?.RefreshToken));
        _client.DefaultRequestHeaders.Authorization =
                 new AuthenticationHeaderValue("Bearer", token!.AccessToken);
        var createProductResponse = await _client.PostAsJsonAsync(
               "/api/products",
               new
               {
                   Name = $"Product {suffix}",
                   Code = $"P-{suffix}",
                   UnitPrice = 3000m
               });

        Assert.Equal(
            HttpStatusCode.Forbidden,
            createProductResponse.StatusCode);
    }
    //Có đúng permission => thành công
    [Fact]
    public async Task Create_Product_With_Manager_Token_Should_Return_Created()
    {

        var suffix = Guid.NewGuid().ToString("N");
        var username = $"manager-{suffix}";
        var password = "StrongPassword!123";
        var registerResponse = await _client.PostAsJsonAsync("/api/auth/register", new
        {
            Email = $"{suffix}@example.com",
            Username = username,
            Password = password
        });
        Assert.Equal(HttpStatusCode.Created, registerResponse.StatusCode);
        using var scope = _factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var user = context.Users.FirstOrDefault(x => x.Email == $"{suffix}@example.com");
        Assert.NotNull(user);
        var managerRole = context.Roles.FirstOrDefault(x => x.Name == "Manager");
        Assert.NotNull(managerRole);

        context.UserRoles.Add(new UserRole
        {
            UserId = user.Id,
            RoleId = managerRole.Id
        });

        await context.SaveChangesAsync();
        var loginResponse = await _client.PostAsJsonAsync("/api/auth/login", new
        {
            Username = username,
            Password = password
        });
        Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);
        var token = await loginResponse.Content.ReadFromJsonAsync<TokenResponseDto>();
        Assert.False(string.IsNullOrWhiteSpace(token?.AccessToken));
        Assert.False(string.IsNullOrWhiteSpace(token?.RefreshToken));
        _client.DefaultRequestHeaders.Authorization =
                 new AuthenticationHeaderValue("Bearer", token!.AccessToken);
        var createProductResponse = await _client.PostAsJsonAsync(
               "/api/products",
               new
               {
                   Name = $"Product {suffix}",
                   Code = $"P-{suffix}",
                   UnitPrice = 3000m
               });
        Assert.Equal(HttpStatusCode.Created, createProductResponse.StatusCode);
        var createdProduct =
            await createProductResponse.Content
                .ReadFromJsonAsync<ProductDto>();

        Assert.NotNull(createdProduct);
        Assert.Equal($"P-{suffix}", createdProduct.Code);
        Assert.Equal(
            HttpStatusCode.Created,
            createProductResponse.StatusCode);
    }
}
