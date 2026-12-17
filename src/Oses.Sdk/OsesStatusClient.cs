using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Oses.Sdk;

/// <summary>
/// Client of the status daemon (<c>oses-statusd</c>): one JSON line per <c>status\n</c> request over a Unix socket.
/// Keeps the connection and reconnects when it breaks. <see cref="GetStatus"/> never throws and never takes
/// longer than about 200 ms: on any failure it returns a local fallback (local time, Wi-Fi unavailable, no battery).
/// </summary>
public sealed class OsesStatusClient : IDisposable
{
    private const int TimeoutMs = 200;
    private const int MaxResponseBytes = 64 * 1024;
    private static readonly byte[] Request = "status\n"u8.ToArray();

    private readonly string _socketPath;
    private readonly object _lock = new();
    private Socket? _socket;
    private bool _disposed;

    public OsesStatusClient(string? socketPath = null)
    {
        _socketPath = !string.IsNullOrEmpty(socketPath)
            ? socketPath
            : OsesEnvironment.StatusSocketPath ?? Path.Combine(OsesPaths.RunDir, "status.sock");
    }

    /// <summary>True while a connection to the daemon is open (it may still turn out to be stale).</summary>
    public bool IsConnected
    {
        get
        {
            lock (_lock)
                return _socket is { Connected: true };
        }
    }

    public OsesStatus GetStatus()
    {
        lock (_lock)
        {
            if (_disposed)
                return Fallback();

            var clock = Stopwatch.StartNew();
            for (int attempt = 0; attempt < 2; attempt++)
            {
                bool reused = _socket != null;
                try
                {
                    return Query(clock);
                }
                catch (Exception ex) when (ex is SocketException or IOException or ObjectDisposedException
                    or JsonException or InvalidDataException or TimeoutException or AggregateException
                    or OperationCanceledException or FormatException)
                {
                    Disconnect();
                    // A stale kept-alive connection is the only case worth an immediate second try.
                    if (!reused || ex is TimeoutException || clock.ElapsedMilliseconds >= TimeoutMs)
                        break;
                }
            }
            return Fallback();
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            Disconnect();
        }
    }

    private OsesStatus Query(Stopwatch clock)
    {
        Socket socket = EnsureConnected(clock);

        socket.SendTimeout = Remaining(clock);
        socket.Send(Request);

        byte[] buffer = new byte[1024];
        int length = 0;
        while (true)
        {
            int newline = Array.IndexOf(buffer, (byte)'\n', 0, length);
            if (newline >= 0)
                return Parse(Encoding.UTF8.GetString(buffer, 0, newline));

            if (length == buffer.Length)
            {
                if (buffer.Length >= MaxResponseBytes)
                    throw new InvalidDataException("Status response is too long.");
                Array.Resize(ref buffer, buffer.Length * 2);
            }

            socket.ReceiveTimeout = Remaining(clock);
            int read;
            try
            {
                read = socket.Receive(buffer, length, buffer.Length - length, SocketFlags.None);
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.TimedOut)
            {
                throw new TimeoutException("Status daemon did not answer in time.", ex);
            }
            if (read == 0)
                throw new IOException("Status daemon closed the connection.");
            length += read;
        }
    }

    private Socket EnsureConnected(Stopwatch clock)
    {
        if (_socket != null)
            return _socket;

        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            using var cts = new CancellationTokenSource(Remaining(clock));
            try
            {
                socket.ConnectAsync(new UnixDomainSocketEndPoint(_socketPath), cts.Token).AsTask().GetAwaiter().GetResult();
            }
            catch (OperationCanceledException ex)
            {
                throw new TimeoutException("Status daemon did not accept the connection in time.", ex);
            }
        }
        catch
        {
            socket.Dispose();
            throw;
        }
        _socket = socket;
        return socket;
    }

    private static int Remaining(Stopwatch clock)
    {
        long left = TimeoutMs - clock.ElapsedMilliseconds;
        if (left <= 0)
            throw new TimeoutException("Status request timed out.");
        return (int)left;
    }

    private void Disconnect()
    {
        Socket? socket = _socket;
        _socket = null;
        if (socket == null)
            return;
        try { socket.Dispose(); }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException) { }
    }

    private static OsesStatus Parse(string line)
    {
        StatusDto? dto = JsonSerializer.Deserialize(line, SdkJsonContext.Default.StatusDto);
        if (dto == null || dto.Error != null || dto.Time == null)
            throw new InvalidDataException("Unexpected status response.");

        if (!DateTimeOffset.TryParse(dto.Time, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset time))
            throw new InvalidDataException("Bad time in status response.");

        string state = dto.Wifi?.State is "connected" or "disconnected" or "unavailable" ? dto.Wifi.State : "unavailable";
        bool connected = state == "connected";
        var wifi = new OsesWifi(state, connected ? dto.Wifi?.Ssid : null, connected ? dto.Wifi?.Signal : null);

        OsesBattery? battery = dto.Battery?.Percent is { } percent
            ? new OsesBattery((int)Math.Clamp(Math.Round(percent), 0, 100), dto.Battery.Charging)
            : null;

        return new OsesStatus(time, string.IsNullOrEmpty(dto.Tz) ? null : dto.Tz, wifi, battery);
    }

    private static OsesStatus Fallback() =>
        new(DateTimeOffset.Now, TimeZoneInfo.Local.Id, new OsesWifi("unavailable", null, null), null);
}
