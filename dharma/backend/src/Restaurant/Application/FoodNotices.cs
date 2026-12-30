using Dharma.Restaurant.Domain;

namespace Dharma.Restaurant.Application;

// Notices about food orders (doc 38 §6). They are saved together with the change they tell about. Nobody sends them yet: no provider is chosen.

[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))]
public enum FoodNoticeAudience { Customer = 1, Outlet = 2 }

/// <summary>What somebody should be told. It holds ids and codes only: a channel that needs a name or a number has to ask for it.</summary>
/// <param name="Id">The same in every attempt, so that a channel can recognise a repetition.</param>
/// <param name="Type">For example <c>food.order.accepted</c>.</param>
/// <param name="Reason">Why an order has ended, as customers may know it.</param>
public sealed record FoodNotice(Guid Id, string Type, FoodNoticeAudience Audience, Guid OrderId, string Reference, Guid OutletId, string Status, string? Reason, DateTimeOffset OccurredAt)
{
    public const string TypePrefix = "food.order.";

    /// <summary>A new order is news for the outlet, everything else for the customer.</summary>
    internal static FoodNotice Of(Guid orderId, string reference, Guid outletId, FoodOrderStatus status, string? reason, DateTimeOffset at)
    {
        var isNew = FoodOrderLifecycle.IsWaitingForAnswer(status);
        return new FoodNotice(Guid.NewGuid(), TypePrefix + (isNew ? "received" : FoodCodes.Of(status)), isNew ? FoodNoticeAudience.Outlet : FoodNoticeAudience.Customer, orderId, reference, outletId, FoodCodes.Of(status),
            FoodOrderEnd.ForCustomer(reason), at);
    }
}

/// <summary>A way to reach people, such as push messages. There is none until the product owner has chosen a provider.</summary>
public interface IFoodNoticeChannel
{
    /// <summary>Hands the notice over. It may be called again with the same id. That it returns does not mean that anybody has received something.</summary>
    /// <exception cref="Exception">Not handed over. It is tried again later.</exception>
    Task SendAsync(FoodNotice notice, CancellationToken cancellationToken);
}

/// <param name="HandedOver">To the channel. That is not a delivery.</param>
/// <param name="Failed">Tried again later, or given up after the last attempt.</param>
/// <param name="Outdated">Too old to be of use, and not sent.</param>
public sealed record FoodNoticeRun(int HandedOver, int Failed, int Outdated);

/// <summary>Hands saved notices to the channel. An order never waits for it and never fails because of it.</summary>
public interface IFoodNoticeDispatcher
{
    /// <summary>Does nothing while there is no channel: the notices stay as they are.</summary>
    Task<FoodNoticeRun> RunAsync(int limit, CancellationToken cancellationToken = default);
}
