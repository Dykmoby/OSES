namespace Oses.Update.Tests;

public class SemVerTests
{
    [Theory]
    [InlineData("1.0.0", "1.0.0", 0)]
    [InlineData("1.0.1", "1.0.0", 1)]
    [InlineData("1.0.0", "1.0.1", -1)]
    [InlineData("1.10.0", "1.9.0", 1)]
    [InlineData("2.0.0", "1.99.99", 1)]
    [InlineData("1.0.0-alpha", "1.0.0", -1)]
    [InlineData("1.0.0", "1.0.0-rc.1", 1)]
    [InlineData("1.0.0-alpha", "1.0.0-alpha.1", -1)]
    [InlineData("1.0.0-alpha.1", "1.0.0-alpha.beta", -1)]
    [InlineData("1.0.0-alpha.beta", "1.0.0-beta", -1)]
    [InlineData("1.0.0-beta.2", "1.0.0-beta.11", -1)]
    [InlineData("1.0.0-beta.11", "1.0.0-rc.1", -1)]
    [InlineData("1.0.0+build1", "1.0.0+build2", 0)]
    [InlineData("1.6.15-oses.0.3.1", "1.6.15-oses.0.3.1", 0)]
    [InlineData("1.6.15-oses.0.3.2", "1.6.15-oses.0.3.1", 1)]
    [InlineData("1.6.15-oses.0.10.0", "1.6.15-oses.0.9.9", 1)]
    [InlineData("1.6.16", "1.6.15-oses.0.3.1", 1)]
    [InlineData("1.6.15", "1.6.15-oses.0.3.1", 1)]
    [InlineData("v1.2.3", "1.2.3", 0)]
    [InlineData("1.2", "1.2.0", 0)]
    [InlineData("0.2.0", "0.1.9", 1)]
    public void Compares(string a, string b, int expected)
    {
        Assert.Equal(expected, Math.Sign(SemVer.Compare(a, b)));
        Assert.Equal(-expected, Math.Sign(SemVer.Compare(b, a)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("1.2.3.4")]
    [InlineData("1.-2.3")]
    [InlineData("1.0.0-")]
    [InlineData("1.0.0-a..b")]
    public void RejectsGarbage(string bad)
    {
        Assert.False(SemVer.IsValid(bad));
        Assert.Throws<FormatException>(() => SemVer.Compare(bad, "1.0.0"));
    }
}
