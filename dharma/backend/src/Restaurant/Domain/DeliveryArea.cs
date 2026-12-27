namespace Dharma.Restaurant.Domain;

/// <summary>
/// The PIN codes to which an outlet delivers (doc 31 §4). The PIN code of its address is not one of them unless it is named. Without any, the outlet delivers
/// nowhere, whatever services it offers. No fee, no minimum order and no distance belong to it.
/// </summary>
public sealed class DeliveryArea
{
    public const string InvalidPostalCode = "pin_code_invalid";
    public const string RepeatedPostalCode = "pin_code_repeated";
    public const string TooManyPostalCodes = "delivery_area_too_large";
    public const int MaxPostalCodes = 200;
    public const int PostalCodeLength = 6;

    private readonly HashSet<string> codes;

    private DeliveryArea(IEnumerable<string> codes)
    {
        this.codes = new HashSet<string>(codes, StringComparer.Ordinal);
        PostalCodes = [.. this.codes.Order(StringComparer.Ordinal)];
    }

    public static DeliveryArea None { get; } = new([]);

    /// <summary>In ascending order.</summary>
    public IReadOnlyList<string> PostalCodes { get; }

    public bool Serves(string postalCode) => codes.Contains(postalCode);

    /// <summary>An Indian PIN code: six digits, the first one not 0. Only 0 to 9: char.IsDigit would also accept digits of other scripts.</summary>
    public static bool IsPostalCode(string? value) => value is { Length: PostalCodeLength } && value[0] != '0' && value.All(char.IsAsciiDigit);

    /// <summary>The whole area. The refusals name the position and never the value.</summary>
    public static DeliveryArea Create(IReadOnlyCollection<string?> postalCodes)
    {
        ArgumentNullException.ThrowIfNull(postalCodes);
        if (postalCodes.Count > MaxPostalCodes) throw new FoodRuleException(TooManyPostalCodes, $"An outlet delivers to at most {MaxPostalCodes} PIN codes.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var position = 0;
        foreach (var code in postalCodes)
        {
            position++;
            if (!IsPostalCode(code)) throw new FoodRuleException(InvalidPostalCode, $"Entry {position} is not a PIN code. A PIN code has {PostalCodeLength} digits and does not start with 0.");
            // Refused instead of ignored: a repeated entry is often a mistyped one.
            if (!seen.Add(code!)) throw new FoodRuleException(RepeatedPostalCode, $"Entry {position} repeats an earlier PIN code.");
        }
        return new DeliveryArea(seen);
    }

    /// <summary>From stored values, which the database has checked.</summary>
    public static DeliveryArea Restore(IEnumerable<string> postalCodes) => new(postalCodes);
}
