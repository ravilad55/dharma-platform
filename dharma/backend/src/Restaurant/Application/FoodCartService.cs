using Dharma.Restaurant.Domain;

namespace Dharma.Restaurant.Application;

/// <inheritdoc cref="IFoodCartService"/>
/// <remarks>
/// A change has two steps. First the outlet and the dish are read as of one moment; then the cart is locked and changed. The menu can change in between, but
/// that harms nothing: a cart decides nothing, and every look at it checks each line again. An order must lock what it relies on (doc 32 §6).
/// </remarks>
internal sealed class FoodCartService(IFoodCartTransactions transactions, TimeProvider clock) : IFoodCartService
{
    private static readonly FoodCartView Nothing = new(0, FoodCartStatus.Empty, FoodMoney.Currency, null, [], 0, 0, false, null);

    public Task<FoodCartView> GetAsync(Guid customerId, CancellationToken cancellationToken) => transactions.ReadAsync(async (unit, ct) =>
    {
        if (await unit.Store.FindAsync(customerId, ct) is not { } cart) return Nothing;
        if (cart.OutletId is not { } outletId) return Nothing with { Version = cart.Version };
        var now = clock.GetUtcNow();
        var outlet = await FindListedAsync(unit, outletId, now, ct);
        var lines = new List<FoodCartLine>(cart.Lines.Count);
        var dishes = outlet is null ? [] : await DishesAsync(unit, outletId, cart.Lines.Select(line => line.ItemId), ct);
        foreach (var line in cart.Lines) lines.Add(View(line, DishSelection.OfVariant(dishes.GetValueOrDefault(line.ItemId), line.VariantId, line.AddOnIds)));
        var expired = FoodCartLimits.IsExpired(cart.LastActivityAt, now);
        return new FoodCartView(cart.Version, expired ? FoodCartStatus.Expired : FoodCartStatus.Active, FoodMoney.Currency,
            new FoodCartOutlet(outletId, cart.OutletName!, outlet is not null, Availability(outlet, FulfilmentType.Takeaway, now), Availability(outlet, FulfilmentType.Delivery, now)),
            lines, cart.ItemCount, lines.Sum(line => line.LineTotalMinor ?? 0), !expired && outlet is not null && lines.TrueForAll(line => line.Problem is null),
            cart.LastActivityAt + FoodCartLimits.Lifetime);
    }, cancellationToken);

    public async Task<FoodCartView> AddAsync(Guid customerId, AddFoodCartItem request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        CheckQuantity(request.Quantity);
        Guid[] addOnIds = [.. request.AddOnIds ?? []];
        if (addOnIds.Length > FoodCartLimits.AddOnsPerLine) throw Refusal(FoodCartProblems.ChoicesInvalid);
        var selection = await transactions.ReadAsync(async (unit, ct) =>
        {
            await RequireOrderableOutletAsync(unit, request.OutletId, ct);
            return DishSelection.OfRequest((await DishesAsync(unit, request.OutletId, [request.ItemId], ct)).GetValueOrDefault(request.ItemId), request.SizeId, addOnIds);
        }, cancellationToken);
        if (selection.Problem is { } problem) throw Refusal(problem);
        var variantId = selection.Variant!.Id;

        await transactions.ChangeAsync(async (carts, ct) =>
        {
            var now = clock.GetUtcNow();
            var cart = await carts.LockAsync(customerId, ct);
            if (cart is null)
                carts.StageNewCart(customerId, request.OutletId, now);
            else if (cart.OutletId is null)
                carts.StageReset(request.OutletId, now);
            else if (cart.OutletId != request.OutletId || FoodCartLimits.IsExpired(cart.LastActivityAt, now))
            {
                // Never without the customer's word for exactly this cart.
                if (request.ReplaceVersion != cart.Version) throw Conflict(cart, now);
                carts.StageReset(request.OutletId, now);
            }
            else
            {
                if (cart.Lines.SingleOrDefault(line => line.VariantId == variantId && line.AddOnIds.ToHashSet().SetEquals(addOnIds)) is { } same)
                {
                    var quantity = same.Quantity + request.Quantity;
                    if (quantity > FoodCartLimits.QuantityPerLine) throw LimitReached($"You can order at most {FoodCartLimits.QuantityPerLine} of the same dish.");
                    carts.StageQuantity(same.Id, quantity, now);
                    return;
                }
                if (cart.Lines.Count >= FoodCartLimits.Lines) throw LimitReached($"A cart can have at most {FoodCartLimits.Lines} different dishes.");
            }
            carts.StageLine(request.ItemId, variantId, addOnIds, request.Quantity, selection.UnitPrice, now);
        }, cancellationToken);
        return await GetAsync(customerId, cancellationToken);
    }

