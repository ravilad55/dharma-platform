using Dharma.PoojaSamagri.Application;
using Dharma.PoojaSamagri.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Dharma.Unit.Tests;

/// <summary>
/// Which attempts the inventory transaction repeats, and what it answers, for every way an attempt can end. The database is a
/// script here; what MySQL really does is tested in InventoryTransactionMySqlTests.
/// </summary>
public sealed class InventoryTransactionRunnerTests
{
    private static readonly Guid Shop = Guid.NewGuid();
    private static readonly Guid Product = Guid.NewGuid();
    private static readonly Guid Owner = Guid.NewGuid();

    private FakeDatabase database = new();

    [Fact]
    public async Task ASuccess_SavesBalanceMovementAndAuditInOneCommit_WithTheApprovedSettings()
    {
        var result = await RunAsync(Receipt());

        Assert.Equal((12, 2, false), (result.OnHand, result.Reserved, result.IsReplay));
        Assert.Equal((12, 2, 8), (database.Balance!.Value.OnHand, database.Balance.Value.Reserved, database.LastMovementNumber));
        var movement = Assert.Single(database.Recordings).Movement!;
        Assert.Equal((Product, Shop, 8, 10, 12), (movement.ProductId, movement.ShopId, movement.Number, movement.OnHandBefore, movement.OnHandAfter));
        Assert.Equal(database.Version, movement.OccurredAtUtc);
        Assert.Equal(database.Version, result.VersionUtc);
        var audit = Assert.Single(database.Audits);
        Assert.Equal((AdminAuditOutcome.Succeeded, "inventory.stock.receive", "inventory", Product.ToString()), (audit.Outcome, audit.Action, audit.TargetType, audit.TargetId));
        Assert.Equal(("10", "12"), (audit.Before!["onHand"], audit.After!["onHand"]));
        Assert.Equal(new TransactionSettings(System.Data.IsolationLevel.ReadCommitted, 5), Assert.Single(database.Settings));
    }

    [Fact]
    public async Task TheRows_AreLockedInOneOrder_AndTheKeyIsLookedUpOnlyUnderTheLock()
    {
        await RunAsync(Receipt());

        Assert.Equal(["lock shop", "read product", "lock inventory", "find request", "decide", "stage", "commit"], database.Calls);
    }

    [Theory]
    [InlineData(Ending.LockConflictBeforeLookup)]
    [InlineData(Ending.LockConflictOnSave)]
    [InlineData(Ending.DuplicateKey)]
    [InlineData(Ending.CommitLostNothingSaved)]
    public async Task ATransientError_IsRepeatedInAFreshScope_AndAppliedOnce(Ending first)
    {
        database.Script(first, first, Ending.Success);

        var result = await RunAsync(Receipt());

        Assert.False(result.IsReplay);
        Assert.Equal(12, database.Balance!.Value.OnHand);
        Assert.Single(database.Recordings);
        Assert.Equal(AdminAuditOutcome.Succeeded, Assert.Single(database.Audits).Outcome);
        AssertFreshScopes(3);
    }

    [Theory]
    [InlineData(Ending.LockConflictBeforeLookup)]
    [InlineData(Ending.LockConflictOnSave)]
    public async Task ALockThatNeverBecomesFree_IsTriedThreeTimes_ThenAnsweredAsBusy(Ending end)
    {
        database.Script(end, end, end, Ending.Success);

        var error = await Assert.ThrowsAsync<CatalogAdminException>(() => RunAsync(Receipt()));

        Assert.Equal(("inventory_busy", 409), (error.Code, error.Status));
        AssertFreshScopes(3);
        AssertNothingSaved();
        var audit = Assert.Single(database.Audits);
        Assert.Equal((AdminAuditOutcome.Failed, "inventory_busy"), (audit.Outcome, audit.Reason));
    }

