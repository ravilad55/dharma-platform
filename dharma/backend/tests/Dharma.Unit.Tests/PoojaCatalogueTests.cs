using Dharma.Pandit.Application;
using Dharma.Pandit.Domain;

namespace Dharma.Unit.Tests;

/// <summary>The rules of the Pooja catalogue: its life, what may be entered and what may be searched for. No database and no API.</summary>
public sealed class PoojaCatalogueTests
{
    private static readonly Guid Category = Guid.NewGuid();
    private static readonly PoojaCharge Decoration = new("Flower decoration", "Fresh flowers for the altar", 50_000);
    private static readonly PoojaSamagriItem Rice = new("Rice", null, 1.5m, "kg", true, SamagriSupplier.Customer, null);
    private static readonly PoojaContent Content = new(Category, "Satyanarayan Pooja", "For the family", "The whole description", null, null, 150, 1, ["Marathi", "Hindi"], 210_000, [Decoration], SamagriSupplier.Customer, [Rice], 10);

    // ---- the life of a Pooja ----

    private static readonly (string Name, Func<PoojaLife, PoojaLife> Do)[] Steps =
    [
        ("start", life => life.StartRevision()), ("edit", life => life.Edit()), ("submit", life => life.Submit()), ("withdraw", life => life.Withdraw()), ("approve", life => life.Approve()),
        ("reject", life => life.Reject()), ("publish", life => life.Publish(life.LastNumber)), ("unpublish", life => life.Unpublish()), ("archive", life => life.Archive())
    ];

    /// <summary>Every state that can be reached, with exactly the steps that are possible in it. A step that is missing here must be refused.</summary>
    [Theory]
    [InlineData(PoojaPublication.NeverPublished, 0, 1, PoojaRevisionStatus.Draft, "edit submit archive")]
    [InlineData(PoojaPublication.NeverPublished, 0, 1, PoojaRevisionStatus.PendingApproval, "withdraw approve reject archive")]
    [InlineData(PoojaPublication.NeverPublished, 0, 1, PoojaRevisionStatus.Rejected, "edit archive")]
    [InlineData(PoojaPublication.NeverPublished, 0, 1, PoojaRevisionStatus.Approved, "withdraw publish archive")]
    [InlineData(PoojaPublication.Published, 1, 1, PoojaRevisionStatus.Released, "start unpublish")]
    [InlineData(PoojaPublication.Published, 1, 2, PoojaRevisionStatus.Draft, "edit submit unpublish")]
    [InlineData(PoojaPublication.Published, 1, 2, PoojaRevisionStatus.PendingApproval, "withdraw approve reject unpublish")]
    [InlineData(PoojaPublication.Published, 1, 2, PoojaRevisionStatus.Rejected, "edit unpublish")]
    [InlineData(PoojaPublication.Published, 1, 2, PoojaRevisionStatus.Approved, "withdraw publish unpublish")]
    [InlineData(PoojaPublication.Unpublished, 1, 1, PoojaRevisionStatus.Released, "start publish archive")]
    [InlineData(PoojaPublication.Unpublished, 1, 2, PoojaRevisionStatus.Draft, "edit submit archive")]
    [InlineData(PoojaPublication.Unpublished, 1, 2, PoojaRevisionStatus.PendingApproval, "withdraw approve reject archive")]
    [InlineData(PoojaPublication.Unpublished, 1, 2, PoojaRevisionStatus.Rejected, "edit archive")]
    [InlineData(PoojaPublication.Unpublished, 1, 2, PoojaRevisionStatus.Approved, "withdraw publish archive")]
    [InlineData(PoojaPublication.Archived, 0, 1, PoojaRevisionStatus.Draft, "")]
    [InlineData(PoojaPublication.Archived, 1, 1, PoojaRevisionStatus.Released, "")]
    [InlineData(PoojaPublication.Archived, 1, 2, PoojaRevisionStatus.Approved, "")]
    public void EveryState_AllowsExactlyItsSteps(PoojaPublication publication, int live, int last, PoojaRevisionStatus status, string allowed)
    {
        var life = PoojaLife.Restore(publication, live, last, status);
        var possible = new List<string>();
        foreach (var (name, step) in Steps)
        {
            try
            {
                var next = step(life);
                // What a step returns can be stored and read again.
                Assert.Equal(next, PoojaLife.Restore(next.Publication, next.LiveNumber, next.LastNumber, next.LastStatus));
                possible.Add(name);
            }
            catch (PanditRuleException refusal)
            {
                Assert.Equal(publication == PoojaPublication.Archived ? PoojaLife.IsArchived : name == "start" ? PoojaLife.DraftExists : PoojaLife.StepNotPossible, refusal.Code);
            }
        }
        Assert.Equal(allowed.Split(' ', StringSplitOptions.RemoveEmptyEntries), possible);
    }

