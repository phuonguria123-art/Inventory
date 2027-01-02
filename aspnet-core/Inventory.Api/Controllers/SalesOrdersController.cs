using System.Security.Claims;
using Inventory.Application.Authorization;
using Inventory.Application.Common.Models;
using Inventory.Application.Inventory.Dto.Issue;
using Inventory.Application.SalesOrders;
using Inventory.Application.SalesOrders.Dto;
using Inventory.Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Inventory.Api.Controllers;

[ApiController]
[Route("api/sales-orders")]
[Authorize(Policy = PermissionCodes.SalesOrderRead)]
public sealed class SalesOrdersController(ISalesOrderService salesOrders) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<PagedResult<SalesOrderSummaryDto>>> GetPageAsync(
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] SalesOrderStatus? status = null,
        [FromQuery] Guid? warehouseId = null)
    {
        return Ok(await salesOrders.GetPageAsync(pageNumber, pageSize, status, warehouseId));
    }

    [HttpGet("{id:guid}", Name = nameof(GetSalesOrderAsync))]
    public async Task<ActionResult<SalesOrderDto>> GetSalesOrderAsync(Guid id)
    {
        return Ok(await salesOrders.GetAsync(id));
    }

    [Authorize(Policy = PermissionCodes.SalesOrderCreate)]
    [HttpPost]
    public async Task<ActionResult<SalesOrderDto>> CreateAsync(SaveSalesOrderRequest request)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return Unauthorized();

        var order = await salesOrders.CreateAsync(request, userId);
        return CreatedAtRoute(nameof(GetSalesOrderAsync), new { id = order.Id }, order);
    }

    [Authorize(Policy = PermissionCodes.SalesOrderUpdate)]
    [HttpPut("{id:guid}")]
    public async Task<IActionResult> UpdateAsync(Guid id, SaveSalesOrderRequest request)
    {
        await salesOrders.UpdateAsync(id, request);
        return NoContent();
    }
    [Authorize(Policy = PermissionCodes.SalesOrderConfirm)]
    [HttpPut("{id:guid}/confirm")]
    public async Task<IActionResult> ConfirmAsync(Guid id)
    {
        var claimValue = User.FindFirstValue(ClaimTypes.NameIdentifier);

        if (!Guid.TryParse(claimValue, out var userId))
            return Unauthorized();
        await salesOrders.ConfirmAsync(id, userId);
        return NoContent();

    }
    [Authorize(Policy = PermissionCodes.SalesOrderCancel)]
    [HttpPut("{id:guid}/cancel")]
    public async Task<IActionResult> CancelAsync(Guid id)
    {
        var claimValue = User.FindFirstValue(ClaimTypes.NameIdentifier);

        if (!Guid.TryParse(claimValue, out var userId))
            return Unauthorized();
        await salesOrders.CancelAsync(id, userId);
        return NoContent();
    }

    [Authorize(Policy = PermissionCodes.InventoryIssue)]
    [Authorize(Policy = PermissionCodes.SalesOrderComplete)]
    [HttpGet("{id:guid}/lines/{detailId:guid}/issue-suggestion")]
    public async Task<ActionResult<IssueLotSuggestionDto>> SuggestIssueLotsAsync(Guid id, Guid detailId)
    {
        return Ok(await salesOrders.SuggestIssueLotsAsync(id, detailId));
    }

    [Authorize(Policy = PermissionCodes.InventoryIssue)]
    [Authorize(Policy = PermissionCodes.SalesOrderComplete)]
    [HttpPost("{id:guid}/complete")]
    public async Task<IActionResult> CompleteAsync(Guid id, CompleteSalesOrderRequest request)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return Unauthorized();

        await salesOrders.CompleteAsync(id, request, userId);
        return NoContent();
    }
}
