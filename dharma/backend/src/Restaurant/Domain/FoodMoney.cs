using System.Globalization;

namespace Dharma.Restaurant.Domain;

/// <summary>
/// An amount of the food domain in paise: ₹249.00 is 24900. Never negative, and always INR, so two amounts cannot have different currencies.
/// Retail amounts stay <see cref="decimal"/> rupees. There is deliberately no conversion operator: the only ways across are
/// <see cref="FromRupees"/> and <see cref="ToRupees"/>.
/// </summary>
public readonly record struct FoodMoney : IComparable<FoodMoney>
{
    public const string Currency = "INR";
    public const int MinorUnitsPerRupee = 100;

    private FoodMoney(long minorUnits) => MinorUnits = minorUnits;

    /// <summary>Paise. The default value of this type is a valid zero.</summary>
    public long MinorUnits { get; }

    public static FoodMoney Zero => default;

    public static FoodMoney FromMinorUnits(long minorUnits)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(minorUnits);
        return new FoodMoney(minorUnits);
    }

    /// <summary>For amounts that arrive with their currency, for example from storage. Only the exact code is accepted.</summary>
    public static FoodMoney FromMinorUnits(long minorUnits, string currency)
    {
        if (!string.Equals(currency, Currency, StringComparison.Ordinal)) throw new ArgumentException($"Food amounts must use {Currency}.", nameof(currency));
        return FromMinorUnits(minorUnits);
    }

    /// <summary>Refuses fractions of a paisa instead of rounding them.</summary>
    /// <exception cref="OverflowException">The amount does not fit.</exception>
    public static FoodMoney FromRupees(decimal rupees)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(rupees);
        var minorUnits = rupees * MinorUnitsPerRupee;
        if (decimal.Truncate(minorUnits) != minorUnits) throw new ArgumentException("An amount cannot have fractions of a paisa.", nameof(rupees));
        return new FoodMoney(decimal.ToInt64(minorUnits));
    }

    /// <summary>Rupees with exactly two decimals.</summary>
    public decimal ToRupees() => new(unchecked((int)MinorUnits), unchecked((int)(MinorUnits >> 32)), 0, isNegative: false, scale: 2);

    /// <exception cref="OverflowException">The sum does not fit.</exception>
    public FoodMoney Add(FoodMoney other) => new(checked(MinorUnits + other.MinorUnits));

    /// <exception cref="InvalidOperationException">The result would be negative.</exception>
    public FoodMoney Subtract(FoodMoney other) =>
        other.MinorUnits > MinorUnits ? throw new InvalidOperationException("An amount cannot become negative.") : new FoodMoney(MinorUnits - other.MinorUnits);

    /// <summary>The price of several equal units.</summary>
    /// <exception cref="OverflowException">The product does not fit.</exception>
    public FoodMoney Multiply(int quantity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(quantity);
        return new FoodMoney(checked(MinorUnits * quantity));
    }

    public static FoodMoney operator +(FoodMoney left, FoodMoney right) => left.Add(right);
    public static FoodMoney operator -(FoodMoney left, FoodMoney right) => left.Subtract(right);
    public static FoodMoney operator *(FoodMoney amount, int quantity) => amount.Multiply(quantity);
    public static bool operator <(FoodMoney left, FoodMoney right) => left.MinorUnits < right.MinorUnits;
    public static bool operator >(FoodMoney left, FoodMoney right) => left.MinorUnits > right.MinorUnits;
    public static bool operator <=(FoodMoney left, FoodMoney right) => left.MinorUnits <= right.MinorUnits;
    public static bool operator >=(FoodMoney left, FoodMoney right) => left.MinorUnits >= right.MinorUnits;

    public int CompareTo(FoodMoney other) => MinorUnits.CompareTo(other.MinorUnits);

    /// <summary>For logs and diagnostics, the same in every culture: <c>INR 249.00</c>. Clients format prices themselves.</summary>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Currency} {ToRupees():0.00}");
}
