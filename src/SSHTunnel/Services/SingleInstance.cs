using System.Security.Principal;

namespace SSHTunnel.Services;

/// <summary>
/// Keeps one instance per Windows user (D10). A second launch signals the first to show its window and exits,
/// instead of opening the same ports again.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _activateEvent;
    private readonly RegisteredWaitHandle _registration;

    private SingleInstance(Mutex mutex, EventWaitHandle activateEvent, Action onActivate)
    {
        _mutex = mutex;
        _activateEvent = activateEvent;
        _registration = ThreadPool.RegisterWaitForSingleObject(
            activateEvent, (_, _) => onActivate(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    private static string BaseName(string? scope) =>
        $@"Local\SSHTunnel.SingleInstance.{WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName}{scope}";

    /// <summary>
    /// Returns the instance owner, or null after signalling the already-running instance.
    /// <paramref name="onActivate"/> runs on a thread-pool thread.
    /// <paramref name="scope"/> isolates tests from a real running instance.
    /// </summary>
    public static SingleInstance? TryAcquire(Action onActivate, string? scope = null)
    {
        var name = BaseName(scope);
        var mutex = new Mutex(initiallyOwned: true, name, out var createdNew);
        if (!createdNew)
        {
            mutex.Dispose();
            try
            {
                using var existing = EventWaitHandle.OpenExisting(name + ".Activate");
                existing.Set();
            }
            catch (WaitHandleCannotBeOpenedException)
            {
                // The other instance is still starting up or shutting down; nothing to signal.
            }

            return null;
        }

        var activate = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Activate");
        return new SingleInstance(mutex, activate, onActivate);
    }

    public void Dispose()
    {
        _registration.Unregister(null);
        _activateEvent.Dispose();
        _mutex.ReleaseMutex();
        _mutex.Dispose();
    }
}
