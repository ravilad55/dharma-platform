using System.Data;
using Dharma.Restaurant.Application;
using Dharma.Restaurant.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Dharma.Infrastructure.Persistence;

/// <inheritdoc cref="IFoodTransactions"/>
internal sealed partial class EfFoodTransactions(IServiceScopeFactory scopes, TimeProvider clock, ILogger<EfFoodTransactions> logger) : IFoodTransactions
{
    public static readonly TransactionSettings Settings = new(IsolationLevel.ReadCommitted, LockWaitSeconds: 5);

    public async Task<T> RunAsync<T>(FoodCommand command, Func<FoodUnit, CancellationToken, Task<T>> work, CancellationToken cancellationToken)
    {
        try
        {
            // A scope and so a database context of its own: nothing that a refused command staged can ever be saved by another one.
            await using var scope = scopes.CreateAsyncScope();
            var services = scope.ServiceProvider;
            var unit = new FoodUnit(command, services.GetRequiredService<IFoodStore>(), services.GetRequiredService<IFoodMenuStore>(),
                services.GetRequiredService<IPartnerMembers>(), services.GetRequiredService<IFoodPartnerOrderStore>(), services.GetRequiredService<IAdminAuditTrail>(), clock);
            T result = default!;
            await services.GetRequiredService<ITransactionBoundary>().ExecuteAsync(async ct => result = await work(unit, ct), Settings, cancellationToken);
            return result;
        }
        catch (FoodException refusal)
        {
            throw await DeniedAsync(command, refusal);
        }
        catch (FoodRuleException refusal)
        {
            throw await DeniedAsync(command, FoodException.From(refusal));
        }
        catch (ConcurrencyConflictException)
        {
            throw await DeniedAsync(command, new FoodException("version_mismatch", 412, "This was changed since you loaded it. Reload and try again."));
        }
        catch (LockConflictException)
        {
            await RecordAsync(command, AdminAuditOutcome.Failed, "food_busy");
            throw new FoodException("food_busy", 409, "This is being changed by someone else right now. Nothing was saved. Reload and try again.");
        }
        catch (CommitOutcomeUnknownException exception)
        {
            // Neither a success nor a failure may be recorded: either could be false.
            LogOutcomeUnknown(logger, command.Action, command.TargetId, exception);
            throw new FoodException("food_outcome_unknown", 503, "The database did not confirm whether the change was saved. Reload to see the current state.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            await RecordAsync(command, AdminAuditOutcome.Failed, "unexpected_error");
            throw;
        }
    }

    private async Task<FoodException> DeniedAsync(FoodCommand command, FoodException refusal)
    {
        if (refusal.Audited) await RecordAsync(command, AdminAuditOutcome.Denied, refusal.Code);
        return refusal;
    }

    /// <summary>In a transaction of its own, after the rollback. If it cannot be written, the caller still gets the original answer.</summary>
    private async Task RecordAsync(FoodCommand command, AdminAuditOutcome outcome, string reason)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IAdminAuditTrail>().WriteIndependentlyAsync(
                AdminAuditEntry.Create(command.Actor, command.Action, command.TargetType, command.TargetId.ToString(), outcome, clock.GetUtcNow(), reason), CancellationToken.None);
        }
        catch (Exception exception)
        {
            LogAuditWriteFailed(logger, outcome, command.Action, command.TargetId, reason, exception);
        }
    }

    [LoggerMessage(EventId = 3301, Level = LogLevel.Error, Message = "It is unknown whether {Action} for {TargetId} was saved.")]
    private static partial void LogOutcomeUnknown(ILogger logger, string action, Guid targetId, Exception exception);

    [LoggerMessage(EventId = 3302, Level = LogLevel.Error, Message = "Could not write the {Outcome} audit record for {Action} on {TargetId} ({Reason}).")]
    private static partial void LogAuditWriteFailed(ILogger logger, AdminAuditOutcome outcome, string action, Guid targetId, string reason, Exception exception);
}
