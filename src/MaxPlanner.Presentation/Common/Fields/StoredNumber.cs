using System.Globalization;

namespace MaxPlanner.Presentation.Common.Fields;

/// <summary>
/// The stored decimal behind a number box (B-11). A NumberBox edits a double and writes back the 15 significant digits it
/// shows as soon as focus leaves it, so a longer stored number would be rounded without an edit. While the box still
/// holds the loaded number, in either form, the stored decimal is the value; anything else is what the user entered.
/// </summary>
internal sealed class StoredNumber
{
    private decimal? _stored;
    private double _asDouble = double.NaN;
    private double _asShown = double.NaN;

    /// <summary>Remembers <paramref name="stored"/> and returns what the box starts with; NaN is empty, as the box reports it.</summary>
    public double Load(decimal? stored)
    {
        _stored = stored;
        _asDouble = stored is { } value ? (double)value : double.NaN;
        _asShown = double.Parse(_asDouble.ToString("G15", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        return _asDouble;
    }

    /// <summary>The value of a box that holds <paramref name="shown"/>; null when it is empty.</summary>
    /// <returns>False when the number does not fit a decimal.</returns>
    public bool TryGet(double shown, out decimal? value)
    {
        value = null;
        if (double.IsNaN(shown))
        {
            return true;
        }

        if (_stored is not null && (shown.Equals(_asDouble) || shown.Equals(_asShown)))
        {
            value = _stored;
            return true;
        }

        // (double)decimal.MaxValue rounds up to a number a decimal cannot hold.
        if (double.IsInfinity(shown) || Math.Abs(shown) >= (double)decimal.MaxValue)
        {
            return false;
        }

        value = (decimal)shown;
        return true;
    }

    /// <summary>A comparable form of a box's value: equal numbers compare equal whatever their trailing zeros.</summary>
    public string Signature(double shown) =>
        TryGet(shown, out var value) ? SignatureOf(value) : shown.ToString("R", CultureInfo.InvariantCulture);

    /// <summary>The <see cref="Signature"/> of a stored value once loaded.</summary>
    public static string SignatureOf(decimal? value) => value?.ToString("G29", CultureInfo.InvariantCulture) ?? string.Empty;
}