    [Fact]
    public void AChangeOfAPublishedPooja_ReachesCustomersOnlyWithAnApprovalAndAPublication()
    {
        var published = PoojaLife.Create().Submit().Approve().Publish(1);
        Assert.Equal((PoojaPublication.Published, 1, 1, null), (published.Publication, published.LiveNumber, published.LastNumber, published.WorkingNumber));
        var life = published;
        foreach (var step in new Func<PoojaLife, PoojaLife>[] { l => l.StartRevision(), l => l.Edit(), l => l.Submit(), l => l.Reject(), l => l.Edit(), l => l.Submit(), l => l.Approve() })
        {
            life = step(life);
            Assert.Equal((PoojaPublication.Published, 1, 2), (life.Publication, life.LiveNumber, life.WorkingNumber));
        }
        Assert.Equal((2, null, PoojaRevisionStatus.Released), (life.Publish(2).LiveNumber, life.Publish(2).WorkingNumber, life.Publish(2).LastStatus));
        // A withdrawn approval is gone.
        Assert.Throws<PanditRuleException>(() => life.Withdraw().Publish(2));
    }

    [Fact]
    public void Publishing_NamesTheRevision_SoNothingElseIsPublishedByMistake()
    {
        var approved = PoojaLife.Restore(PoojaPublication.Unpublished, 1, 2, PoojaRevisionStatus.Approved);
        Assert.Equal((1, 2, 2), (approved.Publish(1).LiveNumber, approved.Publish(1).WorkingNumber, approved.Publish(2).LiveNumber));
        foreach (var number in new[] { 0, 3, -1 }) Assert.Equal(PoojaLife.StepNotPossible, Assert.Throws<PanditRuleException>(() => approved.Publish(number)).Code);
        Assert.Throws<PanditRuleException>(() => PoojaLife.Create().Publish(0));
        // The released one of a published Pooja is on show already.
        Assert.Throws<PanditRuleException>(() => PoojaLife.Restore(PoojaPublication.Published, 1, 2, PoojaRevisionStatus.Approved).Publish(1));
    }

    [Theory]
    [InlineData(PoojaPublication.NeverPublished, 1, 1, PoojaRevisionStatus.Released)]
    [InlineData(PoojaPublication.Published, 0, 1, PoojaRevisionStatus.Approved)]
    [InlineData(PoojaPublication.Published, 1, 1, PoojaRevisionStatus.Approved)]
    [InlineData(PoojaPublication.Published, 1, 2, PoojaRevisionStatus.Released)]
    [InlineData(PoojaPublication.Published, 1, 3, PoojaRevisionStatus.Draft)]
    [InlineData(PoojaPublication.Published, 2, 1, PoojaRevisionStatus.Draft)]
    [InlineData(PoojaPublication.NeverPublished, 0, 0, PoojaRevisionStatus.Released)]
    [InlineData((PoojaPublication)9, 0, 1, PoojaRevisionStatus.Draft)]
    public void AContradictoryState_IsNeverUsed(PoojaPublication publication, int live, int last, PoojaRevisionStatus status) =>
        Assert.Throws<InvalidOperationException>(() => PoojaLife.Restore(publication, live, last, status));

    // ---- what may be entered ----

    [Fact]
    public void ValidContent_IsTrimmed_AndMayLeaveOutWhatIsOptional()
    {
        var cleaned = PoojaInput.Clean(Content with { Name = "  Satyanarayan Pooja ", Instructions = "  ", LocationNotes = " A clean room\nwith windows ", Languages = [" Marathi "] });
        Assert.Equal(("Satyanarayan Pooja", null, "A clean room\nwith windows"), (cleaned.Name, cleaned.Instructions, cleaned.LocationNotes));
        Assert.Equal(["Marathi"], cleaned.Languages);
        var smallest = PoojaInput.Clean(Content with { Languages = [], Charges = [], Samagri = [], DurationMinutes = 15, BasePriceMinor = 1, DisplayOrder = 0 });
        Assert.Empty(smallest.Languages);
        var largest = PoojaInput.Clean(Content with { DurationMinutes = 1440, RequiredPandits = 100, BasePriceMinor = 100_000_000, DisplayOrder = 10_000, Description = new string('x', 4000) });
        Assert.Equal(100, largest.RequiredPandits);
    }

