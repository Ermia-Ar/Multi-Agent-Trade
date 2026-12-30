using System.Text;

namespace ResearchPlatform.Infrastructure.Csv;

/// <summary>
/// Represents a parsed logical CSV row along with its 1-based row and physical starting line numbers.
/// </summary>
internal sealed record CsvRow(int RowNumber, int StartLineNumber, IReadOnlyList<string> Fields);

/// <summary>
/// Strict RFC-4180 CSV parser supporting quoted fields, embedded commas, escaped double quotes (<c>""</c>),
/// CRLF/LF/CR newlines, multiline quoted fields, UTF-8 BOM stripping, and skipping blank lines.
/// </summary>
internal static class Rfc4180CsvParser
{
    public static IReadOnlyList<CsvRow> Parse(string content)
    {
        ArgumentNullException.ThrowIfNull(content);

        if (content.Length > 0 && content[0] == '\uFEFF')
        {
            content = content[1..];
        }

        var rows = new List<CsvRow>();
        var fields = new List<string>();
        var field = new StringBuilder();

        var index = 0;
        var length = content.Length;
        var lineNumber = 1;
        var rowNumber = 1;
        var rowStartLine = 1;

        var inQuotes = false;
        var fieldStarted = false;
        var justClosedQuote = false;
        var rowHasContent = false;

        while (index < length)
        {
            var ch = content[index];

            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (index + 1 < length && content[index + 1] == '"')
                    {
                        field.Append('"');
                        index += 2;
                        continue;
                    }

                    inQuotes = false;
                    justClosedQuote = true;
                    index++;
                    continue;
                }

                if (ch == '\r')
                {
                    if (index + 1 < length && content[index + 1] == '\n')
                    {
                        field.Append("\r\n");
                        index += 2;
                    }
                    else
                    {
                        field.Append('\r');
                        index++;
                    }

                    lineNumber++;
                    continue;
                }

                if (ch == '\n')
                {
                    field.Append('\n');
                    lineNumber++;
                    index++;
                    continue;
                }

                field.Append(ch);
                index++;
                continue;
            }

            // Outside quotes
            if (justClosedQuote)
            {
                if (ch == ',')
                {
                    fields.Add(field.ToString());
                    field.Clear();
                    fieldStarted = false;
                    justClosedQuote = false;
                    rowHasContent = true;
                    index++;
                    continue;
                }

                if (ch == '\r' || ch == '\n')
                {
                    fields.Add(field.ToString());
                    field.Clear();
                    rows.Add(new CsvRow(rowNumber++, rowStartLine, fields.ToArray()));
                    fields.Clear();
                    fieldStarted = false;
                    justClosedQuote = false;
                    rowHasContent = false;

                    index += (ch == '\r' && index + 1 < length && content[index + 1] == '\n') ? 2 : 1;
                    lineNumber++;
                    rowStartLine = lineNumber;
                    continue;
                }

                throw new FormatException(
                    $"Malformed CSV at row {rowNumber}, line {lineNumber}: unexpected character '{ch}' after closing quote.");
            }

            if (ch == '"')
            {
                if (fieldStarted)
                {
                    throw new FormatException(
                        $"Malformed CSV at row {rowNumber}, line {lineNumber}: unexpected quote inside unquoted field.");
                }

                inQuotes = true;
                fieldStarted = true;
                rowHasContent = true;
                index++;
                continue;
            }

            if (ch == ',')
            {
                fields.Add(field.ToString());
                field.Clear();
                fieldStarted = false;
                rowHasContent = true;
                index++;
                continue;
            }

            if (ch == '\r' || ch == '\n')
            {
                if (rowHasContent || fields.Count > 0)
                {
                    fields.Add(field.ToString());
                    field.Clear();
                    rows.Add(new CsvRow(rowNumber++, rowStartLine, fields.ToArray()));
                    fields.Clear();
                }

                fieldStarted = false;
                rowHasContent = false;

                index += (ch == '\r' && index + 1 < length && content[index + 1] == '\n') ? 2 : 1;
                lineNumber++;
                rowStartLine = lineNumber;
                continue;
            }

            field.Append(ch);
            fieldStarted = true;
            rowHasContent = true;
            index++;
        }

        if (inQuotes)
        {
            throw new FormatException(
                $"Malformed CSV at row {rowNumber}, starting on line {rowStartLine}: unterminated quoted field.");
        }

        if (rowHasContent || fields.Count > 0 || justClosedQuote)
        {
            fields.Add(field.ToString());
            rows.Add(new CsvRow(rowNumber, rowStartLine, fields.ToArray()));
        }

        return rows;
    }

    public static void ValidateHeaderAndGetRowCountGuard(
        CsvRow headerRow,
        IReadOnlyList<string> expectedColumns,
        string sourceDescription)
    {
        if (headerRow.Fields.Count != expectedColumns.Count)
        {
            throw new FormatException(
                $"{sourceDescription} header mismatch on line {headerRow.StartLineNumber}: " +
                $"expected columns [{string.Join(",", expectedColumns)}] ({expectedColumns.Count}), " +
                $"but found [{string.Join(",", headerRow.Fields)}] ({headerRow.Fields.Count}).");
        }

        for (var i = 0; i < expectedColumns.Count; i++)
        {
            var actual = headerRow.Fields[i].Trim();
            if (!string.Equals(actual, expectedColumns[i], StringComparison.Ordinal))
            {
                throw new FormatException(
                    $"{sourceDescription} header mismatch at column {i + 1} (line {headerRow.StartLineNumber}): " +
                    $"expected '{expectedColumns[i]}', but found '{actual}'.");
            }
        }
    }
}
