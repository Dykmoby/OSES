using System.Diagnostics;

namespace Oses.Sdk.Tests;

public class OsesStatusClientTests
{
    private const string Full =
        """{"time":"2026-12-17T17:53:00+07:00","tz":"Asia/Novosibirsk","wifi":{"state":"connected","ssid":"home","signal":72},"battery":{"percent":83,"charging":null}}""";

    private const string NoBattery =
        """{"time":"2026-12-17T17:53:00+07:00","tz":"Asia/Novosibirsk","wifi":{"state":"disconnected","ssid":null,"signal":null},"battery":null}""";

    [Fact]
    public void ParsesFullStatus()
    {
        using var server = new FakeStatusServer(Full);
        using var client = new OsesStatusClient(server.Path);

        OsesStatus status = client.GetStatus();

        Assert.Equal(new DateTimeOffset(2026, 12, 17, 17, 53, 0, TimeSpan.FromHours(7)), status.Time);
        Assert.Equal(TimeSpan.FromHours(7), status.Time.Offset);
        Assert.Equal("Asia/Novosibirsk", status.TimeZone);
        Assert.Equal(new OsesWifi("connected", "home", 72), status.Wifi);
        Assert.Equal(new OsesBattery(83, null), status.Battery);
        Assert.True(client.IsConnected);
    }

    [Fact]
    public void ParsesNoBatteryAndDisconnectedWifi()
    {
        using var server = new FakeStatusServer(NoBattery);
        using var client = new OsesStatusClient(server.Path);

        OsesStatus status = client.GetStatus();

        Assert.Null(status.Battery);
        Assert.Equal(new OsesWifi("disconnected", null, null), status.Wifi);
    }

    [Fact]
    public void KeepsTheConnection()
    {
        using var server = new FakeStatusServer(Full);
        using var client = new OsesStatusClient(server.Path);

        client.GetStatus();
        client.GetStatus();
        client.GetStatus();

        Assert.Equal(1, server.Accepted);
    }

    [Fact]
    public void ReconnectsAfterTheServerDropsTheConnection()
    {
        using var server = new FakeStatusServer(Full) { CloseAfter = 1 };
        using var client = new OsesStatusClient(server.Path);

        OsesStatus first = client.GetStatus();
        OsesStatus second = client.GetStatus();

        Assert.Equal("home", first.Wifi.Ssid);
        Assert.Equal("home", second.Wifi.Ssid);
        Assert.Equal(2, server.Accepted);
    }

    [Fact]
    public void FallsBackWhenTheDaemonDoesNotAnswer()
    {
        using var server = new FakeStatusServer(null);
        using var client = new OsesStatusClient(server.Path);

        var clock = Stopwatch.StartNew();
        OsesStatus status = client.GetStatus();
        clock.Stop();

        AssertFallback(status);
        Assert.InRange(clock.ElapsedMilliseconds, 100, 1000);
        Assert.False(client.IsConnected);
    }

    [Fact]
    public void FallsBackWithoutSocket()
    {
        string missing = Path.Combine(Path.GetTempPath(), $"oses-missing-{Guid.NewGuid():N}.sock");
        using var client = new OsesStatusClient(missing);

        AssertFallback(client.GetStatus());
        Assert.False(client.IsConnected);
    }

    [Theory]
    [InlineData("""{"error":"unknown command"}""")]
    [InlineData("not json at all")]
    [InlineData("""{"time":"garbage","wifi":{"state":"connected"}}""")]
    public void FallsBackOnGarbage(string reply)
    {
        using var server = new FakeStatusServer(reply);
        using var client = new OsesStatusClient(server.Path);

        AssertFallback(client.GetStatus());
    }

    [Fact]
    public void RecoversWhenTheDaemonAppearsLater()
    {
        string path = Path.Combine(Path.GetTempPath(), $"oses-late-{Guid.NewGuid():N}.sock");
        using var client = new OsesStatusClient(path);
        AssertFallback(client.GetStatus());

        // Start a server on the same path afterwards.
        using var server = new FakeStatusServer(Full, path);
        OsesStatus status = client.GetStatus();

        Assert.Equal("home", status.Wifi.Ssid);
    }

    [Fact]
    public void DefaultsToRunDirSocketAndNeverThrows()
    {
        using var client = new OsesStatusClient();
        AssertFallback(client.GetStatus());
    }

    [Fact]
    public void ClampsBatteryPercent()
    {
        using var server = new FakeStatusServer(
            """{"time":"2026-12-17T17:53:00+07:00","wifi":{"state":"unavailable"},"battery":{"percent":103.4,"charging":true}}""");
        using var client = new OsesStatusClient(server.Path);

        Assert.Equal(new OsesBattery(100, true), client.GetStatus().Battery);
    }

    [Fact]
    public void GetStatusAfterDisposeReturnsFallback()
    {
        using var server = new FakeStatusServer(Full);
        var client = new OsesStatusClient(server.Path);
        client.Dispose();

        AssertFallback(client.GetStatus());
    }

    private static void AssertFallback(OsesStatus status)
    {
        Assert.Equal("unavailable", status.Wifi.State);
        Assert.Null(status.Wifi.Ssid);
        Assert.Null(status.Battery);
        Assert.True(Math.Abs((DateTimeOffset.Now - status.Time).TotalSeconds) < 5);
    }

}
