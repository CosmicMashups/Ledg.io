using System.Globalization;
using System.Net;
using System.Text;
using MigraDoc.DocumentObjectModel;
using MigraDoc.Rendering;
using PdfSharp.Fonts;

namespace Ledg.Api;

/// <summary>One printable table. Cells are text, numbers or dates.</summary>
public sealed record ReportSheet(string Title, IReadOnlyList<(string Label, object Value)> Header, string[] Columns, IReadOnlyList<object?[]> Rows);

/// <summary>The same sheet as CSV, a printable web page or PDF. A re-run at the same as-of differs only in who generated it and when.</summary>
public static class ReportFile
{
    private const int PdfChunk = 600;   // a table row cannot span pages, so longer text continues on the next row

    public static bool Knows(string? format) => format is "csv" or "html" or "pdf";

    public static IResult Result(string format, string name, ReportSheet sheet) => format switch
    {
        // the byte order mark makes spreadsheet programs read UTF-8
        "csv" => Results.File([.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(Csv(sheet))], "text/csv; charset=utf-8", name + ".csv"),
        "html" => Results.Text(Html(sheet), "text/html; charset=utf-8"),
        _ => Results.File(Pdf(sheet), "application/pdf", name + ".pdf"),
    };

    private static string Text(object? cell) => cell switch
    {
        null => "",
        decimal d => d.ToString("0.00##", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        _ => Convert.ToString(cell, CultureInfo.InvariantCulture)!,
    };

    private static string Csv(ReportSheet sheet)
    {
        var csv = new StringBuilder();
        void Line(params object?[] cells) => csv.AppendJoin(',', cells.Select(Cell)).Append("\r\n");
        Line(sheet.Title);
        foreach (var (label, value) in sheet.Header) Line(label, value);
        Line();
        Line(sheet.Columns);
        foreach (var row in sheet.Rows) Line(row);
        return csv.ToString();

        static string Cell(object? cell)
        {
            var text = Text(cell);
            // user text must never run as a spreadsheet formula
            if (cell is string && text.Length > 0 && "=+-@\t\r".Contains(text[0])) text = "'" + text;
            return text.AsSpan().IndexOfAny(",\"\r\n") < 0 ? text : "\"" + text.Replace("\"", "\"\"") + "\"";
        }
    }

    private static string Html(ReportSheet sheet)
    {
        static string E(object? cell) => WebUtility.HtmlEncode(Text(cell));
        var html = new StringBuilder("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>").Append(E(sheet.Title)).Append(
            """
            </title><style>
            body{font:10pt system-ui,sans-serif;margin:16px}table{border-collapse:collapse;width:100%}
            th,td{border:1px solid #999;padding:3px 6px;text-align:left;vertical-align:top;overflow-wrap:anywhere}
            td.n{text-align:right;white-space:nowrap}dt{float:left;clear:left;width:12em}thead{display:table-header-group}
            tr{break-inside:avoid}@page{size:A4 landscape;margin:12mm}
            </style></head><body><h1>
            """).Append(E(sheet.Title)).Append("</h1><dl>");
        foreach (var (label, value) in sheet.Header) html.Append("<dt>").Append(E(label)).Append("</dt><dd>").Append(E(value)).Append("</dd>");
        html.Append("</dl><table><thead><tr>");
        foreach (var column in sheet.Columns) html.Append("<th>").Append(E(column)).Append("</th>");
        html.Append("</tr></thead><tbody>");
        foreach (var row in sheet.Rows)
        {
            html.Append("<tr>");
            foreach (var cell in row) html.Append(cell is decimal ? "<td class=\"n\">" : "<td>").Append(E(cell)).Append("</td>");
            html.Append("</tr>");
        }
        return html.Append("</tbody></table></body></html>").ToString();
    }

    private static byte[] Pdf(ReportSheet sheet)
    {
        SystemFonts.Use();
        var document = new Document();
        var normal = document.Styles[StyleNames.Normal]!;
        normal.Font.Name = SystemFonts.Family;
        normal.Font.Size = 7.5;
        var section = document.AddSection();
        section.PageSetup = document.DefaultPageSetup.Clone();
        section.PageSetup.PageFormat = PageFormat.A4;
        section.PageSetup.Orientation = Orientation.Landscape;   // the A4 size is turned by the renderer
        section.PageSetup.LeftMargin = section.PageSetup.RightMargin = Unit.FromMillimeter(12);
        section.PageSetup.TopMargin = section.PageSetup.BottomMargin = Unit.FromMillimeter(14);
        var footer = section.Footers.Primary.AddParagraph();
        footer.Format.Alignment = ParagraphAlignment.Right;
        footer.AddText(sheet.Title + "  ·  page ");
        footer.AddPageField();
        footer.AddText(" of ");
        footer.AddNumPagesField();

        var title = section.AddParagraph(sheet.Title);
        title.Format.Font.Size = 13;
        title.Format.Font.Bold = true;
        foreach (var (label, value) in sheet.Header) section.AddParagraph($"{label}: {Text(value)}");

        // free text gets three shares of the width, everything else one
        var shares = sheet.Columns.Select(c => c is "Brief Description/Explanation" or "Account Title" ? 2.5 : c == "Detail" ? 6 : c is "Reference" or "Journal" or "Actor" ? 1.5 : 1.0).ToArray();
        var table = section.AddTable();
        table.Borders.Width = 0.4;
        table.Format.SpaceBefore = 1;
        foreach (var share in shares) table.AddColumn(Unit.FromMillimeter(273 * share / shares.Sum()));
        var head = table.AddRow();
        head.HeadingFormat = true;
        head.Format.Font.Bold = true;
        for (var i = 0; i < sheet.Columns.Length; i++) head.Cells[i].AddParagraph(sheet.Columns[i]);

        foreach (var row in sheet.Rows)
        {
            var parts = row.Select((cell, i) => Pieces(Wrap(Text(cell), (int)(14 * shares[i] / shares.Sum() * 10)), PdfChunk).ToArray()).ToArray();
            for (var n = 0; n < Math.Max(1, parts.Max(p => p.Length)); n++)
            {
                var added = table.AddRow();
                for (var i = 0; i < parts.Length; i++)
                {
                    if (n >= parts[i].Length) continue;
                    var p = added.Cells[i].AddParagraph(parts[i][n]);
                    if (row[i] is decimal) p.Format.Alignment = ParagraphAlignment.Right;
                }
            }
        }

        var renderer = new PdfDocumentRenderer { Document = document };
        renderer.RenderDocument();
        using var stream = new MemoryStream();
        renderer.PdfDocument.Save(stream, false);
        return stream.ToArray();
    }

    /// <summary>MigraDoc only breaks lines at spaces: split words that would run out of their cell.</summary>
    public static string Wrap(string text, int width)
    {
        width = Math.Max(width, 12);
        // any run of white space becomes one space: line breaks would make a row taller than a page
        return string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(word => string.Join(' ', Pieces(word, width))));
    }

