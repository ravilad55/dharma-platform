using Dharma.PoojaSamagri.Domain;

namespace Dharma.Unit.Tests;

/// <summary>What the five staff operations do to the stock, and which reasons they accept. No database is used.</summary>
public sealed class InventoryStockTests
{
    private const int Max = InventoryRules.MaxQuantity;
    private static readonly StockBalance Stock = new(12, 5);

    // ---- balance ----

    [Fact]
    public void Available_IsOnHandMinusReserved() => Assert.Equal(7, Stock.Available);

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(5, -1)]
    [InlineData(5, 6)]
    public void ABalance_NeverHasNegativeOrOverReservedStock(int onHand, int reserved) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new StockBalance(onHand, reserved));

    // ---- operations ----

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(Max)]
    public void OpeningStock_StartsFromNothing_AndMayBeZero(int quantity) =>
        AssertChange(InventoryStock.Open(null, quantity), InventoryMovementType.OpeningStock, null, default, quantity, new StockBalance(quantity, 0));

    [Fact]
    public void OpeningStock_IsEnteredOnlyOnce_EvenIfItWasZero()
    {
        AssertRefused(InventoryStock.Open(Stock, 3), StockRefusal.AlreadyConfigured);
        AssertRefused(InventoryStock.Open(new StockBalance(0, 0), 3), StockRefusal.AlreadyConfigured);
    }

    [Fact]
    public void WithoutOpeningStock_EveryOtherOperationIsRefused()
    {
        AssertRefused(InventoryStock.Receive(null, 1), StockRefusal.NotConfigured);
        AssertRefused(InventoryStock.Adjust(null, 1, InventoryReasons.Found), StockRefusal.NotConfigured);
        AssertRefused(InventoryStock.Adjust(null, -1, InventoryReasons.Lost), StockRefusal.NotConfigured);
        AssertRefused(InventoryStock.WriteOff(null, InventoryMovementType.Damage, 1, InventoryReasons.Broken), StockRefusal.NotConfigured);
        // Also a count of 0: unknown stock is not the same as no stock.
        AssertRefused(InventoryStock.Count(null, 0), StockRefusal.NotConfigured);
    }

    [Fact]
    public void AReceipt_AddsUnits_AndKeepsTheReservedOnes() =>
        AssertChange(InventoryStock.Receive(Stock, 50), InventoryMovementType.Receipt, null, Stock, 50, new StockBalance(62, 5));

    [Theory]
    [InlineData(3, InventoryReasons.Found, 15)]
    [InlineData(-3, InventoryReasons.Lost, 9)]
    [InlineData(-7, InventoryReasons.ReturnedToSupplier, 5)]
    public void AnAdjustment_AddsOrRemovesUnits(int change, string reason, int onHand) =>
        AssertChange(InventoryStock.Adjust(Stock, change, reason), InventoryMovementType.Adjustment, reason, Stock, change, new StockBalance(onHand, 5));

    [Theory]
    [InlineData(InventoryMovementType.Damage, InventoryReasons.Broken)]
    [InlineData(InventoryMovementType.Wastage, InventoryReasons.Wilted)]
    public void AWriteOff_RemovesUnits(InventoryMovementType type, string reason) =>
        AssertChange(InventoryStock.WriteOff(Stock, type, 2, reason), type, reason, Stock, -2, new StockBalance(10, 5));

    [Fact]
    public void UnitsReservedForOrders_CannotBeRemoved()
    {
        // 7 of the 12 units are available.
        Assert.True(InventoryStock.WriteOff(Stock, InventoryMovementType.Damage, 7, InventoryReasons.Damaged).IsAccepted);
        AssertRefused(InventoryStock.WriteOff(Stock, InventoryMovementType.Damage, 8, InventoryReasons.Damaged), StockRefusal.QuantityExceedsStock);
        AssertRefused(InventoryStock.Adjust(Stock, -8, InventoryReasons.Lost), StockRefusal.QuantityExceedsStock);
        Assert.True(InventoryStock.Count(Stock, 5).IsAccepted);
        AssertRefused(InventoryStock.Count(Stock, 4), StockRefusal.QuantityExceedsStock);
    }

    [Fact]
    public void StockNeverBecomesNegative_ButMayBecomeZero()
    {
        var stock = new StockBalance(3, 0);
        Assert.Equal(new StockBalance(0, 0), InventoryStock.Adjust(stock, -3, InventoryReasons.Lost).Change!.After);
        AssertRefused(InventoryStock.Adjust(stock, -4, InventoryReasons.Lost), StockRefusal.QuantityExceedsStock);
        AssertRefused(InventoryStock.WriteOff(stock, InventoryMovementType.Wastage, Max, InventoryReasons.Spoiled), StockRefusal.QuantityExceedsStock);
    }

    [Fact]
    public void StockNeverExceedsTheMaximum()
    {
        var stock = new StockBalance(Max - 1, 0);
        Assert.Equal(Max, InventoryStock.Receive(stock, 1).Change!.After.OnHand);
        AssertRefused(InventoryStock.Receive(stock, 2), StockRefusal.AboveMaximum);
        AssertRefused(InventoryStock.Adjust(stock, Max, InventoryReasons.Found), StockRefusal.AboveMaximum);
        // No overflow, whatever the stored value.
        AssertRefused(InventoryStock.Receive(new StockBalance(int.MaxValue, 0), Max), StockRefusal.AboveMaximum);
    }

    [Theory]
    [InlineData(15, 3)]
    [InlineData(9, -3)]
    public void ACountWithADifference_BecomesAnAdjustment(int counted, int difference) =>
        AssertChange(InventoryStock.Count(Stock, counted), InventoryMovementType.Adjustment, InventoryReasons.StockCount, Stock, difference, new StockBalance(counted, 5));

    [Theory]
    [InlineData(12, 5)]
    [InlineData(0, 0)]
    public void ACountWithoutADifference_IsAccepted_WithoutAMovement(int onHand, int reserved)
    {
        var decision = InventoryStock.Count(new StockBalance(onHand, reserved), onHand);
        Assert.True(decision.IsAccepted);
        Assert.Null(decision.Change);
        Assert.Null(decision.Refusal);
    }

    [Fact]
    public void QuantitiesThatWereNotValidated_Throw()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => InventoryStock.Open(null, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => InventoryStock.Open(null, Max + 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => InventoryStock.Receive(Stock, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => InventoryStock.Receive(Stock, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => InventoryStock.Adjust(Stock, 0, InventoryReasons.Other));
        Assert.Throws<ArgumentOutOfRangeException>(() => InventoryStock.WriteOff(Stock, InventoryMovementType.Damage, int.MinValue, InventoryReasons.Broken));
        Assert.Throws<ArgumentOutOfRangeException>(() => InventoryStock.WriteOff(Stock, InventoryMovementType.Receipt, 1, InventoryReasons.Broken));
        Assert.Throws<ArgumentOutOfRangeException>(() => InventoryStock.Count(Stock, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => InventoryStock.Count(Stock, Max + 1));
    }

    [Theory]
    [InlineData(3, InventoryReasons.Lost)]
    [InlineData(-3, InventoryReasons.Found)]
    [InlineData(3, InventoryReasons.StockCount)]
    [InlineData(3, "")]
    public void AReasonThatDoesNotFit_Throws(int change, string reason)
    {
        Assert.Throws<ArgumentException>(() => InventoryStock.Adjust(Stock, change, reason));
        Assert.Throws<ArgumentException>(() => InventoryStock.WriteOff(Stock, InventoryMovementType.Damage, 1, reason));
    }

    /// <summary>The rules of the ledger after many operations: on hand is the sum of all changes, and nothing leaves its range.</summary>
    [Fact]
    public void AfterManyOperations_OnHandEqualsTheSumOfAllChanges()
    {
        var random = new Random(20261216);
        var balance = InventoryStock.Open(null, 100).Change!.After;
        var sum = 100;
        var refused = 0;
        for (var i = 0; i < 5_000; i++)
        {
            var quantity = random.Next(1, 80);
            var decision = random.Next(5) switch
            {
                0 => InventoryStock.Receive(balance, quantity),
                1 => InventoryStock.Adjust(balance, quantity, InventoryReasons.Found),
                2 => InventoryStock.Adjust(balance, -quantity, InventoryReasons.Lost),
                3 => InventoryStock.WriteOff(balance, InventoryMovementType.Wastage, quantity, InventoryReasons.Wilted),
                _ => InventoryStock.Count(balance, quantity)
            };
            if (!decision.IsAccepted) refused++;
            if (decision.Change is not { } change) continue;
            Assert.Equal(balance, change.Before);
            Assert.NotEqual(0, change.OnHandDelta);
            sum += change.OnHandDelta;
            balance = change.After;
            Assert.Equal(sum, balance.OnHand);
        }
        Assert.InRange(refused, 1, 4_999); // both outcomes occurred
    }

    // ---- reasons and notes ----

    [Fact]
    public void Reasons_DependOnTheTypeAndTheDirection()
    {
        Assert.Equal(["entry_error", "found", "other"], InventoryReasons.ForAdjustment(1).Order(StringComparer.Ordinal));
        Assert.Equal(["entry_error", "lost", "other", "returned_to_supplier"], InventoryReasons.ForAdjustment(-1).Order(StringComparer.Ordinal));
        Assert.Equal(["broken", "contaminated", "damaged"], InventoryReasons.ForWriteOff(InventoryMovementType.Damage).Order(StringComparer.Ordinal));
        Assert.Equal(["spoiled", "unsold_discarded", "wilted"], InventoryReasons.ForWriteOff(InventoryMovementType.Wastage).Order(StringComparer.Ordinal));
        Assert.Throws<ArgumentOutOfRangeException>(() => InventoryReasons.ForAdjustment(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => InventoryReasons.ForWriteOff(InventoryMovementType.Adjustment));
    }

    [Theory]
    [InlineData("found", true)]
    [InlineData(" Found ", true)]
    [InlineData("lost", false)]
    [InlineData("stock_count", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void AClientsReason_IsParsed_OrRefused(string? value, bool valid)
    {
        Assert.Equal(valid, InventoryReasons.TryParse(value, InventoryReasons.ForAdjustment(1), out var reason));
        Assert.Equal(valid ? InventoryReasons.Found : string.Empty, reason);
    }

    [Fact]
    public void ANote_IsRequired_ForUnclearReasons_CountDifferences_AndAdministratorsInPartnerShops()
    {
        static bool Required(StockDecision decision, bool administrator = false) => decision.Change!.RequiresNote(administrator);

        Assert.True(Required(InventoryStock.Adjust(Stock, 1, InventoryReasons.Other)));
        Assert.True(Required(InventoryStock.Adjust(Stock, -1, InventoryReasons.EntryError)));
        Assert.True(Required(InventoryStock.Count(Stock, 11)));

        StockDecision[] clear =
        [
            InventoryStock.Open(null, 0),
            InventoryStock.Receive(Stock, 1),
            InventoryStock.Adjust(Stock, 1, InventoryReasons.Found),
            InventoryStock.WriteOff(Stock, InventoryMovementType.Damage, 1, InventoryReasons.Broken)
        ];
        Assert.All(clear, decision => Assert.False(Required(decision)));
        Assert.All(clear, decision => Assert.True(Required(decision, administrator: true)));
    }

    private static void AssertChange(StockDecision decision, InventoryMovementType type, string? reason, StockBalance before, int delta, StockBalance after)
    {
        Assert.True(decision.IsAccepted);
        Assert.Equal(new StockChange(type, reason, before, after), decision.Change);
        Assert.Equal(delta, decision.Change!.OnHandDelta);
    }

    private static void AssertRefused(StockDecision decision, StockRefusal refusal)
    {
        Assert.False(decision.IsAccepted);
        Assert.Equal(refusal, decision.Refusal);
        Assert.Null(decision.Change);
    }
}
