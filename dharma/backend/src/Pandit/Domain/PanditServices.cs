namespace Dharma.Pandit.Domain;

/// <summary>
/// The PIN codes to which a Pandit comes. Without any, the Pandit comes nowhere. The city of the profile plays no part, and no distance is worked out.
/// The rules are those of the delivery areas of food; the module rules do not allow sharing the code.
/// </summary>
public sealed class ServiceArea
{
    public const string InvalidPostalCode = "pin_code_invalid";
    public const string RepeatedPostalCode = "pin_code_repeated";
    public const string TooManyPostalCodes = "service_area_too_large";
    public const int MaxPostalCodes = 200;

    private ServiceArea(IEnumerable<string> codes) => PostalCodes = Array.AsReadOnly(codes.Order(StringComparer.Ordinal).ToArray());

    public static ServiceArea None { get; } = new([]);

    /// <summary>In ascending order.</summary>
    public IReadOnlyList<string> PostalCodes { get; }

    public bool Serves(string postalCode) => PostalCodes.Contains(postalCode);

    public bool SameAs(ServiceArea other) => other is not null && PostalCodes.SequenceEqual(other.PostalCodes);

    /// <summary>An Indian PIN code: six digits, the first one not 0. Only 0 to 9: char.IsDigit would also accept digits of other scripts.</summary>
    public static bool IsPostalCode(string? value) => value is { Length: 6 } && value[0] != '0' && value.All(char.IsAsciiDigit);

    /// <summary>The whole area. The refusals name the position and never the value.</summary>
    public static ServiceArea Create(IReadOnlyCollection<string?> postalCodes)
    {
        ArgumentNullException.ThrowIfNull(postalCodes);
        if (postalCodes.Count > MaxPostalCodes) throw new PanditRuleException(TooManyPostalCodes, $"A Pandit serves at most {MaxPostalCodes} PIN codes.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var position = 0;
        foreach (var code in postalCodes)
        {
            position++;
            if (!IsPostalCode(code)) throw new PanditRuleException(InvalidPostalCode, $"Entry {position} is not a PIN code. A PIN code has 6 digits and does not start with 0.");
            // Refused instead of ignored: a repeated entry is often a mistyped one.
            if (!seen.Add(code!)) throw new PanditRuleException(RepeatedPostalCode, $"Entry {position} repeats an earlier PIN code.");
        }
        return new ServiceArea(seen);
    }

    /// <summary>From stored values, which the database has checked.</summary>
    public static ServiceArea Restore(IEnumerable<string> postalCodes) => new(postalCodes);
}

/// <summary>The Poojas that a Pandit performs. Whether customers can see one of them is not part of it.</summary>
public sealed class PerformedPoojas
{
    public const string Invalid = "schedule_poojas_invalid";
    public const int MaxPoojas = 200;

    private PerformedPoojas(IEnumerable<Guid> ids) => Ids = Array.AsReadOnly(ids.Order().ToArray());

    public static PerformedPoojas None { get; } = new([]);

    /// <summary>In ascending order.</summary>
    public IReadOnlyList<Guid> Ids { get; }

    public bool Includes(Guid poojaId) => Ids.Contains(poojaId);

    public bool SameAs(PerformedPoojas other) => other is not null && Ids.SequenceEqual(other.Ids);

    /// <summary>All of them. Whether they exist is checked where the catalogue is known.</summary>
    public static PerformedPoojas Create(IReadOnlyCollection<Guid> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Count > MaxPoojas) throw new PanditRuleException(Invalid, $"A Pandit performs at most {MaxPoojas} Poojas.");
        if (ids.Contains(Guid.Empty) || ids.Distinct().Count() != ids.Count) throw new PanditRuleException(Invalid, "Name each Pooja once.");
        return new PerformedPoojas(ids);
    }

    /// <summary>From stored values.</summary>
    public static PerformedPoojas Restore(IEnumerable<Guid> ids) => new(ids);
}
