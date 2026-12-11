using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Security;
using System.Text;
using System.Xml;
using MigraDoc.DocumentObjectModel;
using MigraDoc.Rendering;
using PdfSharp.Fonts;

namespace Ledg.Api;

/// <summary>A date range in a report's heading.</summary>
public sealed record Span(DateOnly From, DateOnly To);

/// <summary>One printable table. Cells are text, numbers or dates.</summary>
public sealed record ReportSheet(string Title, IReadOnlyList<(string Label, object Value)> Header, string[] Columns, IReadOnlyList<object?[]> Rows);

/// <summary>The same sheet as an Excel workbook, CSV, a printable web page or PDF. A re-run at the same as-of differs only in who generated it and when.</summary>
public static class ReportFile
{
    private const int PdfChunk = 600;   // a table row cannot span pages, so longer text continues on the next row

    public static bool Knows(string? format) => format is "xlsx" or "csv" or "html" or "pdf";

    public static IResult Result(string format, string name, ReportSheet sheet) => format switch
    {
        "xlsx" => Results.File(Xlsx(sheet), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", name + ".xlsx"),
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
        Span s => $"{Text(s.From)} to {Text(s.To)}",
        _ => Convert.ToString(cell, CultureInfo.InvariantCulture)!,
    };

    /// <summary>For reading, as the screens write it. CSV keeps <see cref="Text"/> so that programs can read it back.</summary>
    private static string Shown(object? cell) => cell switch
    {
        decimal d => d.ToString("#,##0.00##;(#,##0.00##)", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("d MMM yyyy", CultureInfo.InvariantCulture),
        Span s => $"{Shown(s.From)} to {Shown(s.To)}",
        _ => Text(cell),
    };

    public static string Csv(ReportSheet sheet)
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

    private const int CellLimit = 32767;   // Excel's longest cell

    /// <summary>One worksheet, written by hand: no formulas, so user text can never run.</summary>
    public static byte[] Xlsx(ReportSheet sheet)
    {
        const string main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        const string rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        const string package = "http://schemas.openxmlformats.org/package/2006";
        const string type = "application/vnd.openxmlformats-officedocument.spreadsheetml";

        var data = new StringBuilder();
        void Row(bool bold, params object?[] cells)
        {
            var parts = cells.Select(c => c is string s ? Pieces(Clean(s), CellLimit).ToArray() : null).ToArray();
            for (var n = 0; n < Math.Max(1, parts.Max(p => p?.Length ?? 0) ); n++)
            {
                data.Append("<row>");
                for (var i = 0; i < cells.Length; i++)
                {
                    if (parts[i] is { } text)
                        data.Append(n < text.Length
                            ? $"<c t=\"inlineStr\"{(bold ? " s=\"1\"" : "")}><is><t xml:space=\"preserve\">{SecurityElement.Escape(text[n])}</t></is></c>"
                            : "<c/>");
                    else if (n > 0 || cells[i] is null) data.Append("<c/>");
                    else if (cells[i] is DateOnly d) data.Append($"<c s=\"3\"><v>{d.DayNumber - new DateOnly(1899, 12, 30).DayNumber}</v></c>");
                    else data.Append($"<c{(cells[i] is decimal ? " s=\"2\"" : "")}><v>{Convert.ToString(cells[i], CultureInfo.InvariantCulture)}</v></c>");
                }
                data.Append("</row>");
            }
        }
        Row(true, sheet.Title);
        foreach (var (label, value) in sheet.Header) Row(false, label, value is Span s ? Shown(s) : value);
        Row(false, "");
        Row(true, sheet.Columns);
        foreach (var row in sheet.Rows) Row(false, row);

