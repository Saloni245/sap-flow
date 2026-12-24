using System.Text.RegularExpressions;

namespace SapProject.Services;

public static partial class ODataDateParser
{
    [GeneratedRegex(@"^/Date\((-?\d+)([+-]\d{4})?\)/$")]
    private static partial Regex ODataDateRegex();

    public static DateTime? Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var match = ODataDateRegex().Match(raw.Trim());
        if (!match.Success)
            return DateTime.TryParse(raw, out var dt) ? DateTime.SpecifyKind(dt, DateTimeKind.Utc) : null;

        if (!long.TryParse(match.Groups[1].Value, out var ms))
            return null;

        return DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime;
    }

    public static string Format(DateTime utcDate)
    {
        var ms = new DateTimeOffset(DateTime.SpecifyKind(utcDate, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
        return $"/Date({ms})/";
    }
}

