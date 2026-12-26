using MaxPlanner.Domain.Values;

namespace MaxPlanner.Presentation.Common.Dialogs;

/// <summary>
/// The editable values of an editor draft by stable field key (for example <c>Subtitle</c>), compared one by
/// one to tell whether the draft is dirty and which fields a conflict review lists (design §5.10).
/// </summary>
/// <remarks>Values must have value equality (strings, IDs, dates, records).</remarks>
internal sealed class DraftSnapshot
{
    private readonly Dictionary<string, object?> _values;

    public DraftSnapshot(IReadOnlyList<(string Key, object? Value)> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        Keys = [.. values.Select(v => v.Key)];
        _values = values.ToDictionary(v => v.Key, v => v.Value, StringComparer.Ordinal);
    }

    /// <summary>The field keys in form order.</summary>
    public IReadOnlyList<string> Keys { get; }

    public object? this[string key] => _values[key];

    public bool SameAs(DraftSnapshot other, string key) => Equals(_values[key], other._values[key]);

    public bool SameAs(DraftSnapshot other) => Keys.All(k => SameAs(other, k));

    public override bool Equals(object? obj) => obj is DraftSnapshot other && SameAs(other);

    public override int GetHashCode()
    {
        var hash = default(HashCode);
        foreach (var key in Keys)
        {
            hash.Add(_values[key]);
        }

        return hash.ToHashCode();
    }
}

/// <summary>Date conversions shared by the editors' <c>CalendarDatePicker</c>s (B-04, T-05).</summary>
internal static class DraftDates
{
    public static DateTimeOffset? ToPicker(DateOnly? date) => date is { } d ? new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue)) : null;

    // The picker's local date component is the calendar day; converting through UTC could shift it (T-05).
    public static DateOnly? FromPicker(DateTimeOffset? value) => value is { } v ? DateOnly.FromDateTime(v.DateTime) : null;

    /// <summary>
    /// B-04: a date the user did not touch sends no intent, so automation may fill or replace it on a
    /// transition; an edited date is set and a cleared one is cleared, and automation must respect both in
    /// this save. Clearing and then picking the original date again still counts as an edit.
    /// </summary>
    public static DateIntent Intent(DateOnly? draft, DateOnly? based, bool cleared) =>
        draft != based || cleared ? (draft is { } d ? DateIntent.Set(d) : DateIntent.Cleared)
        : DateIntent.Unchanged;

    /// <summary>
    /// Conflict review (design §5.10): whether a date's explicit-clear mark survives reloading the saved record under
    /// the draft. It does when the user kept their date, or when their date equals the saved one (no row to choose,
    /// but the clear, or a clear and re-pick, is still their explicit intent for B-04); taking the saved date drops it.
    /// </summary>
    /// <param name="wasCleared">The draft's mark before the reload.</param>
    /// <param name="isKept">The user kept their value of this date.</param>
    /// <param name="mine">The draft's date.</param>
    /// <param name="saved">The saved record's date.</param>
    public static bool KeepsClear(bool wasCleared, bool isKept, DateOnly? mine, DateOnly? saved) =>
        wasCleared && (isKept || mine == saved);
}
