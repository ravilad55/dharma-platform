using Dharma.PoojaSamagri.Application;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Dharma.Admin.Api.Controllers;

/// <summary>
/// Body of <c>POST {scope}/inventory/{productId}/opening-stock</c> (doc 28 §10.3). Quantities are JSON numbers; they arrive as decimals so
/// that a fraction is refused by the operation instead of being rounded or answered by the framework.
/// </summary>
public sealed record OpeningStockRequest(string? Unit, decimal? Quantity, decimal? LowStockThreshold, string? Note)
{
    internal OpeningStockInput ToInput() => new(Unit, Quantity, LowStockThreshold, Note);
}

/// <summary>Body of <c>POST {scope}/inventory/{productId}/receipts</c>. Batch data (<c>lot</c>) come with step 7.</summary>
public sealed record ReceiptRequest(decimal? Quantity, string? ReferenceNumber, string? Note)
{
    internal StockReceiptInput ToInput() => new(Quantity, ReferenceNumber, Note);
}

/// <summary>Body of <c>POST {scope}/inventory/{productId}/adjustments</c>. <c>lotId</c> and <c>acceptShortage</c> come with steps 7 and 9.</summary>
public sealed record AdjustmentRequest(decimal? QuantityChange, string? Reason, string? Note)
{
    internal StockAdjustmentInput ToInput() => new(QuantityChange, Reason, Note);
}

/// <summary>Body of <c>POST {scope}/inventory/{productId}/write-offs</c>. <c>type</c> is <c>damage</c> or <c>wastage</c>.</summary>
public sealed record WriteOffRequest(string? Type, decimal? Quantity, string? Reason, string? Note)
{
    internal StockWriteOffInput ToInput() => new(Type, Quantity, Reason, Note);
}

/// <summary>Body of <c>POST {scope}/inventory/{productId}/stock-count</c>. The system's quantity is never sent: it is read under the lock.</summary>
public sealed record StockCountRequest(decimal? CountedQuantity, string? Note)
{
    internal StockCountInput ToInput() => new(CountedQuantity, Note);
}

/// <summary>
/// What the administrators' and the owners' inventory controllers share: headers, answers and errors. Both only translate HTTP; the
/// operations and <see cref="IInventoryQueryService"/> decide everything, including access, which is checked (and for a write, audited)
/// there and not here.
/// </summary>
internal static class InventoryEndpoint
{
    public const string IdempotencyKeyHeader = "Idempotency-Key";
    public const string ProblemTitle = "Inventory request could not be completed";

    /// <summary>The catalog's ProblemDetails (<c>code</c>, <c>traceId</c>, field <c>errors</c>), with the inventory's own title.</summary>
    public static ObjectResult InventoryProblem(this ControllerBase controller, CatalogAdminException exception) =>
        controller.CatalogProblem(exception, ProblemTitle);

    /// <summary>200 with the result and the version it produced as the ETag. A repeated request gets the same status and body.</summary>
    public static async Task<IActionResult> ChangeAsync<T>(ControllerBase controller, Func<Task<T>> operation, Func<T, string> version) where T : notnull
    {
        try
        {
            var result = await operation();
            return controller.OkWithVersion(result, version(result));
        }
        catch (CatalogAdminException exception) { return controller.InventoryProblem(exception); }
    }

    public static async Task<IActionResult> GetAsync(ControllerBase controller, Func<Task<InventoryItemDto>> query)
    {
        try
        {
            var item = await query();
            // A product without opening stock has no version yet, so nothing to send in If-Match.
            return item.Version is { } version ? controller.OkWithVersion(item, version) : controller.Ok(item);
        }
        catch (CatalogAdminException exception) { return controller.InventoryProblem(exception); }
    }

    public static async Task<IActionResult> ListAsync<T>(ControllerBase controller, Func<Task<T>> query) where T : notnull
    {
        try { return controller.Ok(await query()); }
        catch (CatalogAdminException exception) { return controller.InventoryProblem(exception); }
    }
}

/// <summary>
/// Answers a request that could not be bound with the inventory codes instead of ASP.NET's general 400 without a code (doc 28 §10.3, B8):
/// <c>400 inventory_invalid</c> for a body, <c>400 inventory_query_invalid</c> for a query, with the fields named. Bodies are read by
/// <see cref="InventoryJsonInputFormatter"/>, which already names the field (or <c>body</c>) and writes its own message; a query value the
/// framework cannot convert is named by its parameter, without the framework's text. Runs before <c>[ApiController]</c>'s own check, on the
/// two inventory controllers only. Nothing reaches the operation, so nothing is audited.
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class InventoryBindingErrorsAttribute : Attribute, IActionFilter, IOrderedFilter
{
    public const string WrongFormatMessage = "This value has the wrong format.";

    /// <summary>Before ModelStateInvalidFilter, which has the order -2000.</summary>
    public int Order => -3000;

    public void OnActionExecuting(ActionExecutingContext context)
    {
        if (context.ModelState.IsValid || context.Controller is not ControllerBase controller) return;
        var hasBody = context.ActionDescriptor.Parameters.Any(parameter => parameter.BindingInfo?.BindingSource == BindingSource.Body);

        var errors = context.ModelState
            .Where(entry => entry.Value?.Errors.Count > 0)
            .ToDictionary(
                entry => entry.Key,
                entry => hasBody
                    ? entry.Value!.Errors.Select(error => string.IsNullOrEmpty(error.ErrorMessage) ? WrongFormatMessage : error.ErrorMessage).ToArray()
                    : [WrongFormatMessage],
                StringComparer.Ordinal);

        var code = hasBody ? "inventory_invalid" : InventoryMovementQuery.InvalidCode;
        context.Result = controller.InventoryProblem(new CatalogAdminException(code, 400, "Some fields are invalid.", errors: errors));
    }

    public void OnActionExecuted(ActionExecutedContext context)
    {
    }
}
