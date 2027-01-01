using System.Globalization;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Pandit.Application;

/// <summary>
/// A complete list inside an audit record. One value of a record holds 500 characters and is cut off after that without a word, so the list is spread
/// over as many values as it needs: <c>serviceArea.count</c>, <c>serviceArea.01</c>, <c>serviceArea.02</c> and so on. The count proves on reading that
/// nothing is missing.
/// </summary>
internal static class RecordedList
{
    private const string Separator = ", ";

    public static void Write(Dictionary<string, string?> values, string name, IEnumerable<string> items)
    {
        var (parts, count) = (new List<string>(), 0);
        foreach (var item in items)
        {
            if (item.Length is 0 or > AuditRedaction.MaxValueLength || item.Contains(Separator, StringComparison.Ordinal)) throw new ArgumentException("An item must fit into one value.", nameof(items));
            if (parts.Count > 0 && parts[^1].Length + Separator.Length + item.Length <= AuditRedaction.MaxValueLength) parts[^1] += Separator + item;
            else parts.Add(item);
            count++;
        }
        values.Add(name + ".count", count.ToString(CultureInfo.InvariantCulture));
        for (var index = 0; index < parts.Count; index++) values.Add(Key(name, index), parts[index]);
    }

    /// <summary>Null if the record has no such list, or not all of it. A part is never passed off as the whole.</summary>
    public static IReadOnlyList<string>? Read(IReadOnlyDictionary<string, string?> values, string name)
    {
        if (!values.TryGetValue(name + ".count", out var text) || !int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var count)) return null;
        var items = new List<string>();
        for (var index = 0; values.TryGetValue(Key(name, index), out var part) && part is not null; index++) items.AddRange(part.Split(Separator));
        return items.Count == count ? items : null;
    }

    private static string Key(string name, int index) => string.Create(CultureInfo.InvariantCulture, $"{name}.{index + 1:00}");
}
