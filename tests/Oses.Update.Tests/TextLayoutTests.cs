using System.Text;

namespace Oses.Update.Tests;

public class TextLayoutTests
{
    /// <summary>Ten characters in a row, each 1 wide.</summary>
    private static (TextDocument, TextLayout) Make(string text)
    {
        var d = new TextDocument(Encoding.UTF8.GetBytes(text));
        return (d, new TextLayout(d, 10, c => char.IsLowSurrogate(c) ? 0 : 1));
    }

    private static string Rows(TextDocument d, TextLayout l) => string.Join("|", Enumerable.Range(0, l.RowCount).Select(r =>
    {
        (int line, int start, int end) = l.Row(r);
        return d[line][start..end];
    }));

    [Theory]
    [InlineData("", "")]
    [InlineData("один два три\n\nчетыре", "один два |три||четыре")]
    [InlineData("0123456789", "0123456789")]
    [InlineData("0123456789abc def", "0123456789|abc def")]
    [InlineData("ab 0123456789abc", "ab |0123456789|abc")]
    [InlineData("01234 6789    x", "01234 6789    |x")]
    [InlineData("012345678🦔🦔", "012345678🦔|🦔")]
    public void WrapsAtWords(string text, string rows)
    {
        var (d, l) = Make(text);
        Assert.Equal(rows, Rows(d, l));
    }

    [Fact]
    public void FindsPlacesBothWays()
    {
        var (d, l) = Make("один два три\n\n01234 6789    x");
        Assert.Equal((0, 8f), l.Find(new(0, 8)));
        Assert.Equal((1, 0f), l.Find(new(0, 9)));
        Assert.Equal((1, 3f), l.Find(new(0, 12)));
        Assert.Equal((3, 10f), l.Find(new(2, 13)));

        Assert.Equal(new TextPlace(0, 8), l.Nearest(0, 99)); // not the beginning of the next row
        Assert.Equal(new TextPlace(0, 12), l.Nearest(1, 99));
        Assert.Equal(new TextPlace(0, 2), l.Nearest(0, 2.4f));
        Assert.Equal(new TextPlace(0, 3), l.Nearest(0, 2.6f));
        Assert.Equal(new TextPlace(1, 0), l.Nearest(2, 5));
        Assert.Equal(new TextPlace(0, 0), l.Nearest(-5, -5));
        Assert.Equal(d.End, l.Nearest(99, 99));
    }

    [Fact]
    public void AnEditGivesTheSameRowsAsANewLayout()
    {
        var random = new Random(1);
        var (d, l) = Make("один два три четыре\n\nпять");
        string[] typed = ["а", " ", "\n", "слово", "две\nстроки и\n", "🦔", "\t"];
        for (int i = 0; i < 3000; i++)
        {
            TextPlace at = l.Nearest(random.Next(l.RowCount), random.Next(11));
            if (random.Next(5) < 2)
            {
                TextPlace to = d.Insert(at, typed[random.Next(typed.Length)])!.Value;
                l.Update(at.Line, to.Line);
            }
            else
            {
                TextPlace to = d.Backspace(at);
                l.Update(to.Line, to.Line);
            }
            var fresh = new TextLayout(d, 10, c => char.IsLowSurrogate(c) ? 0 : 1);
            Assert.Equal(fresh.RowCount, l.RowCount);
            Assert.Equal(Rows(d, fresh), Rows(d, l));
        }
    }
}
