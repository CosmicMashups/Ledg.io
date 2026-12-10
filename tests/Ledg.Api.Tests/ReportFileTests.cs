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

    [Fact(DisplayName = "F2 splitting a long word never cuts a character in half")]
    public void SurrogatePairs()
    {
        var wrapped = ReportFile.Wrap("x" + string.Concat(Enumerable.Repeat("\U00020000", 40)), 12);
        foreach (var word in wrapped.Split(' '))
            Assert.False(char.IsHighSurrogate(word[^1]) || char.IsLowSurrogate(word[0]));
    }
}
