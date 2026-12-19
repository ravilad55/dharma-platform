using System.Globalization;
using Dharma.Infrastructure.Persistence;
using Dharma.PoojaSamagri.Domain;
using Microsoft.EntityFrameworkCore;

namespace Dharma.Unit.Tests;

public sealed class InventoryRulesTests
{
    [Theory]
    [InlineData("0", 0)]
    [InlineData("2", 2)]
    [InlineData("2.00", 2)]
    [InlineData("-3", -3)]
    [InlineData("1000000", 1_000_000)]
    [InlineData("-1000000", -1_000_000)]
    public void WholeNumbers_AreAccepted(string value, int expected)
    {
        Assert.True(InventoryRules.TryGetWholeQuantity(decimal.Parse(value, CultureInfo.InvariantCulture), out var quantity));
        Assert.Equal(expected, quantity);
    }

    [Theory]
    [InlineData("2.5")]
    [InlineData("-2.5")]
    [InlineData("0.1")]
    [InlineData("1.9999999999999999999999")]
    [InlineData("1000000.5")]
    [InlineData("1000001")]
    [InlineData("-1000001")]
    [InlineData("79228162514264337593543950335")]
    public void FractionsAndOutOfRangeNumbers_AreRefused_NotRounded(string value)
    {
        Assert.False(InventoryRules.TryGetWholeQuantity(decimal.Parse(value, CultureInfo.InvariantCulture), out var quantity));
        Assert.Equal(0, quantity);
    }

    [Theory]
    [InlineData(int.MinValue, false, false, false)]
    [InlineData(-1_000_001, false, false, false)]
    [InlineData(-1_000_000, false, false, true)]
    [InlineData(-1, false, false, true)]
    [InlineData(0, true, false, false)]
    [InlineData(1, true, true, true)]
    [InlineData(1_000_000, true, true, true)]
    [InlineData(1_000_001, false, false, false)]
    [InlineData(int.MaxValue, false, false, false)]
    public void QuantityRanges(int quantity, bool opening, bool unitCount, bool adjustment)
    {
        Assert.Equal(opening, InventoryRules.IsValidOpeningQuantity(quantity));
        Assert.Equal(unitCount, InventoryRules.IsValidUnitCount(quantity));
        Assert.Equal(adjustment, InventoryRules.IsValidAdjustment(quantity));
        // A count has the same range as opening stock: an empty shelf is a valid result.
        Assert.Equal(opening, InventoryRules.IsValidCountedQuantity(quantity));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(0, true)]
    [InlineData(10, true)]
    [InlineData(-1, false)]
    public void LowStockThreshold_IsOptional_AndNeverNegative(int? threshold, bool valid) =>
        Assert.Equal(valid, InventoryRules.IsValidLowStockThreshold(threshold));

    [Theory]
    [InlineData("piece", InventoryUnit.Piece)]
    [InlineData(" Pack ", InventoryUnit.Pack)]
    public void UnitCodes_AreParsed(string code, InventoryUnit expected)
    {
        Assert.True(InventoryUnitCodes.TryParse(code, out var unit));
        Assert.Equal(expected, unit);
        Assert.Equal(code.Trim().ToLowerInvariant(), InventoryUnitCodes.Of(unit));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("kg")]
    [InlineData("pieces")]
    [InlineData("1")]
    public void OtherUnits_AreRefused(string? code)
    {
        Assert.False(InventoryUnitCodes.TryParse(code, out var unit));
        Assert.False(Enum.IsDefined(unit));
    }

    [Fact]
    public void AUnitThatNobodyChose_IsInvalid() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => InventoryUnitCodes.Of(default));

    [Theory]
    [InlineData(1, false, true)]
    [InlineData(1, true, false)]
    [InlineData(2, false, false)]
    [InlineData(3, true, false)]
    public void Unit_IsFixedFromTheSecondMovementOrTheFirstCountOn(int lastMovementNumber, bool hasStockCount, bool canChange) =>
        Assert.Equal(canChange, InventoryRules.CanChangeUnit(lastMovementNumber, hasStockCount));

    /// <summary>Stored by name and sent by code: neither may change (28-stage-b-reservation-design.md §6.3).</summary>
    [Theory]
    [InlineData(InventoryMovementType.Reserved, 6, "Reserved", "reserved")]
    [InlineData(InventoryMovementType.Released, 7, "Released", "released")]
    [InlineData(InventoryMovementType.Dispatched, 8, "Dispatched", "dispatched")]
    public void TheMovementsOfOrders_HaveFixedNamesAndCodes(InventoryMovementType type, int value, string name, string code) =>
        Assert.Equal((value, name, code), ((int)type, type.ToString(), InventoryMovementTypeCodes.Of(type)));

    /// <summary>The application half of the ledger protection. No database is used.</summary>
    [Theory]
    [InlineData(EntityState.Modified)]
    [InlineData(EntityState.Deleted)]
    public async Task TheDbContext_RefusesToChangeOrDeleteAMovement(EntityState state)
    {
        await using var db = new DharmaDbContext(new DbContextOptionsBuilder<DharmaDbContext>().UseMySql("Server=127.0.0.1;Port=1;", new MySqlServerVersion(new Version(8, 4, 0))).Options);
        db.Attach(new InventoryMovementRecord { Id = Guid.NewGuid(), ProductId = Guid.NewGuid(), ShopId = Guid.NewGuid(), MovementNumber = 1 }).State = state;

        // The guard answers before any connection is opened: the port above is closed.
        Assert.Contains("append-only", Assert.Throws<InvalidOperationException>(() => db.SaveChanges()).Message, StringComparison.Ordinal);
        Assert.Contains("append-only", (await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync())).Message, StringComparison.Ordinal);
    }
}
