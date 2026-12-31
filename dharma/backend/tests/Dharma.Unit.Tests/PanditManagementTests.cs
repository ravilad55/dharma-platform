using Dharma.Pandit.Application;
using Dharma.Pandit.Domain;

namespace Dharma.Unit.Tests;

/// <summary>The stored form of an Idempotency-Key and what may be searched for. No database and no API.</summary>
public sealed class PanditManagementTests
{
    private static readonly Guid Administrator = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");
    private static readonly PanditRegistration Input = new("Asha Joshi", new PanditProfile("Asha", "Homam", 12, "Pune", "Maharashtra", ["Marathi", "Hindi"]));

    /// <summary>Stored keys are permanent, so a change of the calculation would let every old request create a second Pandit.</summary>
    [Fact]
    public void TheStoredKeyAndFingerprint_NeverChange()
    {
        Assert.Equal("client:cd1b60153ea593b018034c8b114fa49f1b199e49a5a143129aecc93dd50e8c8e", PanditCreationKey.Of(Administrator, "key-1"));
        Assert.Equal("3e4f39d2ca1bad341d0464c485a07937704300b544d4e34f8b4e3363595c29b3", PanditCreationKey.Fingerprint(Input));
    }

    [Fact]
    public void AKey_IsOptional_AndDependsOnTheAdministratorAndEveryCharacter()
    {
        Assert.Null(PanditCreationKey.Of(Administrator, null));
        string?[] keys = [PanditCreationKey.Of(Administrator, "a"), PanditCreationKey.Of(Administrator, "A"), PanditCreationKey.Of(Guid.NewGuid(), "a")];
        Assert.Equal(3, keys.Distinct().Count());
        Assert.All(keys, key => Assert.InRange(key!.Length, 1, 80));
        Assert.NotNull(PanditCreationKey.Of(Administrator, new string('k', 100)));
    }

    [Theory, InlineData(""), InlineData(" "), InlineData("a b"), InlineData("a,b"), InlineData("é"), InlineData("a\n")]
    public void AnInvalidKey_IsRefused(string key) => Assert.Equal(("idempotency_key_invalid", 400), Refusal(() => PanditCreationKey.Of(Administrator, key)));

    [Fact]
    public void EveryField_ChangesTheFingerprint_AndNoTwoInputsShareOne()
    {
        var profile = Input.Profile;
        PanditRegistration[] inputs =
        [
            Input, Input with { LegalName = "Asha" }, Input with { Profile = profile with { DisplayName = "Asha J" } }, Input with { Profile = profile with { Description = null } },
            Input with { Profile = profile with { Description = "Homam|experienceYears=2:12" } }, Input with { Profile = profile with { ExperienceYears = 13 } }, Input with { Profile = profile with { City = "Nashik" } },
            Input with { Profile = profile with { State = "Goa" } }, Input with { Profile = profile with { Languages = ["Hindi", "Marathi"] } }, Input with { Profile = profile with { Languages = ["Marathi"] } }
        ];
        Assert.Equal(inputs.Length, inputs.Select(PanditCreationKey.Fingerprint).Distinct().Count());
    }

    [Fact]
    public void ASearch_IsTrimmedAndLimited()
    {
        var search = PanditSearch.Create("  Pune ", "active", "revoked", 2, 50);
        Assert.Equal(("Pune", ProviderStatus.Active, VerificationStatus.Revoked, 2, 50), (search.Search, search.Provider, search.Verification, search.Page, search.PageSize));
        var all = PanditSearch.Create(" ", "", null);
        Assert.Equal((null, null, null, 1, 20), (all.Search, all.Provider, all.Verification, all.Page, all.PageSize));
        foreach (var refused in new Action[]
                 {
                     () => PanditSearch.Create(new string('x', 101), null, null), () => PanditSearch.Create("a\nb", null, null), () => PanditSearch.Create(null, "ACTIVE", null), () => PanditSearch.Create(null, null, "unknown"),
                     () => PanditSearch.Create(null, null, null, 0), () => PanditSearch.Create(null, null, null, 1, 101), () => PanditSearch.Create(null, null, null, 1, 0), () => PanditSearch.Create(null, null, null, PanditSearch.MaxPage + 1)
                 }) Assert.Equal(("pandit_request_invalid", 400), Refusal(refused));
    }

    private static (string, int) Refusal(Action act)
    {
        var refusal = Assert.Throws<PanditException>(act);
        return (refusal.Code, refusal.Status);
    }
}
