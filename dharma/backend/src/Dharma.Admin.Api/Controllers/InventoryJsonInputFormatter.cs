using System.Text.Json;
using Dharma.PoojaSamagri.Domain;
using Microsoft.AspNetCore.Mvc.Formatters;
using Microsoft.Net.Http.Headers;

namespace Dharma.Admin.Api.Controllers;

/// <summary>
/// Reads the bodies of the five inventory changes, and only those (<see cref="CanReadType"/>): every other request keeps the framework's
/// JSON formatter and its answers. It decides from the structure of the document, never from an error text:
/// <list type="bullet">
/// <item>a body that is not JSON, or JSON that is not an object, is an error of <c>body</c>;</item>
/// <item>a field with a value of the wrong JSON kind, or a number that does not fit a decimal, is an error of that field;</item>
/// <item>a missing field, or <c>null</c>, is left absent, so the operation names it if it is required;</item>
/// <item>quantities must be JSON numbers (B8): <c>"5"</c> is refused like <c>"abc"</c>.</item>
/// </list>
/// Errors go to the model state under the request's camelCase field names; <see cref="InventoryBindingErrorsAttribute"/> answers them.
/// </summary>
public sealed class InventoryJsonInputFormatter : InputFormatter
{
    /// <summary>Ample for these requests (a note has at most 500 characters); a larger body is not read.</summary>
    public const int MaxBodyBytes = 64 * 1024;

    public const string BodyField = "body";
    public const string NotJsonMessage = "The request body is not valid JSON.";
    public const string NotObjectMessage = "Send a JSON object with the fields of this request.";
    public const string TooLargeMessage = "The request body is too large.";
    public const string TextMessage = "Enter text, or leave this field out.";

    private enum Kind { Quantity, Text }

    private static readonly Dictionary<Type, (string Name, Kind Kind)[]> Fields = new()
    {
        [typeof(OpeningStockRequest)] = [("unit", Kind.Text), ("quantity", Kind.Quantity), ("lowStockThreshold", Kind.Quantity), ("note", Kind.Text)],
        [typeof(ReceiptRequest)] = [("quantity", Kind.Quantity), ("referenceNumber", Kind.Text), ("note", Kind.Text)],
        [typeof(AdjustmentRequest)] = [("quantityChange", Kind.Quantity), ("reason", Kind.Text), ("note", Kind.Text)],
        [typeof(WriteOffRequest)] = [("type", Kind.Text), ("quantity", Kind.Quantity), ("reason", Kind.Text), ("note", Kind.Text)],
        [typeof(StockCountRequest)] = [("countedQuantity", Kind.Quantity), ("note", Kind.Text)]
    };

    public InventoryJsonInputFormatter()
    {
        // The media types of the framework's JSON formatter, so content negotiation (415 for anything else) is unchanged.
        SupportedMediaTypes.Add(MediaTypeHeaderValue.Parse("application/json"));
        SupportedMediaTypes.Add(MediaTypeHeaderValue.Parse("text/json"));
        SupportedMediaTypes.Add(MediaTypeHeaderValue.Parse("application/*+json"));
    }

    public static IReadOnlyCollection<Type> RequestTypes => Fields.Keys;

    protected override bool CanReadType(Type type) => Fields.ContainsKey(type);

    public override async Task<InputFormatterResult> ReadRequestBodyAsync(InputFormatterContext context)
    {
        var request = context.HttpContext.Request;
        if (request.ContentLength > MaxBodyBytes) return Fail(context, BodyField, TooLargeMessage);

        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, context.HttpContext.RequestAborted)) > 0)
        {
            if (buffer.Length + read > MaxBodyBytes) return Fail(context, BodyField, TooLargeMessage);
            buffer.Write(chunk, 0, read);
        }
        if (buffer.Length == 0)
            return context.TreatEmptyInputAsDefaultValue ? await InputFormatterResult.NoValueAsync() : Fail(context, BodyField, NotObjectMessage);

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(buffer.ToArray());
        }
        catch (JsonException)
        {
            // Raised only by the reader, for syntax: the document is not JSON at all.
            return Fail(context, BodyField, NotJsonMessage);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object) return Fail(context, BodyField, NotObjectMessage);

            var values = new Dictionary<string, object?>(StringComparer.Ordinal);
            var failed = false;
            foreach (var (name, kind) in Fields[context.ModelType])
            {
                // Names are matched ignoring case, as the framework's web defaults do; the last occurrence wins, as there.
                var property = document.RootElement.EnumerateObject().LastOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
                if (property.Value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) { values[name] = null; continue; }
                if (TryRead(property.Value, kind, out var value)) { values[name] = value; continue; }
                context.ModelState.TryAddModelError(name, kind == Kind.Quantity ? InventoryRules.WholeNumberMessage : TextMessage);
                failed = true;
            }
            if (failed) return await InputFormatterResult.FailureAsync();
            return await InputFormatterResult.SuccessAsync(Create(context.ModelType, values));
        }
    }

    private static bool TryRead(JsonElement element, Kind kind, out object? value)
    {
        value = null;
        switch (kind)
        {
            case Kind.Quantity when element.ValueKind == JsonValueKind.Number && element.TryGetDecimal(out var number):
                value = number;
                return true;
            case Kind.Text when element.ValueKind == JsonValueKind.String:
                value = element.GetString();
                return true;
            default:
                return false;
        }
    }

    private static object Create(Type type, Dictionary<string, object?> v)
    {
        decimal? Number(string name) => (decimal?)v[name];
        string? Text(string name) => (string?)v[name];
        return type switch
        {
            _ when type == typeof(OpeningStockRequest) => new OpeningStockRequest(Text("unit"), Number("quantity"), Number("lowStockThreshold"), Text("note")),
            _ when type == typeof(ReceiptRequest) => new ReceiptRequest(Number("quantity"), Text("referenceNumber"), Text("note")),
            _ when type == typeof(AdjustmentRequest) => new AdjustmentRequest(Number("quantityChange"), Text("reason"), Text("note")),
            _ when type == typeof(WriteOffRequest) => new WriteOffRequest(Text("type"), Number("quantity"), Text("reason"), Text("note")),
            _ when type == typeof(StockCountRequest) => new StockCountRequest(Number("countedQuantity"), Text("note")),
            _ => throw new InvalidOperationException($"No inventory request type {type.Name}.")
        };
    }

    private static InputFormatterResult Fail(InputFormatterContext context, string field, string message)
    {
        context.ModelState.TryAddModelError(field, message);
        return InputFormatterResult.Failure();
    }
}