    public static TheoryData<string, string> WrongFields => new()
    {
        { "categoryId", "category" }, { "name", "name" }, { "name", "name-long" }, { "name", "name-lines" }, { "shortDescription", "short" }, { "description", "description" }, { "description", "description-long" },
        { "instructions", "instructions-long" }, { "locationNotes", "location-long" }, { "durationMinutes", "duration-0" }, { "durationMinutes", "duration-20" }, { "durationMinutes", "duration-1455" },
        { "requiredPandits", "pandits-0" }, { "requiredPandits", "pandits--1" }, { "requiredPandits", "pandits-101" }, { "languages", "languages-twice" }, { "languages", "languages-pipe" }, { "languages", "languages-many" },
        { "basePriceMinor", "price-0" }, { "basePriceMinor", "price--5" }, { "basePriceMinor", "price-100000001" }, { "displayOrder", "order--1" }, { "displayOrder", "order-10001" },
        { "charges", "charges-many" }, { "charges[1].name", "charge-name" }, { "charges[1].description", "charge-description" }, { "charges[1].amountMinor", "charge-0" }, { "charges[1].amountMinor", "charge--100" },
        { "samagriArrangement", "arrangement" }, { "samagri", "samagri-many" }, { "samagri[1].name", "item-name" }, { "samagri[1].quantity", "quantity-0" }, { "samagri[1].quantity", "quantity--1" },
        { "samagri[1].quantity", "quantity-1.2345" }, { "samagri[1].quantity", "quantity-100001" }, { "samagri[1].quantity", "unit-alone" }, { "samagri[1].unit", "unit-long" }, { "samagri[1].suppliedBy", "supplier" }, { "samagri[1].productId", "product" }
    };

    [Theory, MemberData(nameof(WrongFields))]
    public void WrongContent_IsRefusedWithTheNameOfItsField(string field, string what)
    {
        PoojaContent Charge(PoojaCharge charge) => Content with { Charges = [Decoration, charge] };
        PoojaContent Item(PoojaSamagriItem item) => Content with { Samagri = [Rice, item] };
        int Number() => int.Parse(what[(what.IndexOf('-', StringComparison.Ordinal) + 1)..], System.Globalization.CultureInfo.InvariantCulture);
        var wrong = what switch
        {
            "category" => Content with { CategoryId = Guid.Empty },
            "name" => Content with { Name = " " },
            "name-long" => Content with { Name = new string('x', 201) },
            "name-lines" => Content with { Name = "a\nb" },
            "short" => Content with { ShortDescription = null! },
            "description" => Content with { Description = "" },
            "description-long" => Content with { Description = new string('x', 4001) },
            "instructions-long" => Content with { Instructions = new string('x', 4001) },
            "location-long" => Content with { LocationNotes = new string('x', 1001) },
            "languages-twice" => Content with { Languages = ["Hindi", "hindi"] },
            "languages-pipe" => Content with { Languages = ["Hindi|Marathi"] },
            "languages-many" => Content with { Languages = [.. Enumerable.Range(0, 11).Select(number => $"L{(char)('a' + number)}")] },
            "charges-many" => Content with { Charges = [.. Enumerable.Repeat(Decoration, 21)] },
            "charge-name" => Charge(Decoration with { Name = "" }),
            "charge-description" => Charge(Decoration with { Description = " " }),
            "arrangement" => Content with { SamagriArrangement = 0 },
            "samagri-many" => Content with { Samagri = [.. Enumerable.Repeat(Rice, 101)] },
            "item-name" => Item(Rice with { Name = "" }),
            "quantity-1.2345" => Item(Rice with { Quantity = 1.2345m }),
            "unit-alone" => Item(Rice with { Quantity = null }),
            "unit-long" => Item(Rice with { Unit = new string('x', 31) }),
            "supplier" => Item(Rice with { SuppliedBy = (SamagriSupplier)4 }),
            "product" => Item(Rice with { ProductId = Guid.Empty }),
            _ when what.StartsWith("duration", StringComparison.Ordinal) => Content with { DurationMinutes = Number() },
            _ when what.StartsWith("pandits", StringComparison.Ordinal) => Content with { RequiredPandits = Number() },
            _ when what.StartsWith("price", StringComparison.Ordinal) => Content with { BasePriceMinor = Number() },
            _ when what.StartsWith("order", StringComparison.Ordinal) => Content with { DisplayOrder = Number() },
            _ when what.StartsWith("charge", StringComparison.Ordinal) => Charge(Decoration with { AmountMinor = Number() }),
            _ when what.StartsWith("quantity", StringComparison.Ordinal) => Item(Rice with { Quantity = Number() }),
            _ => throw new ArgumentOutOfRangeException(nameof(what), what, null)
        };
        Assert.Equal(("pooja_request_invalid", 400, field), Refusal(() => PoojaInput.Clean(wrong)));
    }

