using System.Runtime.InteropServices;

namespace RankOverlay.Windows;

/// <summary>Keeps one process per edition and lets later launches show the running one.</summary>
internal sealed class SingleInstance : IDisposable
{
    private const int AnyProcess = -1;
    private readonly Mutex _owner;
    private readonly EventWaitHandle _activate;
    private RegisteredWaitHandle? _listener;

    private SingleInstance(Mutex owner, EventWaitHandle activate)
    {
        _owner = owner;
        _activate = activate;
    }

    /// <summary>Returns null after asking the running instance to show itself.</summary>
    internal static SingleInstance? Acquire(string name)
    {
        var activate = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{name}.Activate");
        var owner = new Mutex(true, $@"Local\{name}.Instance", out var created);
        if (created) return new(owner, activate);

        owner.Dispose();
        // Windows only lets the running instance take the foreground if this process allows it.
        AllowSetForegroundWindow(AnyProcess);
        activate.Set();
        activate.Dispose();
        return null;
    }

    internal void OnActivate(Action show) =>
        _listener = ThreadPool.RegisterWaitForSingleObject(_activate, (_, _) => show(), null, Timeout.Infinite, false);

    public void Dispose()
    {
        _listener?.Unregister(null);
        _owner.ReleaseMutex();
        _owner.Dispose();
        _activate.Dispose();
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int processId);
}
