using System.Globalization;
using System.Text.RegularExpressions;

namespace Syncyapper.Services;

/// <summary>
/// Parses combat power the way players type it: "209.1k", "209,1k", "209.1", "209,1", "209100", "1.2m".
/// Without a suffix, values below Profile:CombatPowerThousandsBelow are read as thousands (209.1 → 209 100).
/// </summary>
public static partial class CombatPower
{
    [GeneratedRegex(@"^(?<num>\d+(?:[.,]\d+)?)\s*(?<suffix>[kKmM])?$")]
    private static partial Regex Pattern();

    [GeneratedRegex(@"[\s\p{Zs}']")]
    private static partial Regex Separators();

    public static bool TryParse(string? input, int thousandsBelow, out int value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(input)) return false;

        var text = Separators().Replace(input.Trim(), "");
        if (Regex.IsMatch(text, @"^\d{1,3}([.,]\d{3})+$") && !Regex.IsMatch(text, @"^\d{1,3}[.,]\d{3}$"))
            text = text.Replace(".", "").Replace(",", "");

        var m = Pattern().Match(text);
        if (!m.Success) return false;

        if (!decimal.TryParse(m.Groups["num"].Value.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number))
            return false;

        var multiplier = m.Groups["suffix"].Value.ToLowerInvariant() switch
        {
            "k" => 1_000m,
            "m" => 1_000_000m,
            _ => number < thousandsBelow ? 1_000m : 1m
        };

        var result = Math.Round(number * multiplier, MidpointRounding.AwayFromZero);
        if (result > int.MaxValue) return false;
        value = (int)result;
        return true;
    }

    /// <summary>209100 → "209.1k", 1250000 → "1.25m", 950 → "950".</summary>
    /// <summary>" · CP 209.1k", or nothing when the user keeps it private.</summary>
    public static string Suffix(int? value) => value is { } cp ? $" · CP {Format(cp)}" : "";

    public static string Format(int value) => value switch
    {
        >= 1_000_000 => (value / 1_000_000m).ToString("0.##", CultureInfo.InvariantCulture) + "m",
        >= 1_000 => (value / 1_000m).ToString("0.#", CultureInfo.InvariantCulture) + "k",
        _ => value.ToString(CultureInfo.InvariantCulture)
    };
}
