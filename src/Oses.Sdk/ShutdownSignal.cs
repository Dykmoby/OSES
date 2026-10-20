using System.Runtime.InteropServices;

namespace Oses.Sdk;

/// <summary>
/// Turns SIGTERM (sent by OSES on the "home" combo) and Ctrl+C into a flag the game loop polls,
/// so the game can save before it exits. OSES kills the game if it is still running 5 s later.
/// </summary>
public sealed class ShutdownSignal : IDisposable
{
    private readonly List<PosixSignalRegistration> _registrations = [];
    private volatile bool _requested;

    public ShutdownSignal()
    {
        Register(PosixSignal.SIGTERM);
        Register(PosixSignal.SIGINT);
    }

    public bool IsRequested => _requested;

    public void Dispose()
    {
        foreach (PosixSignalRegistration registration in _registrations)
            registration.Dispose();
        _registrations.Clear();
    }

    private void Register(PosixSignal signal)
    {
        try
        {
            _registrations.Add(PosixSignalRegistration.Create(signal, context =>
            {
                context.Cancel = true;
                _requested = true;
            }));
        }
        catch (PlatformNotSupportedException)
        {
            // Not every signal exists on every OS; the game can still be closed through its window.
        }
    }
}