    /// <summary>Customers read all of it, so nobody can publish a way around Dharma or somebody's number.</summary>
    [Fact]
    public void ContactDetailsAndIdentityNumbers_AreRefusedEverywhere()
    {
        const string number = "Call 98765 43210";
        PoojaContent[] contents =
        [
            Content with { Name = number }, Content with { ShortDescription = number }, Content with { Description = "asha@example.com" }, Content with { Instructions = number }, Content with { LocationNotes = "1234 5678 9012" },
            Content with { Charges = [Decoration with { Description = number }] }, Content with { Samagri = [Rice with { Description = number }] }
        ];
        Assert.All(contents, content => Assert.Equal("private_data_not_allowed", Refusal(() => PoojaInput.Clean(content)).Code));
        Assert.Equal("private_data_not_allowed", Refusal(() => PoojaInput.Clean(new PoojaCategoryInput("Home", number, 1))).Code);
        Assert.Equal("private_data_not_allowed", Refusal(() => PoojaInput.Note(number, required: true)).Code);
    }

    [Fact]
    public void Categories_AndNotes_HaveTheirRules()
    {
        Assert.Equal(new PoojaCategoryInput("Home", null, 5), PoojaInput.Clean(new PoojaCategoryInput(" Home ", " ", 5)));
        foreach (var (field, input) in new[] { ("name", new PoojaCategoryInput(" ", null, 1)), ("name", new PoojaCategoryInput(new string('x', 201), null, 1)), ("description", new PoojaCategoryInput("a", new string('x', 1001), 1)), ("displayOrder", new PoojaCategoryInput("a", null, -1)) })
            Assert.Equal(("pooja_request_invalid", 400, field), Refusal(() => PoojaInput.Clean(input)));
        Assert.Equal(("The photo is missing", null), (PoojaInput.Note(" The photo is missing ", required: true), PoojaInput.Note("  ", required: false)));
        Assert.Equal((PanditNote.Required, 400, "note"), Refusal(() => PoojaInput.Note(" ", required: true)));
        Assert.Equal((PanditNote.TooLong, 400, "note"), Refusal(() => PoojaInput.Note(new string('x', 501), required: false)));
    }

    [Fact]
    public void EveryChangedField_IsNamed_AndTheNumbersOfStoredRowsDoNotCount()
    {
        var product = Guid.NewGuid();
        (string Expected, PoojaContent After)[] changes =
        [
            ("", Content with { Charges = [Decoration with { Id = Guid.NewGuid() }], Samagri = [Rice with { Id = Guid.NewGuid() }], Languages = ["Marathi", "Hindi"] }),
            ("categoryId", Content with { CategoryId = Guid.NewGuid() }), ("name", Content with { Name = "x" }), ("shortDescription", Content with { ShortDescription = "x" }), ("description", Content with { Description = "x" }),
            ("instructions", Content with { Instructions = "x" }), ("locationNotes", Content with { LocationNotes = "x" }), ("durationMinutes", Content with { DurationMinutes = 15 }), ("requiredPandits", Content with { RequiredPandits = 2 }),
            ("languages", Content with { Languages = ["Hindi", "Marathi"] }), ("basePriceMinor", Content with { BasePriceMinor = 1 }), ("charges", Content with { Charges = [Decoration with { AmountMinor = 1 }] }), ("charges", Content with { Charges = [] }),
            ("samagriArrangement", Content with { SamagriArrangement = SamagriSupplier.Dharma }), ("samagri", Content with { Samagri = [Rice with { IsMandatory = false }] }),
            ("samagri,productLinks", Content with { Samagri = [Rice with { ProductId = product }] }), ("displayOrder", Content with { DisplayOrder = 1 })
        ];
        Assert.All(changes, change => Assert.Equal(change.Expected, string.Join(',', PoojaInput.ChangedFields(Content, change.After))));
        Assert.Equal(typeof(PoojaContent).GetProperties().Length, changes.SelectMany(change => change.Expected.Split(',')).Where(field => field.Length > 0).Distinct().Count() - 1);
    }

