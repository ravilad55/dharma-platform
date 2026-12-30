using Dharma.Restaurant.Domain;

namespace Dharma.Unit.Tests;

/// <summary>Restore builds the domain objects from stored values. It gives back what was decided and refuses what no decision can produce.</summary>
public sealed class FoodStoredValuesTests
{
    private static readonly Guid Id = Guid.NewGuid();

    [Fact]
    public void ADecidedBusiness_IsRestoredAsItWas()
    {
        var rejected = FoodBusiness.Apply(Id).Reject(Food.Admin, RejectionReason.Other, "No kitchen", Food.Noon);
        var archived = rejected.Archive(Food.Admin, ArchiveReason.Rejected, null, Food.Noon.AddDays(1), 0, 0);
        foreach (var business in new[] { FoodBusiness.Apply(Id), FoodBusiness.ApplyAgain(Guid.NewGuid(), rejected), rejected, archived })
            Assert.Equal(business, FoodBusiness.Restore(business.Id, business.PreviousApplicationId, business.Status,
                business.Rejection is { } no ? BusinessRejection.Restore(no.Code, no.Note, no.RejectedByUserId, no.RejectedAtUtc) : null,
                business.Archived is { } put ? ArchiveEntry.Restore(put.Code, put.Note, put.ArchivedByUserId, put.ArchivedAtUtc) : null));
    }

    [Fact]
    public void AContradiction_IsRefused()
    {
        var rejection = BusinessRejection.Restore("not_eligible", null, Food.Admin.UserId, Food.Noon);
        var archive = ArchiveEntry.Restore("business_closed", null, Food.Admin.UserId, Food.Noon);
        Assert.Throws<InvalidOperationException>(() => FoodBusiness.Restore(Id, null, BusinessStatus.Rejected, null, null));
        Assert.Throws<InvalidOperationException>(() => FoodBusiness.Restore(Id, null, BusinessStatus.Approved, rejection, null));
        Assert.Throws<InvalidOperationException>(() => FoodBusiness.Restore(Id, null, BusinessStatus.Approved, null, archive));
        Assert.Throws<InvalidOperationException>(() => FoodBusiness.Restore(Id, null, (BusinessStatus)9, null, null));
        Assert.Throws<InvalidOperationException>(() => OutletLicence.Restore(null,
            LicenceSubmission.Restore(Food.Licence("2027-12-31"), Food.Admin.UserId, Food.Noon), LicenceRefusal.Restore("licence_not_found", Food.Noon)));
    }

    [Fact]
    public void EveryStoredCode_IsReadBack_AndAnUnknownOneIsRefused()
    {
        foreach (var reason in Enum.GetValues<RejectionReason>())
            Assert.Equal(reason, BusinessRejection.Restore(DecisionCodes.Of(reason), "note", Food.Admin.UserId, Food.Noon).Reason);
        foreach (var reason in Enum.GetValues<ArchiveReason>())
            Assert.Equal(reason, ArchiveEntry.Restore(DecisionCodes.Of(reason), "note", Food.Admin.UserId, Food.Noon).Reason);
        foreach (var reason in Enum.GetValues<LicenceRefusalReason>())
        {
            var refusal = OutletLicence.None.Submit(Food.Admin, Food.Licence("2027-12-31"), Food.Noon).Refuse(Food.Admin, reason, Food.Noon).LastRefusal!;
            Assert.Equal(refusal, LicenceRefusal.Restore(refusal.Code, refusal.RefusedAtUtc));
        }
        foreach (var code in new[] { "", "unknown", "Other", "OTHER" })
        {
            Assert.Throws<InvalidOperationException>(() => BusinessRejection.Restore(code, "note", Food.Admin.UserId, Food.Noon));
            Assert.Throws<InvalidOperationException>(() => ArchiveEntry.Restore(code, "note", Food.Admin.UserId, Food.Noon));
            Assert.Throws<InvalidOperationException>(() => LicenceRefusal.Restore(code, Food.Noon));
        }
    }

    [Fact]
    public void AStoredLicence_IsRestoredWithItsReviewAndItsRenewal()
    {
        var licence = Food.VerifiedUntil("2027-12-31").Submit(Food.Admin, Food.Licence("2028-12-31", "20012345678901"), Food.Noon);
        var (verified, submitted) = (licence.Verified!, licence.Submitted!);
        Assert.Equal(licence, OutletLicence.Restore(
            VerifiedLicence.Restore(verified.Licence, verified.VerifiedByUserId, verified.VerifiedAtUtc),
            LicenceSubmission.Restore(submitted.Licence, submitted.SubmittedByUserId, submitted.SubmittedAtUtc), null));
        Assert.Equal(OutletLicence.None, OutletLicence.Restore(null, null, null));
    }
}
