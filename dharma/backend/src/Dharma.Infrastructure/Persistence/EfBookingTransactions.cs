using System.Data;
using Dharma.Booking.Application;
using Dharma.Booking.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Dharma.Infrastructure.Persistence;

/// <inheritdoc cref="IBookingTransactions"/>
internal sealed partial class EfBookingTransactions(IServiceScopeFactory scopes, TimeProvider clock, ILogger<EfBookingTransactions> logger) : IBookingTransactions
{
    private const int Attempts = 4;
    private static readonly TransactionSettings Settings = new(IsolationLevel.ReadCommitted, LockWaitSeconds: 5);

    public async Task<T> RunAsync<T>(Func<BookingUnit, CancellationToken, Task<T>> work, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                // A scope and so a database context of its own: nothing of a lost attempt can ever be saved by the next one.
                await using var scope = scopes.CreateAsyncScope();
                var services = scope.ServiceProvider;
                var unit = new BookingUnit(services.GetRequiredService<IBookingStore>(), services.GetRequiredService<ICeremonyPlanner>(), services.GetRequiredService<IPartnerMembers>(), services.GetRequiredService<IAdminAuditTrail>(), clock);
                T result = default!;
                await services.GetRequiredService<ITransactionBoundary>().ExecuteAsync(async ct => result = await work(unit, ct), Settings, cancellationToken);
                return result;
            }
            catch (BookingRuleException refusal)
            {
                throw BookingException.From(refusal);
            }
            // Lost against somebody faster. A duplicate key means the same: the key on the quarters is the last line of defence.
            catch (Exception lost) when (lost is TimeTakenException or DuplicateKeyException or ConcurrencyConflictException or LockConflictException)
            {
                if (lost is DuplicateKeyException) LogKeyRefused(logger, attempt);
                if (attempt < Attempts) continue;
                throw lost is TimeTakenException or DuplicateKeyException ? BookingException.NotAvailable() : new BookingException("booking_busy", 409, "This is being changed by someone else right now. Nothing was saved. Try again.");
            }
            catch (CommitOutcomeUnknownException unknown)
            {
                LogOutcomeUnknown(logger, unknown);
                throw new BookingException("booking_outcome_unknown", 503, "The database did not confirm whether this was saved. Reload to see the current state.");
            }
        }
    }

    public async Task RecordAsync(AdminAuditEntry refusal)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IAdminAuditTrail>().WriteIndependentlyAsync(refusal, CancellationToken.None);
        }
        catch (Exception failure)
        {
            LogNotRecorded(logger, failure);
        }
    }

    [LoggerMessage(EventId = 3503, Level = LogLevel.Error, Message = "A refused step of an administrator could not be written to the audit trail.")]
    private static partial void LogNotRecorded(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 3501, Level = LogLevel.Error, Message = "It is unknown whether a step of a booking was saved.")]
    private static partial void LogOutcomeUnknown(ILogger logger, Exception exception);

    /// <summary>Should never happen, because the locks come first. If it does, a check under the locks is missing somewhere.</summary>
    [LoggerMessage(EventId = 3502, Level = LogLevel.Warning, Message = "A unique key refused a step of a booking in attempt {Attempt}. The locks should have prevented it.")]
    private static partial void LogKeyRefused(ILogger logger, int attempt);
}
