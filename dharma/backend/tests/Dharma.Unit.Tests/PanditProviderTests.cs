using Dharma.Pandit.Domain;

namespace Dharma.Unit.Tests;

/// <summary>The rules of Pandit providers: status, verification and what both mean together. No database and no API.</summary>
public sealed class PanditProviderTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 30, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid Administrator = Guid.NewGuid();
    private static readonly VerificationDecider Decider = new(Administrator, IsOrWasMember: false);
    private static readonly VerificationCheckResult[] AllPassed = [.. Enum.GetValues<VerificationCheck>().Select(check => new VerificationCheckResult(check, true))];

    private static PanditVerification In(VerificationStatus status) =>
        status == VerificationStatus.Verified ? PanditVerification.Restore(status, 5, At, Administrator) : PanditVerification.Restore(status, 5, null, null);

    private static (PanditVerification Verification, VerificationStep Step) Move(PanditVerification from, VerificationStatus to, VerificationDecider by) => to switch
    {
        VerificationStatus.Verified => from.Verify(by, AllPassed, null, true, At),
        VerificationStatus.Rejected => from.Reject(by, VerificationRejectionReason.IdentityNotConfirmed, [], null, At),
        VerificationStatus.Revoked => from.Revoke(by, VerificationRevocationReason.QualityConcern, null, At),
        _ => from.Reopen(by, null, At)
    };

    private static string CodeOf(Action act) => Assert.Throws<PanditRuleException>(act).Code;

    [Fact]
    public void ASubmission_IsTheFirstStep_AndPending()
    {
        var (verification, step) = PanditVerification.Submit(Administrator, At);
        Assert.Equal((VerificationStatus.Pending, 1, null, null), (verification.Status, verification.Number, verification.VerifiedAtUtc, verification.VerifiedByUserId));
        Assert.Equal((1, (VerificationStatus?)null, VerificationStatus.Pending, Administrator, At), (step.Number, step.From, step.To, step.DecidedByUserId, step.AtUtc));
        Assert.Throws<InvalidOperationException>(() => PanditVerification.Submit(Guid.Empty, At));
    }

    /// <summary>All sixteen combinations: five are allowed, every other one is refused.</summary>
    [Fact]
    public void OnlyTheKnownTransitions_AreAllowed_AndEachAddsOneStep()
    {
        (VerificationStatus, VerificationStatus)[] allowed =
        [
            (VerificationStatus.Pending, VerificationStatus.Verified), (VerificationStatus.Pending, VerificationStatus.Rejected), (VerificationStatus.Verified, VerificationStatus.Revoked),
            (VerificationStatus.Rejected, VerificationStatus.Pending), (VerificationStatus.Revoked, VerificationStatus.Pending)
        ];
        foreach (var from in Enum.GetValues<VerificationStatus>())
            foreach (var to in Enum.GetValues<VerificationStatus>())
            {
                if (!allowed.Contains((from, to)))
                {
                    Assert.Equal(PanditVerification.InvalidTransition, CodeOf(() => Move(In(from), to, Decider)));
                    continue;
                }
                var (next, step) = Move(In(from), to, Decider);
                Assert.Equal((to, 6), (next.Status, next.Number));
                Assert.Equal((6, from, to, Administrator, At), (step.Number, step.From, step.To, step.DecidedByUserId, step.AtUtc));
                // Who verified and when is known exactly while it is verified.
                Assert.Equal(to == VerificationStatus.Verified ? (At, Administrator) : (null, (Guid?)null), (next.VerifiedAtUtc, next.VerifiedByUserId));
            }
    }

    [Theory]
    [InlineData(VerificationStatus.Pending, VerificationStatus.Verified)]
    [InlineData(VerificationStatus.Pending, VerificationStatus.Rejected)]
    [InlineData(VerificationStatus.Verified, VerificationStatus.Revoked)]
    [InlineData(VerificationStatus.Revoked, VerificationStatus.Pending)]
    public void NobodyDecidesAboutTheOwnProfile(VerificationStatus from, VerificationStatus to) =>
        Assert.Equal(PanditVerification.OwnProfile, CodeOf(() => Move(In(from), to, Decider with { IsOrWasMember = true })));

    [Fact]
    public void Verifying_NeedsEveryCheckPassed_AndAnAccount()
    {
        var pending = In(VerificationStatus.Pending);
        foreach (var missing in AllPassed)
        {
            Assert.Equal(PanditVerification.ChecksIncomplete, CodeOf(() => pending.Verify(Decider, [.. AllPassed.Where(result => result != missing)], null, true, At)));
            Assert.Equal(PanditVerification.ChecksIncomplete, CodeOf(() => pending.Verify(Decider, [.. AllPassed.Select(result => result == missing ? result with { Passed = false } : result)], null, true, At)));
        }
        Assert.Equal(PanditVerification.ChecksInvalid, CodeOf(() => pending.Verify(Decider, [.. AllPassed, AllPassed[0]], null, true, At)));
        Assert.Equal(PanditVerification.ChecksInvalid, CodeOf(() => pending.Verify(Decider, [new((VerificationCheck)9, true)], null, true, At)));
        Assert.Equal(PanditProvider.AccountRequired, CodeOf(() => pending.Verify(Decider, AllPassed, null, false, At)));
        Assert.Equal(AllPassed, pending.Verify(Decider, [.. AllPassed.Reverse()], " Seen on video ", true, At).Step.Checks);
        Assert.Equal("Seen on video", pending.Verify(Decider, AllPassed, " Seen on video ", true, At).Step.Note);
    }

    [Fact]
    public void TheReasonOther_NeedsANote_AndNotesAreLimited()
    {
        var pending = In(VerificationStatus.Pending);
        Assert.Equal(PanditNote.Required, CodeOf(() => pending.Reject(Decider, VerificationRejectionReason.Other, [], "  ", At)));
        Assert.Equal(PanditNote.Required, CodeOf(() => In(VerificationStatus.Verified).Revoke(Decider, VerificationRevocationReason.Other, null, At)));
        Assert.Equal(PanditNote.TooLong, CodeOf(() => pending.Reject(Decider, VerificationRejectionReason.Other, [], new string('x', 501), At)));
        Assert.Equal(("other", new string('x', 500)), pending.Reject(Decider, VerificationRejectionReason.Other, [], new string('x', 500), At).Step is var step ? (step.ReasonCode, step.Note) : default);
    }

    [Fact]
    public void AStoredVerificationThatContradictsItself_IsRefused()
    {
        Assert.Throws<InvalidOperationException>(() => PanditVerification.Restore(VerificationStatus.Verified, 2, null, null));
        Assert.Throws<InvalidOperationException>(() => PanditVerification.Restore(VerificationStatus.Verified, 2, At, null));
        Assert.Throws<InvalidOperationException>(() => PanditVerification.Restore(VerificationStatus.Pending, 1, At, Administrator));
        Assert.Throws<InvalidOperationException>(() => PanditVerification.Restore(VerificationStatus.Pending, 0, null, null));
        Assert.Throws<InvalidOperationException>(() => PanditVerification.Restore((VerificationStatus)9, 1, null, null));
    }

    [Fact]
    public void AProvider_StartsInactive_AndIsActivatedOnlyWhenVerifiedAndReachable()
    {
        var provider = PanditProvider.Create(Guid.NewGuid());
        Assert.Equal((ProviderStatus.Inactive, null), (provider.Status, provider.Deactivation));
        foreach (var status in Enum.GetValues<VerificationStatus>().Where(status => status != VerificationStatus.Verified))
            Assert.Equal(PanditProvider.NotVerified, CodeOf(() => provider.Activate(In(status), true)));
        Assert.Equal(PanditProvider.AccountRequired, CodeOf(() => provider.Activate(In(VerificationStatus.Verified), false)));
        Assert.Equal(PanditProvider.StatusConflict, CodeOf(() => provider.Deactivate(DeactivationReason.QualityConcern, null, Administrator, At)));

        var active = provider.Activate(In(VerificationStatus.Verified), true);
        Assert.Equal(ProviderStatus.Active, active.Status);
        Assert.Equal(PanditProvider.StatusConflict, CodeOf(() => active.Activate(In(VerificationStatus.Verified), true)));
        Assert.Equal(PanditNote.Required, CodeOf(() => active.Deactivate(DeactivationReason.Other, null, Administrator, At)));

        var ended = active.Deactivate(DeactivationReason.RequestedByPandit, null, Administrator, At);
        Assert.Equal((ProviderStatus.Inactive, "requested_by_pandit", Administrator, At), (ended.Status, ended.Deactivation!.Code, ended.Deactivation.DeactivatedByUserId, ended.Deactivation.DeactivatedAtUtc));
        Assert.Null(ended.Activate(In(VerificationStatus.Verified), true).Deactivation);
        Assert.Throws<InvalidOperationException>(() => PanditProvider.Restore(Guid.NewGuid(), ProviderStatus.Active, ended.Deactivation));
        Assert.Throws<InvalidOperationException>(() => ProviderDeactivation.Restore("unknown", null, Administrator, At));
    }

    /// <summary>Three separate things: each combination names exactly what is missing.</summary>
    [Fact]
    public void Readiness_NamesEverythingThatIsMissing()
    {
        var inactive = PanditProvider.Create(Guid.NewGuid());
        var active = inactive.Activate(In(VerificationStatus.Verified), true);
        foreach (var provider in new[] { inactive, active })
            foreach (var status in Enum.GetValues<VerificationStatus>())
                foreach (var reachable in new[] { true, false })
                {
                    var expected = new[] { provider == active ? null : "provider_inactive", status == VerificationStatus.Verified ? null : "not_verified", reachable ? null : "no_active_member" }.OfType<string>();
                    Assert.Equal(expected, PanditReadiness.Missing(provider, In(status), reachable));
                }
    }

    [Fact]
    public void TheCodes_AreSpelledOut_AndFoundExactly()
    {
        Assert.Equal(["identity_seen", "phone_confirmed", "conversation_held", "reference_contacted"], Enum.GetValues<VerificationCheck>().Select(PanditCodes.Of));
        Assert.Equal(["pending", "verified", "rejected", "revoked"], Enum.GetValues<VerificationStatus>().Select(PanditCodes.Of));
        Assert.Equal(["inactive", "active"], Enum.GetValues<ProviderStatus>().Select(PanditCodes.Of));
        Assert.Equal(["requested_by_pandit", "quality_concern", "other"], Enum.GetValues<DeactivationReason>().Select(PanditCodes.Of));
        Assert.Equal(["information_incorrect", "quality_concern", "requested_by_pandit", "other"], Enum.GetValues<VerificationRevocationReason>().Select(PanditCodes.Of));
        Assert.Equal(["identity_not_confirmed", "phone_not_confirmed", "conversation_not_satisfactory", "reference_not_confirmed", "other"], Enum.GetValues<VerificationRejectionReason>().Select(PanditCodes.Of));
        foreach (var unknown in new[] { null, "", "Verified", "1", " verified" }) Assert.Null(PanditCodes.Find<VerificationStatus>(unknown, PanditCodes.Of));
    }

    [Theory]
    [InlineData("1234 5678 9012", true)]
    [InlineData("card 1234.5678.9012 seen", true)]
    [InlineData("1234/5678/9012", true)]
    [InlineData("१२३४ ५६७८ ९०१२", true)]
    [InlineData("ABCDE1234F", true)]
    [InlineData("pan abcde-1234-f", true)]
    [InlineData("Seen on 2026-12-30 by video", false)]
    [InlineData("Trained in Varanasi, 25 years", false)]
    [InlineData("Satyanarayan 2024 A", false)]
    public void NumbersOfIdentityDocuments_AreRecognised(string text, bool expected) => Assert.Equal(expected, IdentityNumbers.AreIn(text));
}
