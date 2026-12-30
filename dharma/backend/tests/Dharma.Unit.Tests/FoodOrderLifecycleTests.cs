using Dharma.Restaurant.Domain;

namespace Dharma.Unit.Tests;

/// <summary>The way of a food order after it has reached its outlet, written down a second time (doc 38 §2 and §3).</summary>
public sealed class FoodOrderLifecycleTests
{
    /// <summary>Everything that is possible. What is not here is not possible.</summary>
    private const string Ways = """
        Accept           Placed           Accepted         both
        Reject           Placed           Rejected         both
        StartPreparing   Accepted         Preparing        both
        ReadyForPickup   Preparing        ReadyForPickup   Takeaway
        ReadyForDispatch Preparing        ReadyForDispatch Delivery
        Dispatch         ReadyForDispatch Dispatched       Delivery
        Complete         ReadyForPickup   Completed        Takeaway
        Complete         Dispatched       Completed        Delivery
        Cancel           Accepted         Cancelled        both
        Cancel           Preparing        Cancelled        both
        Cancel           ReadyForPickup   Cancelled        both
        Cancel           ReadyForDispatch Cancelled        both
        Cancel           Dispatched       Cancelled        both
        """;

    [Fact]
    public void OnlyTheseStepsArePossible()
    {
        var ways = Ways.Split('\n').Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).ToArray();
        foreach (var step in Enum.GetValues<FoodOrderStep>())
            foreach (var from in Enum.GetValues<FoodOrderStatus>())
                foreach (var fulfilment in new[] { FulfilmentType.Delivery, FulfilmentType.Takeaway })
                {
                    var way = ways.SingleOrDefault(way => way[0] == $"{step}" && way[1] == $"{from}" && (way[3] == "both" || way[3] == $"{fulfilment}"));
                    Assert.True(way?[2] == FoodOrderLifecycle.Next(step, from, fulfilment)?.ToString(), $"{step} {from} {fulfilment}");
                }
    }

    [Fact]
    public void NothingFollowsAnEnd_AndEveryOpenStateHasAWayToOne()
    {
        FoodOrderStatus[] ends = [FoodOrderStatus.Rejected, FoodOrderStatus.Expired, FoodOrderStatus.Cancelled, FoodOrderStatus.Completed];
        foreach (var status in Enum.GetValues<FoodOrderStatus>())
        {
            Assert.Equal(ends.Contains(status), FoodOrderLifecycle.IsOver(status));
            Assert.Equal(!ends.Contains(status) && status != FoodOrderStatus.PendingPayment, FoodOrderLifecycle.Open.Contains(status));
            var next = Enum.GetValues<FoodOrderStep>().Select(step => FoodOrderLifecycle.Next(step, status, FulfilmentType.Delivery) ?? FoodOrderLifecycle.Next(step, status, FulfilmentType.Takeaway)).Where(after => after is not null);
            Assert.Equal(FoodOrderLifecycle.Open.Contains(status), next.Any());
        }
    }

    [Fact]
    public void KitchenStaffOnlyPrepare_AndOwnersAndManagersDoEverything()
    {
        foreach (var step in Enum.GetValues<FoodOrderStep>())
        {
            var capability = FoodOrderLifecycle.CapabilityFor(step);
            Assert.True(FoodRolePermissions.Allows(FoodMemberRole.Owner, capability) && FoodRolePermissions.Allows(FoodMemberRole.Manager, capability), $"{step}");
            Assert.Equal(step is FoodOrderStep.StartPreparing or FoodOrderStep.ReadyForPickup or FoodOrderStep.ReadyForDispatch, FoodRolePermissions.Allows(FoodMemberRole.KitchenStaff, capability));
        }
        Assert.Throws<ArgumentOutOfRangeException>(() => FoodOrderLifecycle.CapabilityFor(0));
    }

    [Fact]
    public void AnAnswerIsInTime_UntilTheLastMomentBeforeTheEnd()
    {
        var end = new DateTimeOffset(2026, 12, 30, 10, 10, 0, TimeSpan.Zero);
        Assert.False(FoodOrderLifecycle.IsAnswerOverdue(FoodOrderStatus.Placed, end, end.AddTicks(-1)));
        Assert.True(FoodOrderLifecycle.IsAnswerOverdue(FoodOrderStatus.Placed, end, end));
        foreach (var status in Enum.GetValues<FoodOrderStatus>().Where(status => status != FoodOrderStatus.Placed)) Assert.False(FoodOrderLifecycle.IsAnswerOverdue(status, end, end.AddDays(1)), $"{status}");
        Assert.Equal((TimeSpan.FromMinutes(10), TimeSpan.FromHours(24)), (FoodOrderLifecycle.DefaultAcceptanceTime, FoodOrderLifecycle.CustomerVisibleAfterEnd));
    }

    [Fact]
    public void NobodyWorksOnAnOnlineOrderThatIsNotPaid_ButItCanBeEnded()
    {
        foreach (var step in Enum.GetValues<FoodOrderStep>())
            foreach (var payment in Enum.GetValues<FoodPaymentStatus>())
            {
                Assert.True(FoodOrderLifecycle.PaymentAllows(step, FoodPaymentMethod.Cod, payment));
                Assert.Equal(payment == FoodPaymentStatus.Succeeded || step is FoodOrderStep.Reject or FoodOrderStep.Cancel, FoodOrderLifecycle.PaymentAllows(step, FoodPaymentMethod.Online, payment));
            }
    }

    [Theory]
    [InlineData(FoodOrderStep.Reject, "too_busy", true, true)]
    [InlineData(FoodOrderStep.Reject, "item_unavailable", true, true)]
    [InlineData(FoodOrderStep.Reject, "closing_soon", true, true)]
    [InlineData(FoodOrderStep.Reject, "cannot_deliver", true, false)]
    [InlineData(FoodOrderStep.Reject, "other", true, true)]
    [InlineData(FoodOrderStep.Reject, "customer_request", false, false)]
    [InlineData(FoodOrderStep.Reject, "not_accepted_in_time", false, false)]
    [InlineData(FoodOrderStep.Reject, "TOO_BUSY", false, false)]
    [InlineData(FoodOrderStep.Reject, null, false, false)]
    [InlineData(FoodOrderStep.Cancel, "customer_request", true, true)]
    [InlineData(FoodOrderStep.Cancel, "customer_unreachable", true, true)]
    [InlineData(FoodOrderStep.Cancel, "not_collected", false, true)]
    [InlineData(FoodOrderStep.Cancel, "cannot_fulfil", true, true)]
    [InlineData(FoodOrderStep.Cancel, "other", true, true)]
    [InlineData(FoodOrderStep.Cancel, "too_busy", false, false)]
    [InlineData(FoodOrderStep.Cancel, null, false, false)]
    [InlineData(FoodOrderStep.Accept, null, true, true)]
    [InlineData(FoodOrderStep.Accept, "other", false, false)]
    [InlineData(FoodOrderStep.Complete, "other", false, false)]
    public void AReasonFitsTheStepAndTheOrder(FoodOrderStep step, string? reason, bool forDelivery, bool forTakeaway) =>
        Assert.Equal((forDelivery, forTakeaway), (FoodOrderEnd.IsValid(step, reason, FulfilmentType.Delivery), FoodOrderEnd.IsValid(step, reason, FulfilmentType.Takeaway)));

    [Fact]
    public void CustomersReadCodesThatTheyMayKnow_AndNeverWhatAReviewHasFound()
    {
        foreach (var reason in FoodOrderEnd.Rejections.Concat(FoodOrderEnd.Cancellations).Append(FoodOrderEnd.NotPaidInTime).Append(FoodOrderEnd.NotAcceptedInTime)) Assert.Equal(reason, FoodOrderEnd.ForCustomer(reason));
        Assert.Equal(FoodOrderEnd.NotPaidInTime, FoodOrderEnd.ForCustomer(FoodPaymentReview.PaidLate));
        foreach (var hidden in new[] { null, "", "paid_twice", "something new" }) Assert.Null(FoodOrderEnd.ForCustomer(hidden));
    }
}