    /// <summary>Cuts text into runs of at most <paramref name="size"/>, never between the two halves of one character.</summary>
    private static IEnumerable<string> Pieces(string text, int size)
    {
        for (var start = 0; start < text.Length;)
        {
            var length = Math.Min(size, text.Length - start);
            if (start + length < text.Length && char.IsHighSurrogate(text[start + length - 1])) length--;
            yield return text.Substring(start, length);
            start += length;
        }
    }

    /// <summary>PDFsharp ships no fonts. DejaVu on Linux (see the Dockerfile), Arial on a Windows development machine.</summary>
    private sealed class SystemFonts : IFontResolver
    {
        public const string Family = "report";
        private static readonly (string Regular, string Bold)[] Candidates =
        [
            ("/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf", "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf"),
            (Windows("arial.ttf"), Windows("arialbd.ttf")),
        ];

        private static readonly Lazy<bool> Registered = new(() =>
        {
            GlobalFontSettings.FontResolver = new SystemFonts();
            return true;
        });

        public static void Use() => _ = Registered.Value;
        private static string Windows(string file) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), file);

        // one family for everything MigraDoc asks for, including its own defaults
        public FontResolverInfo ResolveTypeface(string familyName, bool isBold, bool isItalic) => new(isBold ? "b" : "r");

        public byte[] GetFont(string faceName)
        {
            var (regular, bold) = Candidates.FirstOrDefault(c => File.Exists(c.Regular) && File.Exists(c.Bold));
            return regular is null
                ? throw new InvalidOperationException("No font for PDF output: install fonts-dejavu-core.")
                : File.ReadAllBytes(faceName == "b" ? bold : regular);
        }
    }
}
