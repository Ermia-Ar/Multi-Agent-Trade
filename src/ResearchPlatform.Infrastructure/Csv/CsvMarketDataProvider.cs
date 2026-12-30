using System.Globalization;
using System.Text;
using ResearchPlatform.Application.Ports;
using ResearchPlatform.Domain.Common;
using ResearchPlatform.Domain.Entities;

namespace ResearchPlatform.Infrastructure.Csv;

/// <summary>
/// Reads daily market bar revisions from an RFC-4180 CSV file with strict UTC-offset timestamps.
/// </summary>
public sealed class CsvMarketDataProvider : IMarketDataProvider
{
    private const string DateFormat = "yyyy-MM-dd";
    private const NumberStyles DecimalStyle = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
    private const NumberStyles IntegerStyle = NumberStyles.AllowLeadingSign;

    private static readonly string[] ExpectedHeaders =
    [
        "symbol",
        "date",
        "open",
        "high",
        "low",
        "close",
        "volume",
        "adjusted_close",
        "available_at",
        "source"
    ];

    private readonly string _filePath;

    public CsvMarketDataProvider(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("CSV file path cannot be null, empty, or whitespace.", nameof(filePath));
        }

        _filePath = filePath;
    }

    public async Task<IReadOnlyList<MarketBar>> ReadBarsAsync(CancellationToken ct = default)
    {
        var content = await File.ReadAllTextAsync(_filePath, Encoding.UTF8, ct).ConfigureAwait(false);
        var rows = Rfc4180CsvParser.Parse(content);
        if (rows.Count == 0)
        {
            throw new FormatException($"Market bars CSV '{_filePath}' is empty; expected header row [{string.Join(",", ExpectedHeaders)}].");
        }

        var header = rows[0];
        ValidateHeader(header);

        var bars = new List<MarketBar>(rows.Count - 1);
        for (var i = 1; i < rows.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var row = rows[i];

            if (row.Fields.Count != ExpectedHeaders.Length)
            {
                throw new FormatException(
                    $"Market bars CSV '{_filePath}' row {row.RowNumber} (line {row.StartLineNumber}): " +
                    $"expected {ExpectedHeaders.Length} columns, but found {row.Fields.Count}.");
            }

            var symbol = row.Fields[0];
            var date = ParseDate(row.Fields[1], row);
            var open = ParseDecimal(row.Fields[2], "open", row);
            var high = ParseDecimal(row.Fields[3], "high", row);
            var low = ParseDecimal(row.Fields[4], "low", row);
            var close = ParseDecimal(row.Fields[5], "close", row);
            var volume = ParseInt64(row.Fields[6], "volume", row);
            var adjustedClose = ParseDecimal(row.Fields[7], "adjusted_close", row);
            var availableAtUtc = UtcTimestamp.ParseExplicitOffsetUtc(row.Fields[8]);
            var source = row.Fields[9];

            bars.Add(new MarketBar(symbol, date, open, high, low, close, volume, adjustedClose, availableAtUtc, source));
        }

        return bars;
    }

    private void ValidateHeader(CsvRow header)
    {
        var trimmed = header.Fields.Select(f => f.Trim()).ToArray();
        if (!trimmed.Contains("available_at", StringComparer.Ordinal))
        {
            throw new FormatException(
                $"Market bars CSV '{_filePath}' header on line {header.StartLineNumber} is missing required column 'available_at'.");
        }

        Rfc4180CsvParser.ValidateHeaderAndGetRowCountGuard(header, ExpectedHeaders, $"Market bars CSV '{_filePath}'");
    }

    private DateOnly ParseDate(string raw, CsvRow row)
    {
        if (!DateOnly.TryParseExact(raw.Trim(), DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            throw new FormatException(
                $"Market bars CSV '{_filePath}' row {row.RowNumber} (line {row.StartLineNumber}): " +
                $"invalid date '{raw}'; expected format '{DateFormat}'.");
        }

        return date;
    }

    private decimal ParseDecimal(string raw, string column, CsvRow row)
    {
        if (!decimal.TryParse(raw.Trim(), DecimalStyle, CultureInfo.InvariantCulture, out var value))
        {
            throw new FormatException(
                $"Market bars CSV '{_filePath}' row {row.RowNumber} (line {row.StartLineNumber}): " +
                $"invalid decimal '{raw}' in column '{column}'.");
        }

        return value;
    }

    private long ParseInt64(string raw, string column, CsvRow row)
    {
        if (!long.TryParse(raw.Trim(), IntegerStyle, CultureInfo.InvariantCulture, out var value))
        {
            throw new FormatException(
                $"Market bars CSV '{_filePath}' row {row.RowNumber} (line {row.StartLineNumber}): " +
                $"invalid integer '{raw}' in column '{column}'.");
        }

        return value;
    }
}
