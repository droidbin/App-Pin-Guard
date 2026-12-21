using System;
using System.IO;
#if !NET
using System.Security.AccessControl;
#endif
using System.Threading;

// Wakes an open Gate PIN prompt as soon as the service rewrites enforcement.txt (Global\WAP.EnforcementChanged), so a
// prompt whose apps were unlocked elsewhere ("unlock all", the group prompt) closes at once instead of on the next
// 500 ms poll, which stays as the fallback. The callback runs on this class's own background thread.
internal sealed class EnforcementSignal : IDisposable
{
    // The service holds the manual-reset event set for about 300 ms after each change.
    internal const int SignalHoldMilliseconds = 350;
    internal const int ReopenMilliseconds = 2000;

    private readonly string eventName;
    private readonly Action changed;
    private readonly Action<Exception> failed;
    private readonly ManualResetEvent stop = new ManualResetEvent(false);
    private Thread thread;
    private int disposed;

    internal EnforcementSignal(string eventName, Action changed, Action<Exception> failed)
    {
        this.eventName = eventName;
        this.changed = changed;
        this.failed = failed;
    }

    internal void Start()
    {
        thread = new Thread(Run) { IsBackground = true, Name = "WAP.EnforcementSignal" };
        thread.Start();
    }

    private void Run()
    {
        EventWaitHandle signal = null;
        try
        {
            while (true)
            {
                if (signal == null)
                {
                    signal = TryOpen(eventName);
                    // Not there (service stopped or restarting): the poll still works; try again a little later.
                    if (signal == null)
                    {
                        if (stop.WaitOne(ReopenMilliseconds)) return;
                        continue;
                    }
                }
                if (WaitHandle.WaitAny(new WaitHandle[] { stop, signal }) == 0) return;
                changed();
                // Wait out the time the event stays set so one change wakes the prompt once, then look a second
                // time in case the first read raced the file swap.
                if (stop.WaitOne(SignalHoldMilliseconds)) return;
                changed();
            }
        }
        catch (Exception ex)
        {
            // Never take the prompt down: the poll keeps closing it.
            if (failed != null) failed(ex);
        }
        finally
        {
            if (signal != null) signal.Dispose();
        }
    }

    private static EventWaitHandle TryOpen(string name)
    {
        try
        {
#if NET
            // Built into the .NET 8 app and tests, which only need waiting; the rights overload is .NET Framework's.
            return OperatingSystem.IsWindows() ? EventWaitHandle.OpenExisting(name) : null;
#else
            return EventWaitHandle.OpenExisting(name, EventWaitHandleRights.Synchronize);
#endif
        }
        catch (WaitHandleCannotBeOpenedException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (IOException) { return null; }
    }

    public void Dispose()
    {
        // Idempotent: a second call (prompt closed from two paths) must not touch the released stop event.
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        stop.Set();
        // Only release the stop event once the thread has seen it.
        if (thread == null || thread.Join(1000)) stop.Dispose();
    }
}
