using System.CommandLine;
using System.Text.Json;

namespace EdgeCli;

public enum OutputFormat { Table, Json, Csv, Tsv }

public sealed record Column<T>(string Header, Func<T, string?> Value);

/// <summary>The --json / --csv / --tsv switches shared by every "list" command.</summary>
public sealed class FormatOptions
{
    private readonly Option<bool> json = new("--json") { Description = "Output as JSON." };
    private readonly Option<bool> csv = new("--csv") { Description = "Output as CSV." };
    private readonly Option<bool> tsv = new("--tsv") { Description = "Output as tab-separated values." };

    public void AddTo(Command command)
    {
        command.Options.Add(json);
        command.Options.Add(csv);
        command.Options.Add(tsv);
    }

    public OutputFormat Get(ParseResult r)
    {
        var selected = new[] { (r.GetValue(json), OutputFormat.Json), (r.GetValue(csv), OutputFormat.Csv), (r.GetValue(tsv), OutputFormat.Tsv) }
            .Where(x => x.Item1)
            .Select(x => x.Item2)
            .ToList();

        return selected.Count switch
        {
            0 => OutputFormat.Table,
            1 => selected[0],
            _ => throw new CliException("Use only one of --json, --csv or --tsv."),
        };
    }
}

public static class Output
{
    /// <summary>Writes rows as an aligned table, CSV or TSV using the columns, or as JSON using the objects themselves.</summary>
    public static void Write<T>(IReadOnlyList<T> rows, OutputFormat format, params Column<T>[] columns)
    {
        switch (format)
        {
            case OutputFormat.Json:
                Console.WriteLine(JsonSerializer.Serialize(rows, ProfileTransfer.JsonOptions));
                break;

            case OutputFormat.Csv:
                WriteDelimited(rows, columns, ",", Csv);
                break;

            case OutputFormat.Tsv:
                WriteDelimited(rows, columns, "\t", v => v.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' '));
                break;

            default:
                WriteTable(rows, columns);
                break;
        }
    }

    private static void WriteDelimited<T>(IReadOnlyList<T> rows, Column<T>[] columns, string separator, Func<string, string> escape)
    {
        Console.WriteLine(string.Join(separator, columns.Select(c => escape(c.Header))));
        foreach (var row in rows)
            Console.WriteLine(string.Join(separator, columns.Select(c => escape(c.Value(row) ?? ""))));
    }

    private static void WriteTable<T>(IReadOnlyList<T> rows, Column<T>[] columns)
    {
        var cells = rows.Select(row => columns.Select(c => c.Value(row) ?? "").ToArray()).ToList();
        var widths = columns
            .Select((c, i) => Math.Max(c.Header.Length, cells.Select(r => r[i].Length).DefaultIfEmpty(0).Max()))
            .ToArray();

        string Line(IEnumerable<string> values) =>
            string.Join("  ", values.Select((v, i) => i == widths.Length - 1 ? v : v.PadRight(widths[i]))).TrimEnd();

        Console.WriteLine(Line(columns.Select(c => c.Header.ToUpperInvariant())));
        foreach (var row in cells)
            Console.WriteLine(Line(row));
    }

    private static string Csv(string value) =>
        value.IndexOfAny([',', '"', '\r', '\n']) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;

    public static string? Date(DateTimeOffset? value) => value?.LocalDateTime.ToString("yyyy-MM-dd HH:mm");
}
