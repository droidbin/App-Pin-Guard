using Xunit;

namespace UnitTests;

public sealed class GateReleaseTests
{
    private const string Sid = "S-1-5-21-1-2-3-1001";
    private const int Session = 2;

    private static EnforcementData Locked(params string[] ids)
    {
        var data = new EnforcementData { Revision = 1 };
        foreach (string id in ids)
            data.Apps.Add(new EnforcementApp { Id = id, Kind = EnforcementApp.KindWindow, Match = @"C:\apps\" + id + ".exe" });
        return data;
    }

    [Fact]
    public void Prompt_Stays_While_Its_App_Is_Locked()
    {
        bool seen = false;
        Assert.True(Locked("a", "b").AnyStillLocked(Session, Sid, new[] { "a" }, ref seen));
        Assert.True(seen);
    }

    [Fact]
    public void Unlock_All_Releases_Every_Individual_Prompt()
    {
        EnforcementData data = Locked("a", "b", "c");
        foreach (string id in new[] { "a", "b", "c" })
            data.Unlocks.Add(new EnforcementUnlock { Session = Session, Sid = Sid, AppId = id });

        foreach (string id in new[] { "a", "b", "c" })
        {
            bool seen = true;
            Assert.False(data.AnyStillLocked(Session, Sid, new[] { id }, ref seen));
        }
    }

    [Fact]
    public void Group_Prompt_Waits_Until_Every_App_Is_Unlocked()
    {
        EnforcementData data = Locked("a", "b");
        data.Unlocks.Add(new EnforcementUnlock { Session = Session, Sid = Sid, AppId = "a" });
        bool seen = true;
        Assert.True(data.AnyStillLocked(Session, Sid, new[] { "a", "b" }, ref seen));
    }

    [Fact]
    public void Unlock_For_Another_Session_Or_User_Does_Not_Release()
    {
        EnforcementData data = Locked("a");
        data.Unlocks.Add(new EnforcementUnlock { Session = Session + 1, Sid = Sid, AppId = "a" });
        data.Unlocks.Add(new EnforcementUnlock { Session = Session, Sid = "S-1-5-21-9", AppId = "a" });
        bool seen = true;
        Assert.True(data.AnyStillLocked(Session, Sid, new[] { "a" }, ref seen));
    }

    [Fact]
    public void Removed_Lock_Releases_Only_After_It_Was_Seen_Locked()
    {
        EnforcementData empty = Locked();
        bool seen = false;
        // Not yet seen locked (launch prompt racing the first write): stay open.
        Assert.True(empty.AnyStillLocked(Session, Sid, new[] { "a" }, ref seen));

        Assert.True(Locked("a").AnyStillLocked(Session, Sid, new[] { "a" }, ref seen));
        Assert.False(empty.AnyStillLocked(Session, Sid, new[] { "a" }, ref seen));
    }
}

public sealed class EnforcementSignalTests
{
    private static string NewName()
    {
        return @"Local\WAP.Test." + Guid.NewGuid().ToString("N");
    }

    [Fact]
    public void Wakes_On_Signal_And_Looks_Again_After_The_Hold()
    {
        string name = NewName();
        using var service = new EventWaitHandle(false, EventResetMode.ManualReset, name);
        int calls = 0;
        using var twice = new CountdownEvent(2);
        using (var signal = new EnforcementSignal(name, () => { Interlocked.Increment(ref calls); if (!twice.IsSet) twice.Signal(); }, _ => { }))
        {
            signal.Start();
            Thread.Sleep(100);
            Assert.Equal(0, Volatile.Read(ref calls));

            service.Set();
            Thread.Sleep(300);
            service.Reset();
            Assert.True(twice.Wait(5000));
            Thread.Sleep(EnforcementSignal.SignalHoldMilliseconds + 200);
            // One change held set for 300 ms: woken once, then one second look, not a busy loop.
            Assert.Equal(2, Volatile.Read(ref calls));
        }
    }

    [Fact]
    public void Opens_The_Event_When_It_Appears_Later()
    {
        string name = NewName();
        using var woke = new ManualResetEventSlim(false);
        using (var signal = new EnforcementSignal(name, () => woke.Set(), _ => { }))
        {
            signal.Start();
            Thread.Sleep(200);
            using var service = new EventWaitHandle(false, EventResetMode.ManualReset, name);
            service.Set();
            Assert.True(woke.Wait(EnforcementSignal.ReopenMilliseconds + 3000));
        }
    }

    [Fact]
    public void Dispose_Stops_Without_Calling_Back()
    {
        string name = NewName();
        using var service = new EventWaitHandle(false, EventResetMode.ManualReset, name);
        int calls = 0;
        var signal = new EnforcementSignal(name, () => Interlocked.Increment(ref calls), _ => { });
        signal.Start();
        Thread.Sleep(100);
        signal.Dispose();
        service.Set();
        Thread.Sleep(200);
        Assert.Equal(0, Volatile.Read(ref calls));
    }

    [Fact]
    public void A_Failing_Callback_Is_Reported_Not_Thrown()
    {
        string name = NewName();
        using var service = new EventWaitHandle(true, EventResetMode.ManualReset, name);
        using var reported = new ManualResetEventSlim(false);
        Exception? error = null;
        using (var signal = new EnforcementSignal(name, () => throw new InvalidOperationException("boom"), ex => { error = ex; reported.Set(); }))
        {
            signal.Start();
            Assert.True(reported.Wait(5000));
        }
        Assert.IsType<InvalidOperationException>(error);
    }
}
