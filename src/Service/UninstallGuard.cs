using System;

// The PIN check in front of uninstalling (Service.exe --uninstall-verify, run by Uninstall.bat).
// It stops someone who is handed an elevated session from removing the protection with a double click. It cannot
// stop an administrator who deletes the service, the files or the registry keys by hand (docs/THREAT-MODEL.md).
internal static class UninstallGuard
{
    internal const int MaxTries = 5;
    private const int MaxDelaySeconds = 16;

    // True when there is no PIN to ask for, or the right one was entered. readPin returns an empty string to cancel.
    internal static bool Verify(PinRecord record, Func<LaunchAttemptState> load, Action<LaunchAttemptState> save,
        Func<string> readPin, Func<DateTime> utcNow, Action<TimeSpan> wait, Action<string> say)
    {
        if (record == null || !record.IsSet) return true;

        for (int attempt = 0; attempt < MaxTries; attempt++)
        {
            LaunchAttemptState state = load() ?? new LaunchAttemptState();
            DateTime now = utcNow();
            if (state.DeadlineUtcTicks > now.Ticks)
            {
                // A clock that was moved back must not turn a lockout of minutes into one of days.
                long latest = now.AddSeconds(LaunchAttemptState.MaxLockoutSeconds).Ticks;
                if (state.DeadlineUtcTicks > latest)
                {
                    state.DeadlineUtcTicks = latest;
                    save(state);
                }
                int seconds = (int)Math.Ceiling(TimeSpan.FromTicks(state.DeadlineUtcTicks - now.Ticks).TotalSeconds);
                say(UiLanguage.T("PIN 입력이 제한되어 있습니다. " + seconds + "초 후에 다시 실행하세요.",
                    "PIN entry is temporarily limited. Run this again in " + seconds + " seconds."));
                return false;
            }

            string pin = readPin();
            if (string.IsNullOrEmpty(pin)) return false;

            // Counted and stored before the check, so closing the window during it gives no free guess.
            state.Failed = Math.Min(state.Failed + 1, 15);
            int lockout = LaunchAttemptState.LockoutSeconds(state.Failed);
            state.DeadlineUtcTicks = lockout > 0 ? utcNow().AddSeconds(lockout).Ticks : 0;
            save(state);

            if (PinHash.Verify(pin, record))
            {
                save(new LaunchAttemptState());
                return true;
            }
            say(UiLanguage.T("PIN이 일치하지 않습니다.", "The PIN is incorrect."));
            wait(TimeSpan.FromSeconds(Math.Min(MaxDelaySeconds, 1 << Math.Min(state.Failed - 1, 4))));
        }
        return false;
    }
}
