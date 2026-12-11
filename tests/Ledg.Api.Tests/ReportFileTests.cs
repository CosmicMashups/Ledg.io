using System.IO.Compression;
using System.Xml.Linq;
using Xunit;

namespace Ledg.Api.Tests;

public class ReportFileTests
{
    [Fact(DisplayName = "F1 PDF text cannot grow a row past the page through line breaks or long words")]
    public void PdfText()
    {
        var wrapped = ReportFile.Wrap("a\r\nb\n\n\n\tc " + new string('x', 30), 12);
        Assert.Equal("a b c xxxxxxxxxxxx xxxxxxxxxxxx xxxxxx", wrapped);
    }

    [Fact(DisplayName = "F3 an XLSX holds amounts as numbers, dates as dates and user text only as text")]
    public void Workbook()
    {
        var sheet = new ReportSheet("Trial balance: [Q1]/2026", [("Registered name", "=1+1 & <Co>\u0001")], ["Date", "Amount", "Note", "Line"],
            [[new DateOnly(2026, 1, 15), 1250.7500m, new string('x', 40000), 3L]]);
        using var zip = new ZipArchive(new MemoryStream(ReportFile.Xlsx(sheet)));
        foreach (var part in new[] { "[Content_Types].xml", "_rels/.rels", "xl/workbook.xml", "xl/_rels/workbook.xml.rels", "xl/styles.xml" })
        {
            using var s = zip.GetEntry(part)!.Open();
            XDocument.Load(s);
        }
        XNamespace n = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        using var data = zip.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        var cells = XDocument.Load(data).Descendants(n + "c").ToList();
        string Value(XElement c) => c.Value;
        Assert.Empty(cells.Elements(n + "f"));   // nothing is a formula
        Assert.Contains(cells, c => Value(c) == "=1+1 & <Co>");
        Assert.Contains(cells, c => c.Attribute("t") is null && Value(c) == "46037");     // 15 January 2026
        Assert.Contains(cells, c => c.Attribute("t") is null && Value(c) == "1250.7500");
        Assert.Contains(cells, c => c.Attribute("t") is null && Value(c) == "3");
        // a cell holds at most 32,767 characters: the rest continues below, nothing is lost
        Assert.Equal(40000, cells.Where(c => Value(c).StartsWith('x')).Sum(c => Value(c).Length));
        Assert.All(cells, c => Assert.True(Value(c).Length <= 32767));
    }

    [Fact(DisplayName = "F2 splitting a long word never cuts a character in half")]
    public void SurrogatePairs()
    {
        var wrapped = ReportFile.Wrap("x" + string.Concat(Enumerable.Repeat("\U00020000", 40)), 12);
        foreach (var word in wrapped.Split(' '))
            Assert.False(char.IsHighSurrogate(word[^1]) || char.IsLowSurrogate(word[0]));
    }
}