    public async Task<FoodCartView> SetQuantityAsync(Guid customerId, Guid lineId, int quantity, CancellationToken cancellationToken)
    {
        CheckQuantity(quantity);
        // The dish and the choices of a line never change, so what is checked here is what the lock finds later.
        var before = await transactions.ReadAsync(async (unit, ct) =>
        {
            var cart = await unit.Store.FindAsync(customerId, ct);
            var line = RequireLine(cart, lineId, clock.GetUtcNow());
            if (quantity <= line.Quantity) return line;
            await RequireOrderableOutletAsync(unit, cart!.OutletId!.Value, ct);
            var dish = (await DishesAsync(unit, cart.OutletId.Value, [line.ItemId], ct)).GetValueOrDefault(line.ItemId);
            return DishSelection.OfVariant(dish, line.VariantId, line.AddOnIds).Problem is { } problem ? throw Refusal(problem) : line;
        }, cancellationToken);
        await transactions.ChangeAsync(async (carts, ct) =>
        {
            var now = clock.GetUtcNow();
            var line = RequireLine(await carts.LockAsync(customerId, ct), lineId, now);
            // Another request has lowered it in between, so this is an increase that nobody has checked.
            if (quantity > line.Quantity && quantity <= before.Quantity) throw Busy();
            carts.StageQuantity(lineId, quantity, now);
        }, cancellationToken);
        return await GetAsync(customerId, cancellationToken);
    }

    public async Task<FoodCartView> RemoveAsync(Guid customerId, Guid lineId, CancellationToken cancellationToken)
    {
        await transactions.ChangeAsync(async (carts, ct) =>
        {
            var now = clock.GetUtcNow();
            RequireLine(await carts.LockAsync(customerId, ct), lineId, now);
            carts.StageRemoval(lineId, now);
        }, cancellationToken);
        return await GetAsync(customerId, cancellationToken);
    }

    public async Task<FoodCartView> ClearAsync(Guid customerId, CancellationToken cancellationToken)
    {
        await transactions.ChangeAsync(async (carts, ct) =>
        {
            if (await carts.LockAsync(customerId, ct) is { OutletId: not null }) carts.StageReset(null, clock.GetUtcNow());
        }, cancellationToken);
        return await GetAsync(customerId, cancellationToken);
    }

    internal static FoodCartException Busy() => new(FoodCartException.Busy, 409, "Your cart is being changed right now. Please try again.");

    /// <summary>A line of somebody else is as unknown as one that never existed.</summary>
    private static StoredFoodCartLine RequireLine(StoredFoodCart? cart, Guid lineId, DateTimeOffset now)
    {
        var line = cart?.Lines.SingleOrDefault(line => line.Id == lineId) ?? throw new FoodCartException(FoodCartException.ItemNotFound, 404, "This dish is no longer in your cart.");
        // Otherwise a change would bring the cart back to life.
        return FoodCartLimits.IsExpired(cart!.LastActivityAt, now) ? throw Conflict(cart, now) : line;
    }

    internal static FoodCartException Conflict(StoredFoodCart cart, DateTimeOffset now)
    {
        var expired = FoodCartLimits.IsExpired(cart.LastActivityAt, now);
        var details = new FoodCartConflict(cart.Version, cart.OutletId!.Value, cart.OutletName!, cart.ItemCount, expired);
        return expired
            ? new FoodCartException(FoodCartException.Expired, 409, "Your cart has expired. Start a new one to order.", details)
            : new FoodCartException(FoodCartException.OutletConflict, 409, "Your cart has dishes from another restaurant or kitchen.", details);
    }

    internal static async Task<CatalogueOutletSource?> FindListedAsync(FoodCartUnit unit, Guid outletId, DateTimeOffset now, CancellationToken cancellationToken) =>
        await unit.Outlets.FindInTransactionAsync(outletId, cancellationToken) is { } outlet && PublicListing.Includes(outlet.Operation, now) ? outlet : null;

