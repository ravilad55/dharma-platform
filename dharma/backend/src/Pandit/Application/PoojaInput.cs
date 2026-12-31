using Dharma.Pandit.Domain;

namespace Dharma.Pandit.Application;

/// <summary>Trims and checks what administrators type into the catalogue. The lengths are those of the columns. Customers will read it, so it may hold no contact details.</summary>
internal static class PoojaInput
{
    public static PoojaCategoryInput Clean(PoojaCategoryInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return new PoojaCategoryInput(Text(input.Name, "name", PoojaLimits.Name), Optional(input.Description, "description", PoojaLimits.PartDescription, severalLines: true), Order(input.DisplayOrder));
    }

    public static PoojaContent Clean(PoojaContent input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.CategoryId == Guid.Empty) throw PoojaErrors.InvalidField("categoryId");
        if (input.DurationMinutes is < PoojaLimits.DurationStepMinutes or > PoojaLimits.MaxDurationMinutes || input.DurationMinutes % PoojaLimits.DurationStepMinutes != 0) throw PoojaErrors.InvalidField("durationMinutes");
        if (input.RequiredPandits is < 1 or > PoojaLimits.MaxPandits) throw PoojaErrors.InvalidField("requiredPandits");
        if (!Enum.IsDefined(input.SamagriArrangement)) throw PoojaErrors.InvalidField("samagriArrangement");
        if (input.Charges is null || input.Charges.Count > PoojaLimits.MaxCharges) throw PoojaErrors.InvalidField("charges");
        if (input.Samagri is null || input.Samagri.Count > PoojaLimits.MaxSamagriItems) throw PoojaErrors.InvalidField("samagri");
        return new PoojaContent(input.CategoryId, Text(input.Name, "name", PoojaLimits.Name), Text(input.ShortDescription, "shortDescription", PoojaLimits.ShortDescription),
            Text(input.Description, "description", PoojaLimits.LongText, severalLines: true), Optional(input.Instructions, "instructions", PoojaLimits.LongText, severalLines: true),
            Optional(input.LocationNotes, "locationNotes", PoojaLimits.LocationNotes, severalLines: true), input.DurationMinutes, input.RequiredPandits, Languages(input.Languages),
            Amount(input.BasePriceMinor, "basePriceMinor"), [.. input.Charges.Select(Charge)], input.SamagriArrangement, [.. input.Samagri.Select(Item)], Order(input.DisplayOrder));
    }

    public static string? Note(string? note, bool required)
    {
        var text = PanditInput.Note(note);
        if (required && string.IsNullOrWhiteSpace(text)) throw new PanditException(PanditNote.Required, 400, "A rejection needs an internal note.", audited: false, field: "note");
        if (text?.Trim().Length > PanditNote.MaxLength) throw new PanditException(PanditNote.TooLong, 400, $"An internal note has at most {PanditNote.MaxLength} characters.", audited: false, field: "note");
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    /// <summary>What changed, for the audit: names of fields, never what was in them.</summary>
    public static List<string> ChangedFields(PoojaContent before, PoojaContent after)
    {
        var fields = new List<string>();
        void Compare(string name, bool same)
        {
            if (!same) fields.Add(name);
        }
        Compare("categoryId", before.CategoryId == after.CategoryId);
        Compare("name", before.Name == after.Name);
        Compare("shortDescription", before.ShortDescription == after.ShortDescription);
        Compare("description", before.Description == after.Description);
        Compare("instructions", before.Instructions == after.Instructions);
        Compare("locationNotes", before.LocationNotes == after.LocationNotes);
        Compare("durationMinutes", before.DurationMinutes == after.DurationMinutes);
        Compare("requiredPandits", before.RequiredPandits == after.RequiredPandits);
        Compare("languages", before.Languages.SequenceEqual(after.Languages, StringComparer.Ordinal));
        Compare("basePriceMinor", before.BasePriceMinor == after.BasePriceMinor);
        Compare("charges", before.Charges.Select(charge => charge with { Id = default }).SequenceEqual(after.Charges.Select(charge => charge with { Id = default })));
        Compare("samagriArrangement", before.SamagriArrangement == after.SamagriArrangement);
        Compare("samagri", before.Samagri.Select(item => item with { Id = default }).SequenceEqual(after.Samagri.Select(item => item with { Id = default })));
        Compare("productLinks", before.Samagri.Select(item => item.ProductId).OfType<Guid>().Order().SequenceEqual(after.Samagri.Select(item => item.ProductId).OfType<Guid>().Order()));
        Compare("displayOrder", before.DisplayOrder == after.DisplayOrder);
        return fields;
    }

    private static PoojaCharge Charge(PoojaCharge charge, int index)
    {
        var field = $"charges[{index}]";
        if (charge is null) throw PoojaErrors.InvalidField(field);
        return new PoojaCharge(Text(charge.Name, field + ".name", PoojaLimits.Name), Text(charge.Description, field + ".description", PoojaLimits.PartDescription, severalLines: true), Amount(charge.AmountMinor, field + ".amountMinor"));
    }

    private static PoojaSamagriItem Item(PoojaSamagriItem item, int index)
    {
        var field = $"samagri[{index}]";
        if (item is null) throw PoojaErrors.InvalidField(field);
        if (item.Quantity is { } quantity && (quantity is <= 0 or > PoojaLimits.MaxQuantity || decimal.Round(quantity, PoojaLimits.QuantityDecimals) != quantity)) throw PoojaErrors.InvalidField(field + ".quantity");
        var unit = Optional(item.Unit, field + ".unit", PoojaLimits.Unit);
        if (unit is not null && item.Quantity is null) throw PoojaErrors.InvalidField(field + ".quantity");
        if (!Enum.IsDefined(item.SuppliedBy)) throw PoojaErrors.InvalidField(field + ".suppliedBy");
        if (item.ProductId == Guid.Empty) throw PoojaErrors.InvalidField(field + ".productId");
        return new PoojaSamagriItem(Text(item.Name, field + ".name", PoojaLimits.Name), Optional(item.Description, field + ".description", PoojaLimits.PartDescription, severalLines: true), item.Quantity, unit, item.IsMandatory, item.SuppliedBy, item.ProductId);
    }

    private static long Amount(long amount, string field) => amount is >= 1 and <= PoojaLimits.MaxAmountMinor ? amount : throw PoojaErrors.InvalidField(field);

    private static int Order(int order) => order is >= 0 and <= PoojaLimits.MaxDisplayOrder ? order : throw PoojaErrors.InvalidField("displayOrder");

    private static List<string> Languages(IReadOnlyList<string>? languages)
    {
        if (languages is null || languages.Count == 0) return [];
        if (languages.Count > PanditInput.MaxLanguages) throw PoojaErrors.InvalidField("languages");
        var cleaned = languages.Select(language => Text(language, "languages", 40)).ToList();
        // They are stored in one column, separated by this character.
        return cleaned.Any(language => language.Contains('|', StringComparison.Ordinal)) || cleaned.Distinct(StringComparer.OrdinalIgnoreCase).Count() != cleaned.Count
            ? throw PoojaErrors.InvalidField("languages")
            : cleaned;
    }

    private static string Text(string? value, string field, int maxLength, bool severalLines = false) => Optional(value, field, maxLength, severalLines) ?? throw PoojaErrors.InvalidField(field);

    private static string? Optional(string? value, string field, int maxLength, bool severalLines = false) =>
        PanditInput.CheckText(value, maxLength, severalLines, () => PoojaErrors.InvalidField(field), field);
}
