using System.Text.RegularExpressions;

namespace Dharma.Pandit.Domain;

/// <summary>Spelled out, so that renaming an enum member can never change what is stored or what clients receive.</summary>
public static class PanditCodes
{
    public const string Other = "other";

    public static string Of(ProviderStatus status) => status switch
    {
        ProviderStatus.Inactive => "inactive",
        ProviderStatus.Active => "active",
        _ => throw Unknown(nameof(status), status)
    };

    public static string Of(VerificationStatus status) => status switch
    {
        VerificationStatus.Pending => "pending",
        VerificationStatus.Verified => "verified",
        VerificationStatus.Rejected => "rejected",
        VerificationStatus.Revoked => "revoked",
        _ => throw Unknown(nameof(status), status)
    };

    public static string Of(VerificationCheck check) => check switch
    {
        VerificationCheck.IdentitySeen => "identity_seen",
        VerificationCheck.PhoneConfirmed => "phone_confirmed",
        VerificationCheck.ConversationHeld => "conversation_held",
        VerificationCheck.ReferenceContacted => "reference_contacted",
        _ => throw Unknown(nameof(check), check)
    };

    public static string Of(DeactivationReason reason) => reason switch
    {
        DeactivationReason.RequestedByPandit => "requested_by_pandit",
        DeactivationReason.QualityConcern => "quality_concern",
        DeactivationReason.Other => Other,
        _ => throw Unknown(nameof(reason), reason)
    };

    public static string Of(VerificationRejectionReason reason) => reason switch
    {
        VerificationRejectionReason.IdentityNotConfirmed => "identity_not_confirmed",
        VerificationRejectionReason.PhoneNotConfirmed => "phone_not_confirmed",
        VerificationRejectionReason.ConversationNotSatisfactory => "conversation_not_satisfactory",
        VerificationRejectionReason.ReferenceNotConfirmed => "reference_not_confirmed",
        VerificationRejectionReason.Other => Other,
        _ => throw Unknown(nameof(reason), reason)
    };

    public static string Of(VerificationRevocationReason reason) => reason switch
    {
        VerificationRevocationReason.InformationIncorrect => "information_incorrect",
        VerificationRevocationReason.QualityConcern => "quality_concern",
        VerificationRevocationReason.RequestedByPandit => "requested_by_pandit",
        VerificationRevocationReason.Other => Other,
        _ => throw Unknown(nameof(reason), reason)
    };

    /// <summary>Null for an unknown code. Codes are compared exactly.</summary>
    public static T? Find<T>(string? code, Func<T, string> codeOf) where T : struct, Enum =>
        Enum.GetValues<T>().Where(value => codeOf(value) == code).Cast<T?>().SingleOrDefault();

    private static ArgumentOutOfRangeException Unknown(string name, Enum value) => new(name, value, "Unknown value.");
}

/// <summary>The internal note of a decision. Only administrators may see it.</summary>
public static class PanditNote
{
    public const int MaxLength = 500;
    public const string Required = "internal_note_required";
    public const string TooLong = "internal_note_too_long";

    /// <summary>Trimmed; blank text counts as no note.</summary>
    internal static string? Accept(string? note, bool required)
    {
        note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (note is null && required) throw new PanditRuleException(Required, "The reason \"other\" needs an internal note.");
        if (note?.Length > MaxLength) throw new PanditRuleException(TooLong, $"An internal note has at most {MaxLength} characters.");
        return note;
    }
}

/// <summary>Numbers of identity documents that must not get into any text. The numbers of an Aadhaar card, a PAN card and similar ones.</summary>
public static partial class IdentityNumbers
{
    /// <summary>Whether the text may hold one, in digits of any script and however its groups are separated.</summary>
    public static bool AreIn(string text) => TwelveDigits().IsMatch(text) || PermanentAccountNumber().IsMatch(text);

    // Letters end a run, everything else is a separator.
    [GeneratedRegex(@"(?:\d[^\p{L}\d]{0,3}){12}")]
    private static partial Regex TwelveDigits();

    [GeneratedRegex(@"(?<![A-Za-z0-9])[A-Za-z]{5}[\s-]?[0-9]{4}[\s-]?[A-Za-z](?![A-Za-z0-9])")]
    private static partial Regex PermanentAccountNumber();
}

internal static class PanditRules
{
    public static Guid RequireUser(Guid userId) => userId != Guid.Empty ? userId : throw new InvalidOperationException("A decision needs the user who makes it.");
}
