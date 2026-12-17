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

    public Task<LockedInventory?> LockInventoryAsync(Guid productId, CancellationToken cancellationToken) =>
        Task.FromResult(Saved is [.., var (last, _)] ? new LockedInventory(last!.Balance, last.LastMovementNumber, last.VersionUtc) : null);

    public Task<InventoryRecording?> FindRecordingAsync(Guid productId, InventoryOperation operation, string requestKey, CancellationToken cancellationToken) =>
        Task.FromResult(Saved.Select(saved => saved.Recording).FirstOrDefault(recording => recording.Movement!.RequestKey == requestKey));

    public void Stage(InventoryBalanceUpdate? balance, InventoryRecording recording) => staged.Add(() => Saved.Add((balance, recording)));
    public void Stage(AdminAuditEntry entry) => staged.Add(() => Audits.Add(entry));

    public Task WriteIndependentlyAsync(AdminAuditEntry entry, CancellationToken cancellationToken = default)
    {
        Audits.Add(entry);
        return Task.CompletedTask;
    }
}
