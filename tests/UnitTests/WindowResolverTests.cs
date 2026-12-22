using Xunit;

namespace UnitTests;

// Only the paths that never reach the Win32 calls: with no apps configured Resolve returns before it
// touches user32/kernel32, so these run on any CI machine.
public class WindowResolverTests
{
    [Fact]
    public void Resolve_WithoutCallingSetApps_ReturnsFalseAndDefaultResolution()
    {
        var resolver = new WindowResolver();
        bool matched = resolver.Resolve(new IntPtr(1234), out WindowResolver.Resolution resolution);
        Assert.False(matched);
        Assert.Null(resolution.App);
        Assert.Null(resolution.Path);
        Assert.Equal(0L, resolution.StartTicks);
    }

    [Fact]
    public void Resolve_AfterSetAppsWithNull_ReturnsFalseAndDefaultResolution()
    {
        var resolver = new WindowResolver();
        resolver.SetApps(new List<EnforcementApp>
        {
            new() { Id = "app-1", Kind = EnforcementApp.KindWindow, Match = @"C:\Apps\Sample.exe" }
        });
        resolver.SetApps(null!);
        bool matched = resolver.Resolve(new IntPtr(5678), out WindowResolver.Resolution resolution);
        Assert.False(matched);
        Assert.Null(resolution.App);
        Assert.Null(resolution.Path);
        Assert.Equal(0L, resolution.StartTicks);
    }

    [Fact]
    public void Resolve_AfterSetAppsWithEmptyList_ReturnsFalseForZeroAndNonZeroHandles()
    {
        var resolver = new WindowResolver();
        resolver.SetApps(Array.Empty<EnforcementApp>());
        Assert.False(resolver.Resolve(IntPtr.Zero, out _));
        Assert.False(resolver.Resolve(new IntPtr(1), out _));
    }

    [Fact]
    public void Reset_CanBeCalledRepeatedlyBeforeAndAfterSetApps()
    {
        var resolver = new WindowResolver();
        resolver.Reset();
        resolver.SetApps(new List<EnforcementApp>
        {
            new() { Id = "pkg-1", Kind = EnforcementApp.KindPackage, Match = "Contoso.App_8wekyb3d8bbwe" }
        });
        resolver.Reset();
        resolver.SetApps(Array.Empty<EnforcementApp>());
        Assert.False(resolver.Resolve(new IntPtr(99), out _));
    }
}
