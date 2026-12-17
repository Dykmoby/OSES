using System.Net.Sockets;
using System.Text;

namespace Oses.Sdk.Tests;

/// <summary>Minimal stand-in for oses-statusd: answers each "status\n" line with a fixed reply.</summary>
internal sealed class FakeStatusServer : IDisposable
{
    private readonly Socket _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly List<Socket> _clients = [];
    private int _accepted;

    public string Path { get; }
    public int Accepted => Volatile.Read(ref _accepted);

    /// <summary>The reply line (without newline); null = accept but never answer.</summary>
    public string? Reply { get; set; }

    /// <summary>Close the connection after this many answers (0 = keep open).</summary>
    public int CloseAfter { get; set; }

    public FakeStatusServer(string? reply, string? path = null)
    {
        Reply = reply;
        Path = path ?? System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"oses-st-{Guid.NewGuid():N}.sock");
        _listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        _listener.Bind(new UnixDomainSocketEndPoint(Path));
        _listener.Listen(8);
        _ = Task.Run(AcceptLoop);
    }

    private async Task AcceptLoop()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                Socket client = await _listener.AcceptAsync(_cts.Token);
                lock (_clients) _clients.Add(client);
                Interlocked.Increment(ref _accepted);
                _ = Task.Run(() => Serve(client));
            }
        }
        catch (Exception) { }
    }

    private async Task Serve(Socket client)
    {
        byte[] buffer = new byte[256];
        int answers = 0;
        try
        {
            var pending = new StringBuilder();
            while (!_cts.IsCancellationRequested)
            {
                int n = await client.ReceiveAsync(buffer, _cts.Token);
                if (n == 0) return;
                pending.Append(Encoding.UTF8.GetString(buffer, 0, n));
                while (pending.ToString().IndexOf('\n') is var i and >= 0)
                {
                    string line = pending.ToString(0, i);
                    pending.Remove(0, i + 1);
                    string? reply = Reply;
                    if (reply == null) continue;
                    string response = line == "status" ? reply : "{\"error\":\"unknown command\"}";
                    await client.SendAsync(Encoding.UTF8.GetBytes(response + "\n"), _cts.Token);
                    answers++;
                    if (CloseAfter > 0 && answers >= CloseAfter)
                    {
                        client.Dispose();
                        return;
                    }
                }
            }
        }
        catch (Exception) { }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _listener.Dispose();
        lock (_clients)
            foreach (Socket c in _clients) c.Dispose();
        try { File.Delete(Path); } catch (IOException) { }
    }
}
