using System.Globalization;

namespace Oses.Update;

/// <summary>Semantic Versioning 2.0 comparison, including prereleases such as <c>1.6.15-oses.0.3.1</c>.</summary>
public static class SemVer
{
    /// <summary>Negative if a &lt; b, zero if equal (build metadata ignored), positive if a &gt; b. Throws <see cref="FormatException"/>.</summary>
    public static int Compare(string a, string b)
    {
        Parsed pa = Parse(a);
        Parsed pb = Parse(b);

        int c = pa.Major.CompareTo(pb.Major);
        if (c != 0) return c;
        c = pa.Minor.CompareTo(pb.Minor);
        if (c != 0) return c;
        c = pa.Patch.CompareTo(pb.Patch);
        if (c != 0) return c;

        // A version without a prerelease is greater than one with.
        if (pa.Pre.Length == 0 && pb.Pre.Length == 0) return 0;
        if (pa.Pre.Length == 0) return 1;
        if (pb.Pre.Length == 0) return -1;

        int n = Math.Min(pa.Pre.Length, pb.Pre.Length);
        for (int i = 0; i < n; i++)
        {
            c = ComparePre(pa.Pre[i], pb.Pre[i]);
            if (c != 0) return c;
        }
        return pa.Pre.Length.CompareTo(pb.Pre.Length);
    }

    public static bool IsValid(string? version) => version != null && TryParse(version, out _);

    private static int ComparePre(string x, string y)
    {
        bool nx = IsNumeric(x), ny = IsNumeric(y);
        if (nx && ny)
        {
            // Arbitrary length numbers: compare without leading zeros by length, then lexically.
            string tx = x.TrimStart('0'), ty = y.TrimStart('0');
            if (tx.Length != ty.Length) return tx.Length.CompareTo(ty.Length);
            return string.CompareOrdinal(tx, ty);
        }
        if (nx) return -1;
        if (ny) return 1;
        return string.CompareOrdinal(x, y);
    }

    private static bool IsNumeric(string s)
    {
        foreach (char ch in s)
            if (ch is < '0' or > '9') return false;
        return s.Length > 0;
    }

    private readonly record struct Parsed(long Major, long Minor, long Patch, string[] Pre);

    private static Parsed Parse(string version)
    {
        if (!TryParse(version, out Parsed parsed))
            throw new FormatException($"Not a semantic version: '{version}'.");
        return parsed;
    }

    private static bool TryParse(string version, out Parsed parsed)
    {
        parsed = default;
        string s = version.Trim();
        if (s.Length > 0 && (s[0] == 'v' || s[0] == 'V')) s = s[1..];

        int plus = s.IndexOf('+');
        if (plus >= 0) s = s[..plus];

        string core = s;
        string[] pre = [];
        int dash = s.IndexOf('-');
        if (dash >= 0)
        {
            core = s[..dash];
            string preText = s[(dash + 1)..];
            if (preText.Length == 0) return false;
            pre = preText.Split('.');
            foreach (string id in pre)
            {
                if (id.Length == 0) return false;
                foreach (char ch in id)
                    if (!(char.IsAsciiLetterOrDigit(ch) || ch == '-')) return false;
            }
        }

        string[] parts = core.Split('.');
        if (parts.Length is < 1 or > 3) return false;
        long[] nums = new long[3];
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length == 0 || !long.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out nums[i]))
                return false;
        }
        parsed = new Parsed(nums[0], nums[1], nums[2], pre);
        return true;
    }
}