    /// <summary>The first call was saved and its answer lost. "Nothing was saved" would be false, and a new key would add the stock twice.</summary>
    [Fact]
    public async Task ABusyAnswerToARepeatedRequest_DoesNotClaimThatNothingWasSaved_AndTheSameKeyGetsTheOriginalResult()
    {
        var lost = await RunAsync(Receipt());
        database.Script(Ending.LockConflictBeforeLookup, Ending.LockConflictBeforeLookup, Ending.LockConflictBeforeLookup);

        var busy = await Assert.ThrowsAsync<CatalogAdminException>(() => RunAsync(Receipt()));
        var repeated = await RunAsync(Receipt());

        Assert.Equal(("inventory_busy", 409), (busy.Code, busy.Status));
        Assert.Equal("This stock is being changed by someone else right now. Send the same request again with the same Idempotency-Key.", busy.Message);
        Assert.Equal(lost with { IsReplay = true }, repeated);
        Assert.Single(database.Recordings);
        Assert.Equal(12, database.Balance!.Value.OnHand);
    }

    /// <summary>Also for a failure: the answer is the original one, whether or not it could be audited.</summary>
    [Fact]
    public async Task AFailedAuditThatCannotBeWritten_IsLogged_AndChangesNoAnswer()
    {
        database.IndependentAuditFails = true;
        database.Script(Ending.LockConflictOnSave, Ending.LockConflictOnSave, Ending.LockConflictOnSave);
        Assert.Equal("inventory_busy", (await Assert.ThrowsAsync<CatalogAdminException>(() => RunAsync(Receipt()))).Code);

        var original = new InvalidOperationException("original");
        Assert.Same(original, await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(Receipt(), _ => throw original)));
        Assert.Equal(2, database.Logs.Count(log => log == (LogLevel.Error, 3103)));
    }

    [Fact]
    public async Task ADuplicateKeyThatDoesNotGoAway_IsADefect_AndIsNotHidden()
    {
        database.Script(Ending.DuplicateKey, Ending.DuplicateKey, Ending.DuplicateKey);

        await Assert.ThrowsAsync<DuplicateKeyException>(() => RunAsync(Receipt()));

        AssertFreshScopes(3);
        Assert.Equal((AdminAuditOutcome.Failed, "unexpected_error"), (Assert.Single(database.Audits).Outcome, database.Audits[0].Reason));
    }

    [Fact]
    public async Task AnyOtherError_IsNotRepeated()
    {
        database.Script(Ending.ConnectionLostBeforeCommit, Ending.Success);

        await Assert.ThrowsAsync<IOException>(() => RunAsync(Receipt()));

        AssertFreshScopes(1);
        AssertNothingSaved();
        Assert.Equal(AdminAuditOutcome.Failed, Assert.Single(database.Audits).Outcome);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARefusal_IsNotRepeated_AndIsAuditedAsDeniedAfterTheRollback(bool audited)
    {
        var refusal = new CatalogAdminException("quantity_exceeds_stock", 409, "Too many.", audited);

        var error = await Assert.ThrowsAsync<CatalogAdminException>(() => RunAsync(Receipt(), _ => throw refusal));

        Assert.Same(refusal, error);
        AssertFreshScopes(1);
        AssertNothingSaved();
        if (audited)
        {
            Assert.Equal((AdminAuditOutcome.Denied, "quantity_exceeds_stock"), (Assert.Single(database.Audits).Outcome, database.Audits[0].Reason));
            Assert.Equal(["rollback", "independent audit"], database.Calls.TakeLast(2));
        }
        else
        {
            Assert.Empty(database.Audits);
        }
    }

    [Fact]
    public async Task ADeniedAuditThatCannotBeWritten_IsLogged_AndTheRefusalIsStillTheAnswer()
    {
        database.IndependentAuditFails = true;
        var refusal = new CatalogAdminException("quantity_exceeds_stock", 409, "Too many.", audited: true);

        var error = await Assert.ThrowsAsync<CatalogAdminException>(() => RunAsync(Receipt(), _ => throw refusal));

        Assert.Same(refusal, error);
        Assert.Empty(database.Audits);
        Assert.Equal((LogLevel.Error, 3103), Assert.Single(database.Logs));
    }

    [Fact]
    public async Task ACommitThatWasSavedButNotConfirmed_ReturnsTheSavedResult_AndWritesNothingAgain()
    {
        database.Script(Ending.CommitLostButSaved, Ending.Success);

        var result = await RunAsync(Receipt());

        Assert.True(result.IsReplay);
        Assert.Equal((12, database.Version), (result.OnHand, result.VersionUtc));
        Assert.Equal(12, database.Balance!.Value.OnHand);
        Assert.Equal(database.Recordings[0], result.Recording);
        Assert.Single(database.Recordings);
        Assert.Single(database.Audits);
        AssertFreshScopes(2);
    }

    /// <summary>However the later attempts fail before they look up the key, the first commit stays unsettled.</summary>
    [Theory]
    [InlineData(Ending.CommitLostNothingSaved, Ending.CommitLostNothingSaved)]
    [InlineData(Ending.LockConflictBeforeLookup, Ending.LockConflictBeforeLookup)]
    [InlineData(Ending.ConnectionLostBeforeLookup, Ending.ConnectionLostBeforeLookup)]
    [InlineData(Ending.LockConflictBeforeLookup, Ending.ConnectionLostBeforeLookup)]
    [InlineData(Ending.LockConflictBeforeLookup, Ending.CommitLostNothingSaved)]
    public async Task AnOutcomeThatCannotBeEstablished_IsAnsweredWith503_AndNeverAuditedAsDeniedOrFailed(Ending second, Ending third)
    {
        database.Script(Ending.CommitLostNothingSaved, second, third, Ending.Success);

        var error = await Assert.ThrowsAsync<CatalogAdminException>(() => RunAsync(Receipt()));

        Assert.Equal(("inventory_outcome_unknown", 503), (error.Code, error.Status));
        AssertFreshScopes(3);
        Assert.Empty(database.Audits);
        Assert.Contains((LogLevel.Error, 3102), database.Logs);
    }

    [Fact]
    public async Task AnUnknownOutcome_IsSettledByTheClientsNextRequestWithTheSameKey()
    {
        database.Script(Ending.CommitLostButSaved, Ending.ConnectionLostBeforeLookup, Ending.ConnectionLostBeforeLookup, Ending.Success);
        var error = await Assert.ThrowsAsync<CatalogAdminException>(() => RunAsync(Receipt()));
        Assert.Equal("inventory_outcome_unknown", error.Code);

        var result = await RunAsync(Receipt());

        Assert.True(result.IsReplay);
        Assert.Single(database.Recordings);
        Assert.Equal(12, database.Balance!.Value.OnHand);
    }

    /// <summary>The key was looked up and not found, so the first commit certainly saved nothing. From then on the normal answers apply.</summary>
    [Fact]
    public async Task AfterTheLookupHasSettledAnUnknownCommit_LaterErrorsGetTheirNormalAnswer()
    {
        database.Script(Ending.CommitLostNothingSaved, Ending.LockConflictOnSave, Ending.LockConflictBeforeLookup);

        var error = await Assert.ThrowsAsync<CatalogAdminException>(() => RunAsync(Receipt()));

        Assert.Equal("inventory_busy", error.Code);
        AssertNothingSaved();
    }

    [Fact]
    public async Task ARefusalAfterTheLookup_IsTheAnswer_AlsoAfterAnUnknownCommit()
    {
        database.Script(Ending.CommitLostNothingSaved, Ending.Success);
        var calls = 0;

        var error = await Assert.ThrowsAsync<CatalogAdminException>(() => RunAsync(Receipt(), transaction =>
        {
            if (++calls == 2) throw new CatalogAdminException("version_mismatch", 412, "Changed.", audited: true);
            Receive(transaction);
        }));

        Assert.Equal("version_mismatch", error.Code);
        Assert.Equal(AdminAuditOutcome.Denied, Assert.Single(database.Audits).Outcome);
    }

    [Fact]
    public async Task AShopThatChangedHandsAfterAnUnknownCommit_DoesNotTurnTheUnknownOutcomeIntoARefusal()
    {
        database.Script(Ending.CommitLostButSaved, Ending.Success);
        database.AfterCommit = () => database.ShopOwner = Guid.NewGuid();

        var error = await Assert.ThrowsAsync<CatalogAdminException>(() => RunAsync(Receipt()));

        // "Not found" would claim that nothing was saved, although it was.
        Assert.Equal("inventory_outcome_unknown", error.Code);
        AssertFreshScopes(2);
        Assert.Equal(AdminAuditOutcome.Succeeded, Assert.Single(database.Audits).Outcome);
    }

    [Fact]
    public async Task ARepeatedRequest_GetsTheFirstResult_AlsoAfterLaterChanges_AndWritesNothing()
    {
        var first = await RunAsync(Receipt());
        await RunAsync(Receipt(key: "another"));
        var (balance, audits) = (database.Balance, database.Audits.Count);

        var repeated = await RunAsync(Receipt(), _ => Assert.Fail("A repeated request must not be decided again."));

        Assert.Equal(first with { IsReplay = true }, repeated);
        Assert.Equal((balance, audits, 2), (database.Balance, database.Audits.Count, database.Recordings.Count));
    }

    [Fact]
    public async Task TheSameKeyWithAnotherPayload_IsAConflict()
    {
        await RunAsync(Receipt());

        var error = await Assert.ThrowsAsync<CatalogAdminException>(() => RunAsync(Receipt(quantity: 3)));

        Assert.Equal(("idempotency_conflict", 409), (error.Code, error.Status));
        Assert.Single(database.Recordings);
        Assert.Equal((AdminAuditOutcome.Denied, "idempotency_conflict"), (database.Audits[^1].Outcome, database.Audits[^1].Reason));
    }

    [Fact]
    public async Task Access_IsCheckedBeforeTheKey_SoAFormerOwnerGetsNoOldResult()
    {
        await RunAsync(Receipt());
        database.ShopOwner = Guid.NewGuid();

        var error = await Assert.ThrowsAsync<CatalogAdminException>(() => RunAsync(Receipt()));

        Assert.Equal(("shop_not_found", 404, "shop_not_owned"), (error.Code, error.Status, error.AuditReason));
        Assert.Equal((AdminAuditOutcome.Denied, "shop_not_owned"), (database.Audits[^1].Outcome, database.Audits[^1].Reason));
        // An administrator is not bound to the owner.
        Assert.False((await RunAsync(Receipt(actor: InventoryActorType.Admin, user: Guid.NewGuid()))).IsReplay);
    }

    [Theory]
    [InlineData(InventoryActorType.Partner, true, 1)]
    [InlineData(InventoryActorType.Admin, true, 0)]
    [InlineData(InventoryActorType.Partner, false, 0)]
    public async Task AProductOutsideTheShop_IsNotFound_AndItsInventoryIsNeverLocked(InventoryActorType actor, bool exists, int audits)
    {
        database.ProductShop = exists ? Guid.NewGuid() : null;

        var error = await Assert.ThrowsAsync<CatalogAdminException>(() => RunAsync(Receipt(actor: actor)));

        Assert.Equal(("product_not_found", 404), (error.Code, error.Status));
        Assert.DoesNotContain("lock inventory", database.Calls);
        Assert.Equal(audits, database.Audits.Count);
    }

    [Fact]
    public async Task AMissingShop_IsNotFound()
    {
        database.ShopExists = false;
        var error = await Assert.ThrowsAsync<CatalogAdminException>(() => RunAsync(Receipt()));
        Assert.Equal(("shop_not_found", 404), (error.Code, error.Status));
        Assert.Empty(database.Audits);
    }

    [Fact]
    public async Task ACancelledRequest_IsNeitherRepeatedNorAudited()
    {
        using var source = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunAsync(Receipt(), _ => { source.Cancel(); source.Token.ThrowIfCancellationRequested(); }, source.Token));

        AssertFreshScopes(1);
        AssertNothingSaved();
        Assert.Empty(database.Audits);
    }

    [Fact]
    public async Task AClientThatDisconnectsDuringTheCommit_DoesNotStopTheOutcomeFromBeingEstablished()
    {
        using var source = new CancellationTokenSource();
        database.Script(Ending.CommitLostNothingSaved, Ending.Success);

        var result = await RunAsync(Receipt(), transaction => { Receive(transaction); source.Cancel(); }, source.Token);

        Assert.False(result.IsReplay);
        Assert.Single(database.Recordings);
        Assert.Equal([true, false], database.Cancellable);
    }

    [Fact]
    public async Task ACountWithoutADifference_IsRecordedWithoutAMovement_AndKeepsTheVersion()
    {
        var version = database.Version;
        var command = Command(InventoryOperation.StockCount, InventoryRequestFingerprint.StockCount(Shop, Product, 10, null));

        var result = await RunAsync(command, transaction => transaction.Record(InventoryStock.Count(transaction.Balance, 10).Change, countedQuantity: 10));
        var repeated = await RunAsync(command, _ => Assert.Fail("A repeated request must not be decided again."));

        Assert.Null(result.Recording.Movement);
        Assert.Equal((10, 2, version), (result.OnHand, result.Reserved, result.VersionUtc));
        Assert.Equal((10, 7, version), (database.Balance!.Value.OnHand, database.LastMovementNumber, database.Version));
        Assert.Equal(result with { IsReplay = true }, repeated);
        Assert.Equal("inventory.stock.count", Assert.Single(database.Audits).Action);
    }

    /// <summary>Mistakes in an operation are found before anything is written.</summary>
    [Fact]
    public async Task AnInconsistentRecording_IsRefused()
    {
        async Task RefusedAsync(InventoryCommand command, Action<InventoryTransaction> decide)
        {
            database.Calls.Clear();
            await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(command, decide));
            Assert.DoesNotContain("stage", database.Calls);
            AssertNothingSaved();
        }

        var count = Command(InventoryOperation.StockCount, "f");
        await RefusedAsync(Receipt(), _ => { });
        await RefusedAsync(Receipt(), transaction => { Receive(transaction); Receive(transaction); });
        await RefusedAsync(Receipt(), transaction => transaction.Record(null));
        await RefusedAsync(Receipt(), transaction => transaction.Record(InventoryStock.Receive(new StockBalance(50, 0), 2).Change));
        await RefusedAsync(Receipt(), transaction => transaction.Record(InventoryStock.Receive(transaction.Balance, 2).Change, new InventoryConfiguration(InventoryUnit.Pack, null)));
        await RefusedAsync(Receipt(), transaction => transaction.Record(InventoryStock.Receive(transaction.Balance, 2).Change, countedQuantity: 12));
        await RefusedAsync(Receipt(), transaction => transaction.Record(new StockChange(InventoryMovementType.Receipt, null, transaction.Balance!.Value, new StockBalance(12, 3))));
        await RefusedAsync(count, Receive);
        await RefusedAsync(count, transaction => transaction.Record(null, countedQuantity: 9));
        database.Balance = null;
        await RefusedAsync(Receipt(), transaction => transaction.Record(InventoryStock.Open(null, 2).Change));
    }

    /// <summary>
    /// Everything an operation may record: type, reason ("-" for none) and direction. Written out here and not taken from the
    /// domain rules, so that a change of those rules is noticed.
    /// </summary>
    private static readonly Dictionary<InventoryOperation, string[]> Permitted = new()
    {
        [InventoryOperation.OpeningStock] = ["OpeningStock - up", "OpeningStock - none"],
        [InventoryOperation.Receipt] = ["Receipt - up"],
        [InventoryOperation.Adjustment] =
        [
            "Adjustment found up", "Adjustment entry_error up", "Adjustment other up",
            "Adjustment lost down", "Adjustment returned_to_supplier down", "Adjustment entry_error down", "Adjustment other down"
        ],
        [InventoryOperation.WriteOff] =
        [
            "Damage damaged down", "Damage broken down", "Damage contaminated down",
            "Wastage wilted down", "Wastage spoiled down", "Wastage unsold_discarded down"
        ],
        [InventoryOperation.StockCount] = ["Adjustment stock_count up", "Adjustment stock_count down"]
    };

    [Theory]
    [InlineData(InventoryOperation.OpeningStock)]
    [InlineData(InventoryOperation.Receipt)]
    [InlineData(InventoryOperation.Adjustment)]
    [InlineData(InventoryOperation.WriteOff)]
    [InlineData(InventoryOperation.StockCount)]
    public async Task AnOperation_RecordsOnlyItsOwnMovementTypesDirectionsAndReasons(InventoryOperation operation)
    {
        string?[] reasons =
        [
            null, "found", "lost", "returned_to_supplier", "entry_error", "other", "stock_count", "damaged", "broken", "contaminated",
            "wilted", "spoiled", "unsold_discarded", "", "FOUND", "made_up"
        ];
        var opening = operation == InventoryOperation.OpeningStock;
        var accepted = new List<string>();
        foreach (var type in Enum.GetValues<InventoryMovementType>().Append((InventoryMovementType)99))
            foreach (var reason in reasons)
                foreach (var (direction, delta) in new[] { ("up", 3), ("down", -3), ("none", 0) })
                {
                    // Nothing can be removed from a product without stock; the balance itself refuses that.
                    if (opening && delta < 0) continue;
                    database = new FakeDatabase();
                    if (opening) (database.Balance, database.LastMovementNumber) = (null, 0);
                    var before = database.Balance ?? default;
                    var after = new StockBalance(before.OnHand + delta, before.Reserved);
                    try
                    {
                        await RunAsync(Command(operation, "f"), transaction => transaction.Record(new StockChange(type, reason, before, after),
                            opening ? new InventoryConfiguration(InventoryUnit.Pack, null) : null, operation == InventoryOperation.StockCount ? after.OnHand : null));
                        accepted.Add($"{type} {reason ?? "-"} {direction}");
                        Assert.Equal(after, database.Balance);
                    }
                    catch (InvalidOperationException)
                    {
                        Assert.DoesNotContain("stage", database.Calls);
                        AssertNothingSaved();
                    }
                }

        Assert.Equal(Permitted[operation].Order(StringComparer.Ordinal), accepted.Order(StringComparer.Ordinal));
    }

    /// <summary>The right type and reason, but a balance that the domain rules would have refused.</summary>
    [Fact]
    public async Task AQuantityThatTheStockRulesRefuse_CannotBeRecordedByHand()
    {
        async Task RefusedAsync(InventoryOperation operation, StockChange change, int? counted = null)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(Command(operation, "f"), transaction => transaction.Record(change, countedQuantity: counted)));
            AssertNothingSaved();
        }

        var before = database.Balance!.Value;
        await RefusedAsync(InventoryOperation.Receipt, new StockChange(InventoryMovementType.Receipt, null, before, new StockBalance(InventoryRules.MaxQuantity + 1, 2)));
        await RefusedAsync(InventoryOperation.Receipt, new StockChange(InventoryMovementType.Receipt, null, before, new StockBalance(12, 3)));
        await RefusedAsync(InventoryOperation.WriteOff, new StockChange(InventoryMovementType.Damage, "damaged", before, new StockBalance(1, 1)));
        await RefusedAsync(InventoryOperation.StockCount, new StockChange(InventoryMovementType.Adjustment, "stock_count", before, new StockBalance(9, 2)), counted: 8);
        // Opening stock for a product that has some already.
        await RefusedAsync(InventoryOperation.OpeningStock, new StockChange(InventoryMovementType.OpeningStock, null, before, new StockBalance(15, 2)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("two words")]
    [InlineData("a,b")]
    public void TheIdempotencyKey_IsRequired(string? key)
    {
        var error = Assert.Throws<CatalogAdminException>(() => Receipt(key: key));
        Assert.Equal(("idempotency_key_invalid", 400), (error.Code, error.Status));
    }

    [Fact]
    public void ACommand_BelongsToASignedInMemberOfStaff_AndUsesTheApprovedKey()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Receipt(actor: InventoryActorType.Customer));
        Assert.Throws<ArgumentOutOfRangeException>(() => Receipt(actor: InventoryActorType.System));
        Assert.Throws<ArgumentException>(() => Receipt(user: Guid.Empty));
        Assert.Equal(InventoryRequestKey.Of(Owner, InventoryOperation.Receipt, "key-1"), Receipt().RequestKey);
    }

    private static InventoryCommand Receipt(int quantity = 2, string? key = "key-1", InventoryActorType actor = InventoryActorType.Partner, Guid? user = null) =>
        Command(InventoryOperation.Receipt, InventoryRequestFingerprint.Receipt(Shop, Product, quantity, null, null), key, actor, user);

    private static InventoryCommand Command(InventoryOperation operation, string fingerprint, string? key = "key-1", InventoryActorType actor = InventoryActorType.Partner, Guid? user = null) =>
        new(new AuditActor(user ?? Owner, Guid.NewGuid(), "correlation"), actor, Shop, Product, operation, key, fingerprint);

    private static void Receive(InventoryTransaction transaction) => transaction.Record(InventoryStock.Receive(transaction.Balance, 2).Change);

    private async Task<InventoryResult> RunAsync(InventoryCommand command, Action<InventoryTransaction>? decide = null, CancellationToken cancellationToken = default)
    {
        var services = new ServiceCollection();
        services.AddSingleton(database);
        services.AddScoped<Session>();
        services.AddScoped<ITransactionBoundary, FakeBoundary>();
        services.AddScoped<IInventoryStore, FakeStore>();
        services.AddScoped<IAdminAuditTrail, FakeAudit>();
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var runner = new InventoryTransactionRunner(provider.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System, database);
        return await runner.RunAsync(command, transaction => { database.Calls.Add("decide"); (decide ?? Receive)(transaction); }, cancellationToken);
    }

    private void AssertFreshScopes(int attempts)
    {
        Assert.Equal(attempts, database.Sessions.Count);
        Assert.Equal(attempts, database.Sessions.Distinct().Count());
        // Each scope was closed before the next attempt began, so no attempt can hold back the next one.
        Assert.All(database.Sessions, session => Assert.True(session.Disposed));
        Assert.False(database.Overlapped);
    }

    private void AssertNothingSaved()
    {
        Assert.Empty(database.Recordings);
        Assert.DoesNotContain(database.Audits, audit => audit.Outcome == AdminAuditOutcome.Succeeded);
    }

    /// <summary>How one attempt ends.</summary>
    public enum Ending
    {
        Success,
        LockConflictBeforeLookup,
        LockConflictOnSave,
        DuplicateKey,
        ConnectionLostBeforeLookup,
        ConnectionLostBeforeCommit,
        CommitLostNothingSaved,
        CommitLostButSaved
    }

    /// <summary>The committed state, shared by all attempts. Starts with 10 on hand and 2 reserved.</summary>
    private sealed class FakeDatabase : ILogger<InventoryTransactionRunner>
    {
        private readonly Queue<Ending> script = new();

        public StockBalance? Balance { get; set; } = new(10, 2);
        public int LastMovementNumber { get; set; } = 7;
        public DateTimeOffset Version { get; set; } = new(2026, 12, 16, 10, 0, 0, TimeSpan.Zero);
        public bool ShopExists { get; set; } = true;
        public Guid ShopOwner { get; set; } = Owner;
        public Guid? ProductShop { get; set; } = Shop;
        public bool IndependentAuditFails { get; set; }
        public Action? AfterCommit { get; set; }
        public List<InventoryRecording> Recordings { get; } = [];
        public List<AdminAuditEntry> Audits { get; } = [];
        public List<string> Calls { get; } = [];
        public List<TransactionSettings> Settings { get; } = [];
        public List<Session> Sessions { get; } = [];
        public List<bool> Cancellable { get; } = [];
        public bool Overlapped { get; set; }
        public List<(LogLevel, int)> Logs { get; } = [];

        public void Script(params Ending[] ends) => Array.ForEach(ends, script.Enqueue);
        public Ending Next() => script.TryDequeue(out var end) ? end : Ending.Success;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Logs.Add((logLevel, eventId.Id));
    }

    /// <summary>What one scope has staged.</summary>
    private sealed class Session : IDisposable
    {
        public Ending End { get; set; }
        public List<Action> Staged { get; } = [];
        public bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }

    private sealed class FakeBoundary(FakeDatabase database, Session session) : ITransactionBoundary
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> action, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Inventory needs READ COMMITTED.");

        public async Task ExecuteAsync(Func<CancellationToken, Task> action, TransactionSettings settings, CancellationToken cancellationToken = default)
        {
            database.Overlapped |= database.Sessions.Exists(earlier => !earlier.Disposed);
            database.Sessions.Add(session);
            database.Settings.Add(settings);
            database.Cancellable.Add(cancellationToken.CanBeCanceled);
            session.End = database.Next();
            if (session.End == Ending.ConnectionLostBeforeLookup) throw new IOException("No connection.");
            try { await action(cancellationToken); }
            catch { database.Calls.Add("rollback"); throw; }

            switch (session.End)
            {
                case Ending.LockConflictOnSave: throw new LockConflictException("Deadlock.");
                case Ending.DuplicateKey: throw new DuplicateKeyException("Duplicate.");
                case Ending.ConnectionLostBeforeCommit: throw new IOException("Connection lost.");
                case Ending.CommitLostNothingSaved: throw new CommitOutcomeUnknownException("Lost.");
            }
            database.Calls.Add("commit");
            session.Staged.ForEach(change => change());
            database.AfterCommit?.Invoke();
            if (session.End == Ending.CommitLostButSaved) throw new CommitOutcomeUnknownException("Lost.");
        }
    }

    private sealed class FakeStore(FakeDatabase database, Session session) : IInventoryStore
    {
        public Task<LockedShop?> LockShopAsync(Guid shopId, CancellationToken cancellationToken)
        {
            database.Calls.Add("lock shop");
            return Task.FromResult(database.ShopExists ? new LockedShop(shopId, database.ShopOwner, ShopOperatedBy.Partner, true) : null);
        }

        public Task<Guid?> GetProductShopAsync(Guid productId, CancellationToken cancellationToken)
        {
            database.Calls.Add("read product");
            return Task.FromResult(database.ProductShop);
        }

        public Task<LockedInventory?> LockInventoryAsync(Guid productId, CancellationToken cancellationToken)
        {
            database.Calls.Add("lock inventory");
            if (session.End == Ending.LockConflictBeforeLookup) throw new LockConflictException("Lock timeout.");
            return Task.FromResult(database.Balance is { } balance ? new LockedInventory(balance, database.LastMovementNumber, database.Version) : null);
        }

        public Task<InventoryRecording?> FindRecordingAsync(Guid productId, InventoryOperation operation, string requestKey, CancellationToken cancellationToken)
        {
            database.Calls.Add("find request");
            return Task.FromResult(database.Recordings.Find(recording => (recording.Count?.RequestKey ?? recording.Movement!.RequestKey) == requestKey));
        }

        public void Stage(InventoryBalanceUpdate? balance, InventoryRecording recording)
        {
            database.Calls.Add("stage");
            session.Staged.Add(() =>
            {
                database.Recordings.Add(recording);
                if (balance is null) return;
                (database.Balance, database.LastMovementNumber, database.Version) = (balance.Balance, balance.LastMovementNumber, balance.VersionUtc);
            });
        }
    }

    private sealed class FakeAudit(FakeDatabase database, Session session) : IAdminAuditTrail
    {
        public void Stage(AdminAuditEntry entry) => session.Staged.Add(() => database.Audits.Add(entry));

        public Task WriteIndependentlyAsync(AdminAuditEntry entry, CancellationToken cancellationToken = default)
        {
            if (database.IndependentAuditFails) throw new IOException("The audit table cannot be written.");
            database.Calls.Add("independent audit");
            database.Audits.Add(entry);
            return Task.CompletedTask;
        }
    }
}
