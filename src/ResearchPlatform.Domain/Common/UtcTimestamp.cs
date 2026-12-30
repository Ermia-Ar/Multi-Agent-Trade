using System.Globalization;
using System.Text.RegularExpressions;
using ResearchPlatform.Domain.Exceptions;

namespace ResearchPlatform.Domain.Common;

/// <summary>
/// Strict UTC timestamp parsing, normalization, and canonical formatting helpers.
/// </summary>
public static partial class UtcTimestamp
{
    public const string CanonicalUtcFormat = "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'";

    // Uses \A and \z rather than ^ and $ so trailing newlines are rejected strictly.
    [GeneratedRegex(
        @"\A\d{4}-\d{2}-\d{2}[Tt]\d{2}:\d{2}:\d{2}(?:\.\d{1,7})?(?:[Zz]|[+-](?:[01]\d|2[0-3]):[0-5]\d)\z",
        RegexOptions.CultureInvariant)]
    private static partial Regex ExplicitOffsetIso8601Regex();

    /// <summary>
    /// Parses an ISO-8601 timestamp that includes an explicit UTC offset (<c>Z</c> or <c>±HH:MM</c>)
    /// and returns it normalized to UTC. Rejects missing, blank, naive, or malformed values.
    /// </summary>
    public static DateTimeOffset ParseExplicitOffsetUtc(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new InvalidTimestampException("Timestamp value cannot be null, empty, or whitespace.");
        }

        if (!ExplicitOffsetIso8601Regex().IsMatch(raw))
        {
            throw new InvalidTimestampException(
                $"Timestamp '{raw}' must be an ISO-8601 value with an explicit UTC offset ('Z' or '±HH:MM').");
        }

        if (!DateTimeOffset.TryParse(
                raw,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out var parsed))
        {
            throw new InvalidTimestampException($"Timestamp '{raw}' is not a valid calendar date/time or offset.");
        }

        return NormalizeUtc(parsed);
    }

    /// <summary>
    /// Formats a timestamp as fixed-width 28-character canonical UTC ISO-8601
    /// (<c>yyyy-MM-ddTHH:mm:ss.fffffffZ</c>) so lexicographical order matches <c>UtcTicks</c>.
    /// </summary>
    public static string FormatCanonicalUtc(DateTimeOffset value) =>
        NormalizeUtc(value).ToString(CanonicalUtcFormat, CultureInfo.InvariantCulture);

    /// <summary>
    /// Converts any <see cref="DateTimeOffset"/> to UTC (<c>Offset == TimeSpan.Zero</c>).
    /// </summary>
    public static DateTimeOffset NormalizeUtc(DateTimeOffset value) =>
        value.ToUniversalTime();

    /// <summary>
    /// Verifies that <paramref name="value"/> is already expressed in UTC (<c>Offset == TimeSpan.Zero</c>).
    /// Use <see cref="NormalizeUtc"/> when converting non-UTC explicit offsets.
    /// </summary>
    public static DateTimeOffset EnsureUtc(DateTimeOffset value)
    {
        if (value.Offset != TimeSpan.Zero)
        {
            throw new InvalidTimestampException(
                $"Timestamp '{value:O}' must have UTC offset +00:00, but had {value.Offset:c}.");
        }

        return value;
    }
}