    // ---- searching, codes and ETags ----

    [Fact]
    public void ASearch_KnowsOneWordForEveryState()
    {
        (string, PoojaRevisionStatus?, PoojaPublication?)[] states =
        [
            ("draft", PoojaRevisionStatus.Draft, null), ("pending_approval", PoojaRevisionStatus.PendingApproval, null), ("rejected", PoojaRevisionStatus.Rejected, null), ("approved", PoojaRevisionStatus.Approved, null),
            ("published", null, PoojaPublication.Published), ("unpublished", null, PoojaPublication.Unpublished), ("archived", null, PoojaPublication.Archived)
        ];
        Assert.All(states, state => Assert.Equal((state.Item2, state.Item3), (PoojaSearch.Create(null, null, state.Item1).Revision, PoojaSearch.Create(null, null, state.Item1).Publication)));
        Assert.Equal(("Pooja", Category, 2, 50), (PoojaSearch.Create(" Pooja ", Category, "", 2, 50).Search, PoojaSearch.Create(null, Category, null).CategoryId, PoojaSearch.Create(null, null, null, 2).Page, PoojaSearch.Create(null, null, null, 1, 50).PageSize));
        foreach (var status in new[] { "released", "never_published", "Draft", "x" }) Assert.Equal(("pooja_request_invalid", 400, "status"), Refusal(() => PoojaSearch.Create(null, null, status)));
        foreach (var (field, page, size) in new[] { ("page", 0, 20), ("page", PanditSearch.MaxPage + 1, 20), ("pageSize", 1, 0), ("pageSize", 1, 101) })
        {
            Assert.Equal(("pooja_request_invalid", 400, field), Refusal(() => PoojaSearch.Create(null, null, null, page, size)));
            Assert.Equal(("pooja_request_invalid", 400, field), Refusal(() => PublishedPoojaQuery.Create(null, null, page, size)));
        }
        foreach (var text in new[] { new string('x', 101), "a\nb" }) Assert.Equal("search", Refusal(() => PublishedPoojaQuery.Create(text, null)).Field);
    }

    [Fact]
    public void Codes_AreStable_AndAnETagIsOnlyGoodForItsOwnKind()
    {
        Assert.Equal(["never_published", "published", "unpublished", "archived"], Enum.GetValues<PoojaPublication>().Select(PoojaCodes.Of));
        Assert.Equal(["draft", "pending_approval", "rejected", "approved", "released"], Enum.GetValues<PoojaRevisionStatus>().Select(PoojaCodes.Of));
        Assert.Equal(["customer", "dharma", "pandit"], Enum.GetValues<SamagriSupplier>().Select(PoojaCodes.Of));
        Assert.Equal(["created", "revision_started", "submitted", "withdrawn", "approved", "rejected", "published", "unpublished", "archived"], Enum.GetValues<PoojaStep>().Select(PoojaCodes.Of));
        Assert.Equal((7, 8), (PoojaETag.RequirePooja($"\"{PoojaETag.Pooja(7)}\""), PoojaETag.RequireCategory(PoojaETag.Category(8))));
        foreach (var other in new[] { PoojaETag.Category(7), PanditETag.Pandit(7), "p1-0", "p2-7", "7" }) Assert.Equal("if_match_invalid", Refusal(() => PoojaETag.RequirePooja(other)).Code);
        Assert.Equal(("precondition_required", 428), (Refusal(() => PoojaETag.RequirePooja(null)).Code, Refusal(() => PoojaETag.RequireCategory(" ")).Status));
        Assert.Equal("if_match_invalid", Refusal(() => PanditETag.Require(PoojaETag.Pooja(7), 'd')).Code);
    }

    private static (string Code, int Status, string? Field) Refusal(Action act)
    {
        var refusal = Assert.Throws<PanditException>(act);
        return (refusal.Code, refusal.Status, refusal.Field);
    }
}
