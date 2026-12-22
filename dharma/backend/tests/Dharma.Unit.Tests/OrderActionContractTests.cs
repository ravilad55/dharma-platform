using Dharma.Order.Application;
using Dharma.Order.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Unit.Tests;

/// <summary>
/// Stored contracts of the order actions (doc 28 §20.4). The expected hashes were calculated outside this code base; if one of these
/// tests fails, keys already stored would no longer be recognised, so the code is wrong and not the test.
/// </summary>
public sealed class OrderActionContractTests
{
    private static readonly Guid User = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private static readonly Guid OrderId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");

    [Theory]
    [InlineData(OrderAction.Confirm, "50b86d860d84ce2558e328c2a61b000016d6cc5a3d95f3c26ddb87f37bdb2248")]
    [InlineData(OrderAction.StartProcessing, "4c9185972947bc6184cccd5273357e2fab7982ed6d367ff5537028f4b271c7e1")]
    [InlineData(OrderAction.MarkReady, "8a8cadedbfc5e913090122d217a27eba78b16d1242410493d8067306979438a7")]
    [InlineData(OrderAction.Cancel, "3d82986a43af651392416dd0ba02a33ab42adac6dcc4995ad5f75ef805946760")]
    [InlineData(OrderAction.Dispatch, "cce755c0fdd504e5bd33c5d83f6d42f0b454a0e720199370eea0a82888a45f94")]
    public void TheStoredKey_NeverChanges(OrderAction action, string hash) =>
        Assert.Equal("client:" + hash, OrderActionRequestKey.Of(User, action, "key-1"));

    [Fact]
    public void TheFingerprint_NeverChanges_AndReadsBlankAsAbsent()
    {
        Assert.Equal("c85b99cf4b08e3c423ef792435616bdff01b2fd7de9c99696bfad12a24d29968", OrderActionFingerprint.Of(OrderAction.Confirm, OrderId));
        Assert.Equal("1e72bfd8d9a2769a20076043a1cbd40f5427c8ebfe335d2a0ccc041ec76b2bf1", OrderActionFingerprint.Of(OrderAction.Dispatch, OrderId));
        Assert.Equal("d49a88c6153e26e4938921a6af3d6feec935e5609447ab12027c8e49fc322257", OrderActionFingerprint.Of(OrderAction.Expire, OrderId));
        Assert.Equal("8a01c197e687a7a70f0695b05733486cbc90bcba138e60d515513011c8478cd3", OrderActionFingerprint.Of(OrderAction.Cancel, OrderId, "other", " Shop flood "));
        Assert.Equal(OrderActionFingerprint.Of(OrderAction.Cancel, OrderId, "out_of_stock"), OrderActionFingerprint.Of(OrderAction.Cancel, OrderId, "out_of_stock", "  "));
        // The length in front of each value keeps one field's text from imitating another field.
        Assert.NotEqual(OrderActionFingerprint.Of(OrderAction.Cancel, OrderId, "a|note=1:b"), OrderActionFingerprint.Of(OrderAction.Cancel, OrderId, "a", "b"));
    }

    [Fact]
    public void AKey_IsOneToHundredVisibleCharacters()
    {
        foreach (var valid in new[] { "a", "!~", new string('k', 100) }) Assert.True(OrderActionRequestKey.IsValidClientKey(valid), valid);
        foreach (var invalid in new[] { null, "", " ", "a b", "a,b", "a\t", "é", new string('k', 101) }) Assert.False(OrderActionRequestKey.IsValidClientKey(invalid), invalid);
    }

    [Theory]
    [InlineData(OrderAction.Confirm, "confirm", "order.confirm", OrderStatus.Confirmed)]
    [InlineData(OrderAction.StartProcessing, "start_processing", "order.process", OrderStatus.Processing)]
    [InlineData(OrderAction.MarkReady, "ready", "order.ready", OrderStatus.ReadyForDelivery)]
    [InlineData(OrderAction.Cancel, "cancel", "order.cancel", OrderStatus.Cancelled)]
    [InlineData(OrderAction.Dispatch, "dispatch", "order.dispatch", OrderStatus.OutForDelivery)]
    [InlineData(OrderAction.Deliver, "deliver", "order.deliver", OrderStatus.Delivered)]
    public void Codes_AreFixed(OrderAction action, string code, string auditCode, OrderStatus target)
    {
        Assert.Equal((code, auditCode, target), (OrderActionCodes.Of(action), OrderActionCodes.AuditActionOf(action), OrderActionCodes.TargetOf(action)));
        Assert.Equal(action, OrderActionCodes.Parse(code));
    }

    /// <summary>Only the system expires orders, with one fixed key per order, which no client key can equal, and without an audit.</summary>
    [Fact]
    public void Expiry_BelongsToTheSystem()
    {
        Assert.Equal(("expire", OrderStatus.Cancelled, "system:expire"), (OrderActionCodes.Of(OrderAction.Expire), OrderActionCodes.TargetOf(OrderAction.Expire), OrderActionRequestKey.SystemExpire));
        Assert.Equal(OrderAction.Expire, OrderActionCodes.Parse("expire"));
        Assert.Throws<ArgumentException>(() => OrderActionRequestKey.Of(User, OrderAction.Expire, "key-1"));
        Assert.Throws<ArgumentOutOfRangeException>(() => OrderActionCodes.AuditActionOf(OrderAction.Expire));
        Assert.StartsWith("client:", OrderActionRequestKey.Of(User, OrderAction.Confirm, "system:expire"), StringComparison.Ordinal);
        Assert.DoesNotContain(OrderCancellationRules.ReservationExpired, OrderCancellationRules.Reasons);
        // Because the shop is inactive: a key and a reason of its own, both permanent too (doc 28-B §7.4, §8.5).
        Assert.Equal(("system:shop-inactive", "shop_inactive", "reservation_expired"), (OrderActionRequestKey.SystemShopInactive, OrderCancellationRules.ShopInactive, OrderCancellationRules.ReservationExpired));
        Assert.DoesNotContain(OrderCancellationRules.ShopInactive, OrderCancellationRules.Reasons);
    }

    [Theory]
    [InlineData("Call 98765 43210", true)]
    [InlineData("+91 (987) 65-43210", true)]
    [InlineData("\u096F\u096E\u096D\u096C\u096B\u096A\u0969", true)] // Devanagari digits
    [InlineData("write to a@b.in", true)]
    [InlineData("Deliver on 2027-01-15, pays 1,50,000", false)]
    [InlineData("Block 12, flat 304", false)]
    public void ContactDetails_AreRecognised(string text, bool expected) => Assert.Equal(expected, ContactDetails.AreIn(text));

    [Theory]
    [InlineData("\"o7\"", true)]
    [InlineData("W/\"o7\"", true)]
    [InlineData("o7", true)]
    [InlineData("\"o8\"", false)]
    [InlineData("7", false)]
    [InlineData("*", false)]
    [InlineData(null, false)]
    public void IfMatch_IsComparedWithTheOrderVersion(string? ifMatch, bool matches) => Assert.Equal(matches, OrderVersion.Matches(ifMatch, 7));
}
