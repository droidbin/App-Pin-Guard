using System.Diagnostics;
using System.Xml.Linq;
using WindowsAppProtector.Platform;
using Xunit;

namespace UnitTests;

public sealed class TrayIconLoaderTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "VERSION")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    private static string AppIconPath() => Path.Combine(RepoRoot(), "src", "Avalonia", "Assets", "AppIcon.ico");

    [Fact]
    public void LoadFromExecutable_ReturnsEmbeddedIcon()
    {
        // Any Windows exe with an icon resource stands in for the app exe here.
        var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "notepad.exe");
        if (!File.Exists(exe))
        {
            exe = Path.Combine(Environment.SystemDirectory, "notepad.exe");
        }

        var handle = TrayIconLoader.LoadFromExecutable(exe);
        Assert.NotEqual(IntPtr.Zero, handle);
        NativeMethods.DestroyIcon(handle);
    }

    [Fact]
    public void LoadFromExecutable_ReturnsZeroForMissingOrIconlessFile()
    {
        Assert.Equal(IntPtr.Zero, TrayIconLoader.LoadFromExecutable(null));
        Assert.Equal(IntPtr.Zero, TrayIconLoader.LoadFromExecutable(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".exe")));
        Assert.Equal(IntPtr.Zero, TrayIconLoader.LoadFromExecutable(typeof(TrayIconLoaderTests).Assembly.Location));
    }

    [Fact]
    public void LoadFromFile_LoadsAppIcon()
    {
        var handle = TrayIconLoader.LoadFromFile(AppIconPath());
        Assert.NotEqual(IntPtr.Zero, handle);
        NativeMethods.DestroyIcon(handle);
    }

    [Fact]
    public void Load_FallsBackToIcoFileWhenExeHasNoIcon()
    {
        var handle = TrayIconLoader.Load(typeof(TrayIconLoaderTests).Assembly.Location, AppIconPath(), out var owned);
        Assert.True(owned);
        Assert.NotEqual(IntPtr.Zero, handle);
        NativeMethods.DestroyIcon(handle);
    }

    [Fact]
    public void Load_FallsBackToStockIconWithoutOwnership()
    {
        var handle = TrayIconLoader.Load(null, Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".ico"), out var owned);
        Assert.False(owned);
        Assert.NotEqual(IntPtr.Zero, handle);
    }

    [Fact]
    public void AppProject_EmbedsAndShipsTheIcon()
    {
        var project = XDocument.Load(Path.Combine(RepoRoot(), "src", "Avalonia", "WindowsAppProtector.App.csproj"));
        Assert.Equal(@"Assets\AppIcon.ico", project.Descendants("ApplicationIcon").Single().Value);
        var item = project.Descendants("None").Single(e => (string?)e.Attribute("Update") == @"Assets\AppIcon.ico");
        Assert.Equal("PreserveNewest", (string?)item.Attribute("CopyToOutputDirectory"));
        Assert.Equal("PreserveNewest", (string?)item.Attribute("CopyToPublishDirectory"));
    }
}
