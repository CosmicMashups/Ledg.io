using Microsoft.VisualBasic.FileIO;

namespace Ledg.Api;

public sealed record ImportRow(int Line, string Code, string Name, string Type, string? ParentCode, bool Contra);
public sealed record ImportError(int Line, string Message);

/// <summary>Parses and checks a chart of accounts file: code,name,type,parent_code,contra.</summary>
public static class AccountImport
{
    public const int MaxRows = 2000;
    private static readonly string[] Header = { "code", "name", "type", "parent_code", "contra" };
    private static readonly HashSet<string> Types = new() { "asset", "liability", "equity", "revenue", "expense" };

    /// <summary>Rows are returned parents first. <paramref name="existing"/> holds the entity's codes, lower case.</summary>
    public static (List<ImportRow> Rows, List<ImportError> Errors) Parse(string csv, IReadOnlySet<string> existing)
    {
        var rows = new List<ImportRow>();
        var errors = new List<ImportError>();
        using var parser = new TextFieldParser(new StringReader(csv)) { TextFieldType = FieldType.Delimited, HasFieldsEnclosedInQuotes = true, TrimWhiteSpace = true };
        parser.SetDelimiters(",");
        var headerRead = false;
        var lastLine = csv.TrimEnd('\r', '\n').Split('\n').Length;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (!parser.EndOfData)
        {
            string[] f;
            try { f = parser.ReadFields()!; }
            catch (MalformedLineException e) { errors.Add(new((int)e.LineNumber, "Badly quoted line.")); continue; }
            // the parser skips blank lines, so take the physical line from it rather than counting rows
            var line = parser.LineNumber > 0 ? (int)parser.LineNumber - 1 : lastLine;
            if (!headerRead)
            {
                headerRead = true;
                if (!f.Select(x => x.ToLowerInvariant()).SequenceEqual(Header)) { errors.Add(new(1, "Header must be " + string.Join(",", Header))); break; }
                continue;
            }
            if (rows.Count >= MaxRows) { errors.Add(new(line, $"More than {MaxRows} rows.")); break; }
            if (f.Length != Header.Length) { errors.Add(new(line, "Expected 5 columns.")); continue; }
            var type = f[2].ToLowerInvariant();
            var contra = f[4].ToLowerInvariant();
            if (f[0] == "" || f[1] == "") errors.Add(new(line, "Code and name are required."));
            else if (!Types.Contains(type)) errors.Add(new(line, "Unknown account type."));
            else if (contra is not ("" or "true" or "false")) errors.Add(new(line, "contra must be true, false or empty."));
            else if (!seen.Add(f[0])) errors.Add(new(line, "Code appears twice in the file."));
            else rows.Add(new(line, f[0], f[1], type, f[3] == "" ? null : f[3], contra == "true"));
        }

        // order parents before children; anything left over has an unknown parent or a cycle
        var ordered = new List<ImportRow>();
        var placed = new HashSet<string>(existing, StringComparer.OrdinalIgnoreCase);
        var pending = rows.ToList();
        while (pending.Count > 0)
        {
            var ready = pending.Where(r => r.ParentCode is null || placed.Contains(r.ParentCode)).ToList();
            if (ready.Count == 0) break;
            foreach (var r in ready) { ordered.Add(r); placed.Add(r.Code); pending.Remove(r); }
        }
        errors.AddRange(pending.Select(r => new ImportError(r.Line, $"Parent code {r.ParentCode} is unknown or forms a cycle.")));
        return (ordered, errors.OrderBy(e => e.Line).ToList());
    }
}
