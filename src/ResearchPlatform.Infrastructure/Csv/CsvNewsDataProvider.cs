using System.Text;
using ResearchPlatform.Application.Ports;
using ResearchPlatform.Domain.Common;
using ResearchPlatform.Domain.Entities;

namespace ResearchPlatform.Infrastructure.Csv;

/// <summary>
/// Reads news item revisions from an RFC-4180 CSV file with strict UTC-offset timestamps.
/// Rejects any caller-supplied <c>content_hash</c> column because hashes are always system-computed.
/// </summary>
public sealed class CsvNewsDataProvider : INewsDataProvider
{
    private static readonly string[] ExpectedHeaders =
    [
        "id",
        "published_at",
        "available_at",
        "source",
        "symbols",
        "title",
        "content",
        "url"
    ];

    private readonly string _filePath;

    public CsvNewsDataProvider(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("CSV file path cannot be null, empty, or whitespace.", nameof(filePath));
        }

        _filePath = filePath;
    }

    public async Task<IReadOnlyList<NewsItem>> ReadNewsAsync(CancellationToken ct = default)
    {
        var content = await File.ReadAllTextAsync(_filePath, Encoding.UTF8, ct).ConfigureAwait(false);
        var rows = Rfc4180CsvParser.Parse(content);
        if (rows.Count == 0)
        {
            throw new FormatException($"News CSV '{_filePath}' is empty; expected header row [{string.Join(",", ExpectedHeaders)}].");
        }

        var header = rows[0];
        ValidateHeader(header);

        var items = new List<NewsItem>(rows.Count - 1);
        for (var i = 1; i < rows.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var row = rows[i];

            if (row.Fields.Count != ExpectedHeaders.Length)
            {
                throw new FormatException(
                    $"News CSV '{_filePath}' row {row.RowNumber} (line {row.StartLineNumber}): " +
                    $"expected {ExpectedHeaders.Length} columns, but found {row.Fields.Count}.");
            }

            var id = row.Fields[0];
            var publishedAtUtc = UtcTimestamp.ParseExplicitOffsetUtc(row.Fields[1]);
            var availableAtUtc = UtcTimestamp.ParseExplicitOffsetUtc(row.Fields[2]);
            var source = row.Fields[3];
            var symbols = row.Fields[4].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var title = row.Fields[5];
            var body = row.Fields[6];
            var url = string.IsNullOrWhiteSpace(row.Fields[7]) ? null : row.Fields[7];

            items.Add(new NewsItem(id, publishedAtUtc, availableAtUtc, source, symbols, title, body, url));
        }

        return items;
    }

    private void ValidateHeader(CsvRow header)
    {
        var trimmed = header.Fields.Select(f => f.Trim()).ToArray();

        if (trimmed.Contains("content_hash", StringComparer.OrdinalIgnoreCase))
        {
            throw new FormatException(
                $"News CSV '{_filePath}' header on line {header.StartLineNumber} contains disallowed column 'content_hash'; " +
                "content_hash is always system-computed.");
        }

        if (!trimmed.Contains("available_at", StringComparer.Ordinal))
        {
            throw new FormatException(
                $"News CSV '{_filePath}' header on line {header.StartLineNumber} is missing required column 'available_at'.");
        }

        if (!trimmed.Contains("published_at", StringComparer.Ordinal))
        {
            throw new FormatException(
                $"News CSV '{_filePath}' header on line {header.StartLineNumber} is missing required column 'published_at'.");
        }

        Rfc4180CsvParser.ValidateHeaderAndGetRowCountGuard(header, ExpectedHeaders, $"News CSV '{_filePath}'");
    }
}
