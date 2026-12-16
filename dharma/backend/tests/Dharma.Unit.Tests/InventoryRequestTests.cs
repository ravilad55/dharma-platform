using Dharma.PoojaSamagri.Domain;

namespace Dharma.Unit.Tests;

/// <summary>Key format, key scope and request fingerprints of the inventory operations (decision T12).</summary>
public sealed class InventoryRequestTests
{
    private static readonly Guid User = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Shop = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Product = Guid.Parse("33333333-3333-3333-3333-333333333333");

    [Theory]
    [InlineData("a")]
    [InlineData("5f0c8f5e-7c1d-4e0e-9b0a-2f6f1f0f9a11")]
    [InlineData("!order/1+2=3~")]
    public void VisibleAsciiKeys_AreValid(string key) => Assert.True(InventoryRequestKey.IsValidClientKey(key));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("two words")]
    [InlineData(" padded")]
    [InlineData("first,second")]
    [InlineData("tab\t")]
    [InlineData("line\n")]
    [InlineData("del\u007f")]
    [InlineData("kéy")]
    [InlineData("１２３")]
    public void OtherKeys_AreRefused(string? key)
    {
        Assert.False(InventoryRequestKey.IsValidClientKey(key));
        Assert.ThrowsAny<ArgumentException>(() => InventoryRequestKey.Of(User, InventoryOperation.Receipt, key!));
    }

    [Fact]
    public void AKey_HasAtMost100Characters()
    {
        Assert.True(InventoryRequestKey.IsValidClientKey(new string('k', 100)));
        Assert.False(InventoryRequestKey.IsValidClientKey(new string('k', 101)));
    }

    [Fact]
    public void AStoredKey_IsStable_FitsTheColumn_AndHidesTheClientsKey()
    {
        var stored = InventoryRequestKey.Of(User, InventoryOperation.Receipt, "5f0c-KEY");

        // Calculated outside this code base: stored keys must keep their meaning for as long as the ledger exists.
        Assert.Equal("client:c2cce99ec8da95aeb8cd7d4d37c680b63df9d27264be12c40b838290302f1387", stored);
        Assert.Equal(71, stored.Length);
        Assert.True(InventoryRequestKey.Of(User, InventoryOperation.StockCount, new string('k', 100)).Length <= InventoryRules.RequestKeyMaxLength);
        Assert.DoesNotContain("5f0c-KEY", stored, StringComparison.Ordinal);
    }

    [Fact]
    public void TheSameKey_OfAnotherUserOrOperation_OrInAnotherCase_IsAnotherRequest()
    {
        var stored = Enum.GetValues<InventoryOperation>().Select(operation => InventoryRequestKey.Of(User, operation, "key"))
            .Append(InventoryRequestKey.Of(Shop, InventoryOperation.Receipt, "key"))
            .Append(InventoryRequestKey.Of(User, InventoryOperation.Receipt, "KEY"))
            .ToArray();

        Assert.Equal(7, stored.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void AKey_NeedsAUserAndAKnownOperation()
    {
        Assert.Throws<ArgumentException>(() => InventoryRequestKey.Of(Guid.Empty, InventoryOperation.Receipt, "key"));
        Assert.Throws<ArgumentOutOfRangeException>(() => InventoryRequestKey.Of(User, default, "key"));
    }

    /// <summary>The expected values were calculated outside this code base.</summary>
    [Fact]
    public void Fingerprints_AreStable()
    {
        Assert.Equal("cdb1a014688c8fcfa1f77926efa3de2f08c2a32b7e0ad7ec9c3aeb98a684fa87", InventoryRequestFingerprint.OpeningStock(Shop, Product, InventoryUnit.Pack, 12, 0, "Start"));
        Assert.Equal("c3746d9de7d48b2c40377e997962d689629bdc9273f7446f796e3bc64dbd026a", InventoryRequestFingerprint.Receipt(Shop, Product, 50, "INV-01", null));
        Assert.Equal("0cac7fc69a2142291fa181e84092e712816492508b36e0824f85bc837d4865d7", InventoryRequestFingerprint.Adjustment(Shop, Product, -3, InventoryReasons.Lost, null));
        Assert.Equal("12cab91a06add6e89189b009df0e4f8f31c066fd5fee80b00a910f26d43db376", InventoryRequestFingerprint.WriteOff(Shop, Product, InventoryMovementType.Damage, 2, InventoryReasons.Broken, "दीया टूटा"));
        Assert.Equal("33ed0c5901ca76b6e41dee7229738daa26107af6ebdf2c5d2de9b3108978ccf7", InventoryRequestFingerprint.StockCount(Shop, Product, 0, null));
        Assert.Equal(InventoryRules.RequestFingerprintMaxLength, InventoryRequestFingerprint.StockCount(Shop, Product, 0, null).Length);
    }

    [Fact]
    public void EveryField_ChangesTheFingerprint()
    {
        string[][] variants =
        [
            [
                InventoryRequestFingerprint.OpeningStock(Shop, Product, InventoryUnit.Piece, 5, 2, "n"),
                InventoryRequestFingerprint.OpeningStock(Shop, Product, InventoryUnit.Pack, 5, 2, "n"),
                InventoryRequestFingerprint.OpeningStock(Shop, Product, InventoryUnit.Piece, 6, 2, "n"),
                InventoryRequestFingerprint.OpeningStock(Shop, Product, InventoryUnit.Piece, 5, 0, "n"),
                InventoryRequestFingerprint.OpeningStock(Shop, Product, InventoryUnit.Piece, 5, null, "n"),
                InventoryRequestFingerprint.OpeningStock(Shop, Product, InventoryUnit.Piece, 5, 2, "m")
            ],
            [
                InventoryRequestFingerprint.Receipt(Shop, Product, 5, "r", "n"),
                InventoryRequestFingerprint.Receipt(User, Product, 5, "r", "n"),
                InventoryRequestFingerprint.Receipt(Shop, User, 5, "r", "n"),
                InventoryRequestFingerprint.Receipt(Shop, Product, 6, "r", "n"),
                InventoryRequestFingerprint.Receipt(Shop, Product, 5, "s", "n"),
                InventoryRequestFingerprint.Receipt(Shop, Product, 5, "r", "N"),
                InventoryRequestFingerprint.Receipt(Shop, Product, 5, "r", null),
                InventoryRequestFingerprint.Receipt(Shop, Product, 5, null, "r")
            ],
            [
                InventoryRequestFingerprint.Adjustment(Shop, Product, 5, InventoryReasons.Other, "n"),
                InventoryRequestFingerprint.Adjustment(Shop, Product, -5, InventoryReasons.Other, "n"),
                InventoryRequestFingerprint.Adjustment(Shop, Product, 5, InventoryReasons.EntryError, "n"),
                InventoryRequestFingerprint.Adjustment(Shop, Product, 5, InventoryReasons.Other, "m")
            ],
            [
                InventoryRequestFingerprint.WriteOff(Shop, Product, InventoryMovementType.Damage, 5, "r", "n"),
                InventoryRequestFingerprint.WriteOff(Shop, Product, InventoryMovementType.Wastage, 5, "r", "n"),
                InventoryRequestFingerprint.WriteOff(Shop, Product, InventoryMovementType.Damage, 6, "r", "n"),
                InventoryRequestFingerprint.WriteOff(Shop, Product, InventoryMovementType.Damage, 5, "s", "n"),
                InventoryRequestFingerprint.WriteOff(Shop, Product, InventoryMovementType.Damage, 5, "r", "m")
            ],
            [
                InventoryRequestFingerprint.StockCount(Shop, Product, 5, "n"),
                InventoryRequestFingerprint.StockCount(Shop, Product, 6, "n"),
                InventoryRequestFingerprint.StockCount(Shop, Product, 5, "m")
            ]
        ];

        var all = variants.SelectMany(variant => variant).ToArray();
        Assert.Equal(all.Length, all.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void SurroundingSpacesAndBlankText_DoNotChangeTheFingerprint()
    {
        Assert.Equal(InventoryRequestFingerprint.Receipt(Shop, Product, 5, "INV 1", null), InventoryRequestFingerprint.Receipt(Shop, Product, 5, " INV 1 ", "  "));
        Assert.NotEqual(InventoryRequestFingerprint.Receipt(Shop, Product, 5, "INV 1", null), InventoryRequestFingerprint.Receipt(Shop, Product, 5, "INV  1", null));
    }

    [Fact]
    public void TextThatImitatesAnotherField_IsStillDifferent() =>
        Assert.NotEqual(
            InventoryRequestFingerprint.Receipt(Shop, Product, 5, "a", "b"),
            InventoryRequestFingerprint.Receipt(Shop, Product, 5, "a|note=1:b", null));

    [Fact]
    public void OnlyDamageAndWastage_AreWriteOffs() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => InventoryRequestFingerprint.WriteOff(Shop, Product, InventoryMovementType.Receipt, 1, "r", null));
}
