using Dharma.PoojaSamagri.Application;
using Dharma.PoojaSamagri.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dharma.Unit.Tests;

/// <summary>One product's inventory. What is staged counts only if the transaction ends without an error.</summary>
internal sealed class FakeInventoryDatabase : ITransactionBoundary, IInventoryStore, IAdminAuditTrail
{
    private readonly List<Action> staged = [];

    public LockedShop? Shop { get; set; }
    public Guid ProductShop { get; set; }
    public int Transactions { get; private set; }
    public List<(InventoryBalanceUpdate? Balance, InventoryRecording Recording)> Saved { get; } = [];
    public List<AdminAuditEntry> Audits { get; } = [];

    /// <summary>The real runner on this database.</summary>
    public InventoryTransactionRunner CreateRunner()
    {
        var services = new ServiceCollection().AddSingleton<ITransactionBoundary>(this).AddSingleton<IInventoryStore>(this).AddSingleton<IAdminAuditTrail>(this);
        return new InventoryTransactionRunner(services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), TimeProvider.System, NullLogger<InventoryTransactionRunner>.Instance);
    }

    /// <summary>
    /// Reserves units of the current balance, as checkout will from step 9. Until then nothing else can, so only tests do it. The ledger is
    /// left alone: a reservation is not a staff movement.
    /// </summary>
    public void Reserve(int reserved)
    {
        var index = Saved.FindLastIndex(saved => saved.Balance is not null);
        var (balance, recording) = Saved[index];
        Saved[index] = (balance! with { Balance = new StockBalance(balance.Balance.OnHand, reserved) }, recording);
    }

    public void Reset(LockedShop shop)
    {
        Shop = shop;
        Saved.Clear();
        Audits.Clear();
    }

    public Task ExecuteAsync(Func<CancellationToken, Task> action, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public async Task ExecuteAsync(Func<CancellationToken, Task> action, TransactionSettings settings, CancellationToken cancellationToken = default)
    {
        Transactions++;
        staged.Clear();
        await action(cancellationToken);
        staged.ForEach(change => change());
    }

    public Task<LockedShop?> LockShopAsync(Guid shopId, CancellationToken cancellationToken) => Task.FromResult(Shop?.Id == shopId ? Shop : null);
    public Task<Guid?> GetProductShopAsync(Guid productId, CancellationToken cancellationToken) => Task.FromResult<Guid?>(ProductShop);

    /// <summary>The latest balance. A stock count without a difference saves none, and leaves the balance and its version as they were.</summary>
    public Task<LockedInventory?> LockInventoryAsync(Guid productId, CancellationToken cancellationToken) =>
        Task.FromResult(Saved.LastOrDefault(saved => saved.Balance is not null).Balance is { } last ? new LockedInventory(last.Balance, last.LastMovementNumber, last.VersionUtc) : null);

    /// <summary>As in MySQL: a stock count is looked up among the counts, every other operation in the ledger.</summary>
    public Task<InventoryRecording?> FindRecordingAsync(Guid productId, InventoryOperation operation, string requestKey, CancellationToken cancellationToken) =>
        Task.FromResult(Saved.Select(saved => saved.Recording).FirstOrDefault(recording => operation == InventoryOperation.StockCount
            ? recording.Count?.RequestKey == requestKey
            : recording.Count is null && recording.Movement!.RequestKey == requestKey));

    public void Stage(InventoryBalanceUpdate? balance, InventoryRecording recording) => staged.Add(() => Saved.Add((balance, recording)));
    public void Stage(AdminAuditEntry entry) => staged.Add(() => Audits.Add(entry));

    public Task WriteIndependentlyAsync(AdminAuditEntry entry, CancellationToken cancellationToken = default)
    {
        Audits.Add(entry);
        return Task.CompletedTask;
    }
}
