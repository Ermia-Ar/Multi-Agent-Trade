namespace ResearchPlatform.Domain.Common;

/// <summary>
/// Replaces known secret values in strings/logs with a redaction placeholder.
/// </summary>
public static class SecretRedactor
{
    public const string RedactedPlaceholder = "[REDACTED]";

    /// <summary>
    /// Replaces every non-empty secret value in <paramref name="input"/> with <c>[REDACTED]</c>.
    /// Longer secrets are redacted first to avoid leaking suffixes of overlapping values.
    /// </summary>
    public static string Redact(string input, IEnumerable<string?>? secrets)
    {
        if (string.IsNullOrEmpty(input) || secrets is null)
        {
            return input;
        }

        var orderedSecrets = secrets
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s!)
            .Distinct(StringComparer.Ordinal)
            .OrderByDescending(s => s.Length)
            .ThenBy(s => s, StringComparer.Ordinal)
            .ToArray();

        if (orderedSecrets.Length == 0)
        {
            return input;
        }

        var result = input;
        foreach (var secret in orderedSecrets)
        {
            result = result.Replace(secret, RedactedPlaceholder, StringComparison.Ordinal);
        }

        return result;
    }
}
