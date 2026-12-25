using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.ServiceProcess;
using System.Text;
using System.Threading;

internal static class Program
{
    private static int Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs e)
        {
            Exception ex = e.ExceptionObject as Exception;
            if (ex != null) WapLog.FatalException("service", ServiceLog.Path, "service.fatal", ex);
            ServiceLog.EventLogEntry("Unhandled exception: " + (ex == null ? "unknown" : ex.ToString()), EventLogEntryType.Error);
        };

        if (args.Any(arg => string.Equals(arg, "--console", StringComparison.OrdinalIgnoreCase)))
        {
            using (var worker = new ProtectionWorker())
            {
                worker.Start();
                Console.WriteLine(ProductBrand.Name + " service worker is running. Press Enter to stop.");
                Console.ReadLine();
                worker.Stop();
            }
            return 0;
        }

        // Run by Uninstall.bat first; exit code 0 lets the removal go on.
        if (args.Any(arg => string.Equals(arg, "--uninstall-verify", StringComparison.OrdinalIgnoreCase)))
            return UninstallVerify.Run();

        // Run by Uninstall.bat before the service is stopped: unlock everything so the agent restores hidden
        // windows, wait until the service has applied it, then tell the agents to exit.
        if (args.Any(arg => string.Equals(arg, "--uninstall-prepare", StringComparison.OrdinalIgnoreCase)))
            return UninstallPrepare.Run();

        ServiceBase.Run(new AppPinGuardService());
        return 0;
    }

    private sealed class AppPinGuardService : ServiceBase
    {
        private readonly ProtectionWorker worker = new ProtectionWorker();

        public AppPinGuardService()
        {
            ServiceName = WapPaths.ServiceName;
            CanStop = true;
            CanShutdown = true;
            CanHandleSessionChangeEvent = true;
            CanHandlePowerEvent = true;
        }

        protected override void OnStart(string[] args)
        {
            try { worker.Start(); }
            catch (Exception ex)
            {
                WapLog.FatalException("service", ServiceLog.Path, "service.start.failed", ex);
                ServiceLog.EventLogEntry("Service failed to start: " + ex, EventLogEntryType.Error);
                throw;
            }
        }

        protected override void OnStop() { worker.Stop(); }

        protected override void OnShutdown() { worker.Stop(); }

        protected override void OnSessionChange(SessionChangeDescription change)
        {
            switch (change.Reason)
            {
                case SessionChangeReason.SessionLock:
                case SessionChangeReason.ConsoleDisconnect:
                case SessionChangeReason.RemoteDisconnect:
                    worker.RevokeLaunchGrants();
                    break;
                case SessionChangeReason.SessionLogoff:
                    worker.RevokeSession(change.SessionId);
                    break;
                case SessionChangeReason.SessionLogon:
                case SessionChangeReason.SessionUnlock:
                case SessionChangeReason.ConsoleConnect:
                case SessionChangeReason.RemoteConnect:
                    worker.ReconcileAgents();
                    break;
            }
        }

        protected override bool OnPowerEvent(PowerBroadcastStatus status)
        {
            if (status == PowerBroadcastStatus.Suspend || status == PowerBroadcastStatus.ResumeAutomatic)
                worker.RevokeLaunchGrants();
            return true;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) worker.Dispose();
            base.Dispose(disposing);
        }
    }
}

// The console side of UninstallGuard: PIN typed by hand (masked, never piped in), attempts kept across runs.
internal static class UninstallVerify
{
    private const int MaxPinLength = 32;

    internal static int Run()
    {
        try
        {
            PolicyStore.HealDocuments();
            // Throws on a secrets file that cannot be used and has no backup: the PIN cannot be checked, so refuse.
            PinRecord record = PolicyStore.LoadSecrets().AppPin;
            if (!record.IsSet) return 0;
            if (Console.IsInputRedirected)
            {
                Console.Error.WriteLine(UiLanguage.T("PIN은 키보드로 직접 입력해야 합니다.", "The PIN has to be typed on the keyboard."));
                return 1;
            }

            string attempts = Path.Combine(WapPaths.AttemptsDir, "uninstall.json");
            bool verified = UninstallGuard.Verify(record,
                delegate
                {
                    try { return PolicyStore.Read<LaunchAttemptState>(attempts) ?? new LaunchAttemptState(); }
                    catch (InvalidDataException) { return new LaunchAttemptState(); }
                },
                // A count that cannot be stored throws, which refuses the uninstall.
                delegate(LaunchAttemptState state) { PolicyStore.WriteAtomic(attempts, state); },
                ReadPin,
                delegate { return DateTime.UtcNow; },
                delegate(TimeSpan delay) { Thread.Sleep(delay); },
                delegate(string message) { Console.WriteLine(message); });
            return verified ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(UiLanguage.T("PIN을 확인할 수 없습니다: ", "The PIN could not be checked: ") + ex.Message);
            return 1;
        }
    }

    private static string ReadPin()
    {
        // Keys typed (or injected) before the prompt appeared do not count.
        while (Console.KeyAvailable) Console.ReadKey(true);
        Console.Write(UiLanguage.T("제거하려면 PIN을 입력하세요 (취소: Esc): ", "Enter your PIN to uninstall (Esc cancels): "));
        var pin = new StringBuilder();
        while (true)
        {
            ConsoleKeyInfo key = Console.ReadKey(true);
            if (key.Key == ConsoleKey.Enter) break;
            if (key.Key == ConsoleKey.Escape) { pin.Length = 0; break; }
            if (key.Key == ConsoleKey.Backspace)
            {
                if (pin.Length == 0) continue;
                pin.Length--;
                Console.Write("\b \b");
            }
            else if (!char.IsControl(key.KeyChar) && pin.Length < MaxPinLength)
            {
                pin.Append(key.KeyChar);
                Console.Write('*');
            }
        }
        Console.WriteLine();
        return pin.ToString();
    }
}

internal static class UninstallPrepare
{
    internal static int Run()
    {
        try
        {
            PolicyDocument policy = PolicyStore.LoadPolicy();
            if (policy != null)
            {
                foreach (AppPolicy app in policy.Apps) app.Locked = false;
                long revision = PolicyStore.SavePolicy(policy);
                Signal(WapPaths.PolicyChangedEvent);
                if (!WaitForApplied(revision, TimeSpan.FromSeconds(5)))
                    Console.Error.WriteLine("The service did not confirm the unlock in time; continuing.");
                // Give the agents a moment to read the cleared enforcement file and restore their windows:
                // an agent that gets the stop event leaves hidden windows hidden.
                Thread.Sleep(2000);
            }
            Signal(WapPaths.AgentStopEvent);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Uninstall preparation failed: " + ex.Message);
            return 1;
        }
    }

    private static void Signal(string name)
    {
        try
        {
            using (EventWaitHandle handle = EventWaitHandle.OpenExisting(name, System.Security.AccessControl.EventWaitHandleRights.Modify))
                handle.Set();
        }
        catch (WaitHandleCannotBeOpenedException) { }
    }

    private static bool WaitForApplied(long revision, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                StatusDocument status = PolicyStore.Read<StatusDocument>(WapPaths.StatusFile);
                if (status != null && status.AppliedRevision >= revision) return true;
            }
            catch (Exception) { }
            Thread.Sleep(100);
        }
        return false;
    }
}
