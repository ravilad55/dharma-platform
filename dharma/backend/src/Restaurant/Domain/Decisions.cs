namespace Dharma.Restaurant.Domain;

/// <summary>Who asks for a change. Which person that is, is decided by <see cref="FoodAccess"/> and by the API.</summary>
public enum FoodActor
{
    Administrator = 1,
    Owner = 2,
    Manager = 3,
    KitchenStaff = 4
}

/// <summary>The signed-in user behind a decision, with the part in which they act.</summary>
public readonly record struct ActingUser(FoodActor Actor, Guid UserId)
{
    internal Guid RequireId() => UserId != Guid.Empty ? UserId : throw new InvalidOperationException("A decision needs the user who makes it.");
}

public enum RejectionReason
{
    NotVegetarian = 1,
    LicenceInvalid = 2,
    DocumentsIncomplete = 3,
    DuplicateApplication = 4,
    NotEligible = 5,
    /// <summary>Needs an internal note.</summary>
    Other = 6
}

public enum ArchiveReason
{
    /// <summary>The applicant gave up before a decision.</summary>
    Withdrawn = 1,
    /// <summary>The application had been rejected.</summary>
    Rejected = 2,
    BusinessClosed = 3,
    /// <summary>Needs an internal note.</summary>
    Other = 4
}

/// <summary>Spelled out, so that renaming an enum member can never change what is stored or what clients receive.</summary>
public static class DecisionCodes
{
    public static string Of(RejectionReason reason) => reason switch
    {
        RejectionReason.NotVegetarian => "not_vegetarian",
        RejectionReason.LicenceInvalid => "licence_invalid",
        RejectionReason.DocumentsIncomplete => "documents_incomplete",
        RejectionReason.DuplicateApplication => "duplicate_application",
        RejectionReason.NotEligible => "not_eligible",
        RejectionReason.Other => "other",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "Unknown rejection reason.")
    };

    public static string Of(ArchiveReason reason) => reason switch
    {
        ArchiveReason.Withdrawn => "withdrawn",
        ArchiveReason.Rejected => "rejected",
        ArchiveReason.BusinessClosed => "business_closed",
        ArchiveReason.Other => "other",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "Unknown archive reason.")
    };

    internal static T Parse<T>(string code, Func<T, string> codeOf) where T : struct, Enum =>
        Enum.GetValues<T>().Where(reason => codeOf(reason) == code).Cast<T?>().SingleOrDefault()
        ?? throw new InvalidOperationException($"The stored code is no {typeof(T).Name}.");
}

/// <summary>The internal note of a decision. Only administrators may see it; a partner sees the reason code.</summary>
public static class InternalNote
{
    public const int MaxLength = 500;
    public const string Required = "internal_note_required";
    public const string TooLong = "internal_note_too_long";

    /// <summary>Trimmed; blank text counts as no note.</summary>
    internal static string? Accept(string? note, bool required)
    {
        note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (note is null && required) throw new FoodRuleException(Required, "The reason \"other\" needs an internal note.");
        if (note?.Length > MaxLength) throw new FoodRuleException(TooLong, $"An internal note has at most {MaxLength} characters.");
        return note;
    }
}

/// <summary>Why, when and by whom an application was refused. It is never changed or removed.</summary>
public sealed record BusinessRejection
{
    internal BusinessRejection(RejectionReason reason, string? note, ActingUser by, DateTimeOffset at)
    {
        Code = DecisionCodes.Of(reason);
        Reason = reason;
        Note = InternalNote.Accept(note, required: reason == RejectionReason.Other);
        RejectedByUserId = by.RequireId();
        RejectedAtUtc = at.ToUniversalTime();
    }

    /// <summary>From stored values. The rules are checked again.</summary>
    public static BusinessRejection Restore(string code, string? note, Guid rejectedByUserId, DateTimeOffset at) =>
        new(DecisionCodes.Parse<RejectionReason>(code, DecisionCodes.Of), note, new ActingUser(FoodActor.Administrator, rejectedByUserId), at);

    public RejectionReason Reason { get; }
    public string Code { get; }
    /// <summary>For administrators only.</summary>
    public string? Note { get; }
    public Guid RejectedByUserId { get; }
    public DateTimeOffset RejectedAtUtc { get; }
}

/// <summary>Why, when and by whom a business or an outlet was put away for good. It says nothing about the status, which stays as it was.</summary>
public sealed record ArchiveEntry
{
    internal ArchiveEntry(ArchiveReason reason, string? note, ActingUser by, DateTimeOffset at)
    {
        Code = DecisionCodes.Of(reason);
        Reason = reason;
        Note = InternalNote.Accept(note, required: reason == ArchiveReason.Other);
        ArchivedByUserId = by.RequireId();
        ArchivedAtUtc = at.ToUniversalTime();
    }

    /// <summary>From stored values. The rules are checked again.</summary>
    public static ArchiveEntry Restore(string code, string? note, Guid archivedByUserId, DateTimeOffset at) =>
        new(DecisionCodes.Parse<ArchiveReason>(code, DecisionCodes.Of), note, new ActingUser(FoodActor.Administrator, archivedByUserId), at);

    public ArchiveReason Reason { get; }
    public string Code { get; }
    /// <summary>For administrators only.</summary>
    public string? Note { get; }
    public Guid ArchivedByUserId { get; }
    public DateTimeOffset ArchivedAtUtc { get; }
}
