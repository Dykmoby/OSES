namespace Oses.Sdk.Tests;

public sealed class GamepadRemapTests
{
    private const string Ps3Line =
        "030000004c0500006802000011810000,PS3 Controller,a:b0,b:b1,back:b8,dpdown:b14,dpleft:b15,dpright:b16,dpup:b13,guide:b10,leftshoulder:b4,leftstick:b11,lefttrigger:a2,leftx:a0,lefty:a1,rightshoulder:b5,rightstick:b12,righttrigger:a5,rightx:a3,righty:a4,start:b9,x:b3,y:b2,platform:Linux,";

    private static string Field(string line, string key) =>
        line.Split(',').Single(f => f.StartsWith(key + ":", StringComparison.Ordinal))[(key.Length + 1)..];

    [Fact]
    public void DefaultKeepsEveryButton()
    {
        GamepadRemap remap = GamepadRemap.Default;
        Assert.True(remap.IsDefault);
        foreach (PadButton b in Enum.GetValues<PadButton>())
            Assert.Equal(b, remap.PhysicalFor(b));
        Assert.EndsWith(Ps3Line + "\n", remap.ToSdlMappings("# comment\n" + Ps3Line + "\n"));
    }

    [Fact]
    public void AssigningSwapsWithTheButtonThatHadIt()
    {
        GamepadRemap remap = GamepadRemap.Default.With(PadButton.Cross, PadButton.Circle);
        Assert.Equal(PadButton.Circle, remap.PhysicalFor(PadButton.Cross));
        Assert.Equal(PadButton.Cross, remap.PhysicalFor(PadButton.Circle));
        Assert.Equal(PadButton.Circle, remap.GameButtonFor(PadButton.Cross));
        Assert.False(remap.IsDefault);

        // Assigning the same button back restores the default.
        Assert.True(remap.With(PadButton.Cross, PadButton.Cross).IsDefault);
    }

    [Fact]
    public void SdlMappingTakesTheInputOfThePhysicalButton()
    {
        GamepadRemap remap = GamepadRemap.Default
            .With(PadButton.Cross, PadButton.Circle)
            .With(PadButton.L1, PadButton.L2);
        string line = remap.ToSdlMappings("# PS3\n" + Ps3Line).Split('\n').Single(l => l.StartsWith("0300", StringComparison.Ordinal));

        Assert.Equal("b1", Field(line, "a"));
        Assert.Equal("b0", Field(line, "b"));
        Assert.Equal("a2", Field(line, "leftshoulder"));   // L2's axis now presses the game's L1
        Assert.Equal("b4", Field(line, "lefttrigger"));    // and the L1 button drives the game's trigger
        Assert.Equal("a0", Field(line, "leftx"));          // sticks, D-pad and the rest stay
        Assert.Equal("b13", Field(line, "dpup"));
        Assert.EndsWith("platform:Linux,", line);
    }

    [Fact]
    public void LinesWithoutAllButtonsAndCommentsStay()
    {
        const string text = "# comment\nxxxx,Some pad,a:b0,b:b1,platform:Linux,\n";
        string result = GamepadRemap.Default.With(PadButton.Cross, PadButton.Circle).ToSdlMappings(text);
        Assert.Contains("# comment\n", result);
        Assert.Contains("xxxx,Some pad,a:b0,b:b1,platform:Linux,\n", result);
    }

    [Fact]
    public void JsonRoundTripAndPartialFiles()
    {
        GamepadRemap remap = GamepadRemap.Default.With(PadButton.Triangle, PadButton.R3);
        GamepadRemap back = GamepadRemap.Parse(remap.ToJson());
        Assert.Equal(PadButton.R3, back.PhysicalFor(PadButton.Triangle));
        Assert.Equal(PadButton.Triangle, back.PhysicalFor(PadButton.R3));

        GamepadRemap partial = GamepadRemap.Parse("""{ "buttons": { "cross": "circle", "circle": "cross" } }""");
        Assert.Equal(PadButton.Circle, partial.PhysicalFor(PadButton.Cross));
        Assert.Equal(PadButton.Start, partial.PhysicalFor(PadButton.Start));
    }

    [Fact]
    public void BrokenFilesFallBackToDefault()
    {
        string dir = Path.Combine(Path.GetTempPath(), "oses-remap-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, GamepadRemap.FileName);
            Assert.True(GamepadRemap.Load(path, out string? none).IsDefault);
            Assert.Null(none);

            foreach (string broken in new[] { "{", """{"buttons":{"cross":"circle"}}""", """{"buttons":{"cross":"home"}}""" })
            {
                File.WriteAllText(path, broken);
                Assert.True(GamepadRemap.Load(path, out string? error).IsDefault);
                Assert.NotNull(error);
            }

            GamepadRemap.Default.With(PadButton.Start, PadButton.Select).Save(path);
            Assert.Equal(PadButton.Select, GamepadRemap.Load(path).PhysicalFor(PadButton.Start));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