        var widths = string.Concat(sheet.Columns.Select((c, i) =>
            $"<col min=\"{i + 1}\" max=\"{i + 1}\" width=\"{(c is "Brief Description/Explanation" or "Account Title" or "Detail" ? 45 : 18)}\" customWidth=\"1\"/>"));
        // a sheet name is at most 31 characters and has none of []:*?/\
        var title = new string(Clean(sheet.Title).Where(c => !"[]:*?/\\".Contains(c)).Take(31).ToArray());

        var parts = new (string Name, string Xml)[]
        {
            ("[Content_Types].xml", $"<Types xmlns=\"{package}/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/xl/workbook.xml\" ContentType=\"{type}.sheet.main+xml\"/><Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"{type}.worksheet+xml\"/><Override PartName=\"/xl/styles.xml\" ContentType=\"{type}.styles+xml\"/></Types>"),
            ("_rels/.rels", $"<Relationships xmlns=\"{package}/relationships\"><Relationship Id=\"rId1\" Type=\"{rel}/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>"),
            ("xl/workbook.xml", $"<workbook xmlns=\"{main}\" xmlns:r=\"{rel}\"><sheets><sheet name=\"{SecurityElement.Escape(title)}\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>"),
            ("xl/_rels/workbook.xml.rels", $"<Relationships xmlns=\"{package}/relationships\"><Relationship Id=\"rId1\" Type=\"{rel}/worksheet\" Target=\"worksheets/sheet1.xml\"/><Relationship Id=\"rId2\" Type=\"{rel}/styles\" Target=\"styles.xml\"/></Relationships>"),
            // cell styles: 0 plain, 1 bold, 2 amount, 3 date
            ("xl/styles.xml", $"<styleSheet xmlns=\"{main}\"><numFmts count=\"2\"><numFmt numFmtId=\"164\" formatCode=\"#,##0.00##;(#,##0.00##)\"/><numFmt numFmtId=\"165\" formatCode=\"d mmm yyyy\"/></numFmts><fonts count=\"2\"><font><sz val=\"11\"/><name val=\"Calibri\"/></font><font><b/><sz val=\"11\"/><name val=\"Calibri\"/></font></fonts><fills count=\"2\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill></fills><borders count=\"1\"><border/></borders><cellStyleXfs count=\"1\"><xf/></cellStyleXfs><cellXfs count=\"4\"><xf/><xf fontId=\"1\" applyFont=\"1\"/><xf numFmtId=\"164\" applyNumberFormat=\"1\"/><xf numFmtId=\"165\" applyNumberFormat=\"1\"/></cellXfs></styleSheet>"),
            ("xl/worksheets/sheet1.xml", $"<worksheet xmlns=\"{main}\"><cols>{widths}</cols><sheetData>{data}</sheetData></worksheet>"),
        };
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, xml) in parts)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
                writer.Write(xml);
            }
        return stream.ToArray();

        // XML cannot carry most control characters
        static string Clean(string s) => string.Concat(s.EnumerateRunes().Where(r => r.Value > 0xFFFF || XmlConvert.IsXmlChar((char)r.Value)));
    }

    public static string Html(ReportSheet sheet)
    {
        static string E(object? cell) => WebUtility.HtmlEncode(Shown(cell));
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
        // the cloned setup carries a portrait width and height, which win over PageFormat and Orientation: set the size itself
        section.PageSetup.Orientation = Orientation.Portrait;
        section.PageSetup.PageWidth = Unit.FromMillimeter(297);
        section.PageSetup.PageHeight = Unit.FromMillimeter(210);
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
        foreach (var (label, value) in sheet.Header) section.AddParagraph($"{label}: {Shown(value)}");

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
            var parts = row.Select((cell, i) => Pieces(Fit(cell, (int)(14 * shares[i] / shares.Sum() * 10)), PdfChunk).ToArray()).ToArray();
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

    /// <summary>A cell's text for a column of <paramref name="width"/> characters. Amounts are never split.</summary>
    public static string Fit(object? cell, int width) => cell is decimal ? Shown(cell) : Wrap(Shown(cell), width);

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
