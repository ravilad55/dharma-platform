using System.Data;
using Dharma.Restaurant.Application;
using Dharma.SharedKernel.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Dharma.Infrastructure.Persistence;

/// <inheritdoc cref="IFoodCartTransactions"/>
internal sealed partial class EfFoodCartTransactions(IServiceScopeFactory scopes, ILogger<EfFoodCartTransactions> logger) : IFoodCartTransactions
{
    public const int MaxAttempts = 3;
    public static readonly TransactionSettings Snapshot = new(IsolationLevel.RepeatableRead, LockWaitSeconds: 5);
    public static readonly TransactionSettings Change = new(IsolationLevel.ReadCommitted, LockWaitSeconds: 5);

    public async Task<T> ReadAsync<T>(Func<FoodCartUnit, CancellationToken, Task<T>> work, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var unit = UnitOf(services);
        T result = default!;
        await services.GetRequiredService<ITransactionBoundary>().ExecuteAsync(async ct => result = await work(unit, ct), Snapshot, cancellationToken);
        return result;
    }

    public Task ChangeAsync(Func<IFoodCartStore, CancellationToken, Task> work, CancellationToken cancellationToken) => CheckoutAsync(async (carts, _, ct) =>
    {
        await work(carts, ct);
        return true;
    }, cancellationToken);

    public Task<T> CheckoutAsync<T>(Func<IFoodCartStore, IFoodQuoteStore, CancellationToken, Task<T>> work, CancellationToken cancellationToken) => RunAsync(
        (services, ct) => work(services.GetRequiredService<IFoodCartStore>(), services.GetRequiredService<IFoodQuoteStore>(), ct), FoodCartService.Busy,
        // Not repeated: the change may have been saved, and adding a dish twice would be wrong.
        () => new FoodCartException(FoodCartException.OutcomeUnknown, 503, "We could not confirm the change. Please check your cart."), cancellationToken);

    public Task<T> OrderAsync<T>(Func<FoodOrderUnit, CancellationToken, Task<T>> work, CancellationToken cancellationToken) => RunAsync(
        (services, ct) => work(OrderUnitOf(services), ct),
        () => new FoodCartException(FoodOrderErrors.Busy, 409, "The order could not be placed right now. Send the same request again with the same Idempotency-Key."),
        () => new FoodCartException(FoodOrderErrors.OutcomeUnknown, 503, "The database did not confirm whether the order was saved. Send the same request again with the same Idempotency-Key."), cancellationToken);

    public Task<T> PayAsync<T>(Func<FoodPaymentUnit, CancellationToken, Task<T>> work, CancellationToken cancellationToken) => RunAsync(
        (services, ct) => work(new FoodPaymentUnit(OrderUnitOf(services), services.GetRequiredService<IFoodPaymentStore>()), ct),
        () => new FoodCartException(FoodPaymentErrors.Busy, 503, "The payment could not be looked at right now. Please try again."),
        // Harmless to repeat: every step asks the provider or finds what was saved.
        () => new FoodCartException(FoodPaymentErrors.OutcomeUnknown, 503, "The database did not confirm the change. Please try again."), cancellationToken);

    private static FoodOrderUnit OrderUnitOf(IServiceProvider services) =>
        new(UnitOf(services), services.GetRequiredService<IFoodStore>(), services.GetRequiredService<IPartnerMembers>(), services.GetRequiredService<IFoodOrderStore>(), services.GetRequiredService<IFoodPartnerOrderStore>());

    private static FoodCartUnit UnitOf(IServiceProvider services) => new(services.GetRequiredService<IFoodCartStore>(), services.GetRequiredService<IFoodOutletReader>(),
        services.GetRequiredService<IFoodMenuStore>(), services.GetRequiredService<IFoodCustomerReader>(), services.GetRequiredService<IFoodQuoteStore>());

    private async Task<T> RunAsync<T>(Func<IServiceProvider, CancellationToken, Task<T>> work, Func<FoodCartException> busy, Func<FoodCartException> outcomeUnknown, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                T result = default!;
                await scope.ServiceProvider.GetRequiredService<ITransactionBoundary>().ExecuteAsync(async ct => result = await work(scope.ServiceProvider, ct), Change, cancellationToken);
                return result;
            }
            // Rolled back, so nothing has changed. Two first dishes at once, for example: the second one finds the cart of the first now.
            catch (Exception exception) when (exception is LockConflictException or ConcurrencyConflictException or DuplicateKeyException)
            {
                LogRaceLost(logger, attempt, exception);
                if (attempt == MaxAttempts) throw busy();
            }
            catch (CommitOutcomeUnknownException exception)
            {
                LogOutcomeUnknown(logger, exception);
                throw outcomeUnknown();
            }
        }
    }

    [LoggerMessage(EventId = 3311, Level = LogLevel.Warning, Message = "Attempt {Attempt} of a change of a food cart, quote, order or payment lost a race; nothing was saved.")]
    private static partial void LogRaceLost(ILogger logger, int attempt, Exception exception);

    [LoggerMessage(EventId = 3312, Level = LogLevel.Error, Message = "It is unknown whether a change of a food cart, quote, order or payment was saved.")]
    private static partial void LogOutcomeUnknown(ILogger logger, Exception exception);
}
