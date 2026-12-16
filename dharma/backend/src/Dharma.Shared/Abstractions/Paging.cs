namespace Dharma.SharedKernel.Abstractions;

/// <summary>Validation shared by the paged list queries.</summary>
public static class Paging
{
    /// <summary>The 400 detail when <see cref="OffsetFits"/> is false.</summary>
    public const string PageTooLargeMessage = "Use a smaller page number.";

    /// <summary>
    /// Whether the rows before the page, (page − 1) × pageSize, can be counted in the 32-bit integer
    /// the stores skip by. A larger product would overflow to a negative offset (a database error) or
    /// wrap to a small positive one (rows from the wrong page). Check page ≥ 1 and pageSize ≥ 1 first.
    /// </summary>
    public static bool OffsetFits(int page, int pageSize) => (long)(page - 1) * pageSize <= int.MaxValue;
}