    /// <summary>It is enough that the outlet takes orders for takeaway or for delivery at this moment. The PIN code is a matter of the checkout.</summary>
    private async Task RequireOrderableOutletAsync(FoodCartUnit unit, Guid outletId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var outlet = await FindListedAsync(unit, outletId, now, cancellationToken)
            ?? throw new FoodCartException(FoodCartException.OutletNotFound, 404, "This restaurant or kitchen is not available.");
        string[] states = [Availability(outlet, FulfilmentType.Takeaway, now), Availability(outlet, FulfilmentType.Delivery, now)];
        if (states.Any(state => state is CatalogueAvailability.Available or CatalogueAvailability.PinRequired)) return;
        if (states.All(state => state == CatalogueAvailability.NotOffered))
            throw new FoodCartException(FoodCartException.OutletNotOrderable, 409, "This restaurant serves guests on site only and takes no orders here.");
        throw states.Contains(CatalogueAvailability.Closed)
            ? new FoodCartException(FoodCartException.OutletClosed, 409, "This restaurant or kitchen is closed at the moment.")
            : new FoodCartException(FoodCartException.OutletNotTakingOrders, 409, "This restaurant or kitchen takes no orders at the moment.");
    }

    /// <summary>What is sold out is told for each dish, not here.</summary>
    private static string Availability(CatalogueOutletSource? outlet, FulfilmentType fulfilment, DateTimeOffset now) => outlet is null
        ? CatalogueAvailability.NotTakingOrders
        : CatalogueAvailability.Of(OrderAcceptance.Decide(outlet.Operation, fulfilment, now).Reason, fulfilment, hasOrderableDish: true, servesPin: null);

    /// <summary>Those of the dishes that the public menu of this outlet shows: not deleted, active, and in an active category.</summary>
    internal static async Task<Dictionary<Guid, MenuItem>> DishesAsync(FoodCartUnit unit, Guid outletId, IEnumerable<Guid> itemIds, CancellationToken cancellationToken)
    {
        var categories = (await unit.Menus.GetCategoriesAsync(outletId, cancellationToken)).Where(category => category.IsActive).Select(category => category.Id).ToHashSet();
        return (await unit.Menus.FindItemsAsync(outletId, [.. itemIds.Distinct()], cancellationToken)).Select(found => found.Item)
            .Where(item => item.IsActive && categories.Contains(item.CategoryId)).ToDictionary(item => item.Id);
    }

    private static FoodCartLine View(StoredFoodCartLine line, DishSelection now)
    {
        long? price = now.Problem is null ? now.UnitPrice.MinorUnits : null;
        return new FoodCartLine(line.Id, line.ItemId, line.ItemName, line.VariantName is null ? null : line.VariantId, line.VariantName, line.AddOns, line.Quantity, now.Problem, price,
            price is null || now.UnitPrice == line.AddedPrice ? null : line.AddedPrice.MinorUnits, price is null ? null : (now.UnitPrice * line.Quantity).MinorUnits);
    }

    private static void CheckQuantity(int quantity)
    {
        if (quantity is < 1 or > FoodCartLimits.QuantityPerLine)
            throw new FoodCartException(FoodCartException.InvalidQuantity, 422, $"Choose a quantity from 1 to {FoodCartLimits.QuantityPerLine}.");
    }

    private static FoodCartException LimitReached(string message) => new(FoodCartException.LimitReached, 422, message);

    private static FoodCartException Refusal(string problem) => problem switch
    {
        FoodCartProblems.DishUnavailable => new(problem, 404, "This dish is not on the menu any more."),
        FoodCartProblems.DishSoldOut => new(problem, 409, "This dish is sold out."),
        FoodCartProblems.SizeRequired => new(problem, 422, "Choose a size."),
        FoodCartProblems.SizeUnavailable => new(problem, 422, "This size is not available any more. Choose again."),
        FoodCartProblems.SizeSoldOut => new(problem, 409, "This size is sold out. Choose another one."),
        FoodCartProblems.AddOnUnavailable => new(problem, 422, "An add-on is not available any more. Choose again."),
        FoodCartProblems.AddOnSoldOut => new(problem, 409, "An add-on is sold out. Choose again."),
        FoodCartProblems.ChoicesInvalid => new(problem, 422, "The chosen add-ons do not fit this dish. Choose again."),
        _ => throw new ArgumentOutOfRangeException(nameof(problem), problem, "Unknown problem.")
    };
}
