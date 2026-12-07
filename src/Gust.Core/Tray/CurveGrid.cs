using System.Globalization;
using Gust.Core.Control;
using Gust.Core.Settings;

namespace Gust.Core.Tray;

/// <summary>
/// The window's curve editor: turns the grid's text cells into curve points, or names the first problem in
/// plain English. Same rules as <see cref="SettingsValidator.ValidateCurve"/> (2–8 points, temperatures
/// 0–110 °C and rising, speeds 30–100%), with rows rising from top to bottom, so Apply never sends a curve
/// the service would refuse.
/// </summary>
public static class CurveGrid
{
    public const int MinRows = 2;
    public const int MaxRows = 8;

    /// <summary>Null when valid (then <paramref name="points"/> holds the rows in order); otherwise the reason, and no points.</summary>
    public static string? Parse(IReadOnlyList<(string? TempC, string? SpeedPercent)> rows, out IReadOnlyList<CurvePoint> points)
    {
        ArgumentNullException.ThrowIfNull(rows);
        points = [];
        if (rows.Count is < MinRows or > MaxRows) return $"The curve needs {MinRows} to {MaxRows} points; it has {rows.Count}.";

        var parsed = new List<CurvePoint>(rows.Count);
        for (var i = 0; i < rows.Count; i++)
        {
            var row = i + 1;
            if (!TryWhole(rows[i].TempC, out var temp)) return $"Row {row}: the temperature must be a whole number.";
            if (!TryWhole(rows[i].SpeedPercent, out var speed)) return $"Row {row}: the speed must be a whole number.";
            if (temp is < 0 or > 110) return $"Row {row}: the temperature must be 0 to 110 °C.";
            if (SettingsValidator.ValidateSpeed(speed) is not null) return $"Row {row}: the speed must be 30 to 100%.";
            if (i > 0 && temp <= parsed[i - 1].TempC) return $"Row {row}: each temperature must be higher than the row above.";
            parsed.Add(new CurvePoint(temp, speed));
        }

        // The service's own check, so a rule added there is never missed here.
        if (SettingsValidator.ValidateCurve(parsed) is { } bad) return $"The curve is not valid: {bad}.";
        points = parsed;
        return null;
    }

    private static bool TryWhole(string? text, out int value) =>
        int.TryParse(text?.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
}
