namespace WindowsAppProtector.Platform;

/// <summary>
/// Picks the notification-area icon: the icon embedded in the running exe first (it is always there,
/// whatever the install folder holds), then the loose .ico file, then the stock application icon.
/// </summary>
internal static class TrayIconLoader
{
    /// <summary>Loads the tray icon. <paramref name="owned"/> says whether the caller must DestroyIcon it.</summary>
    public static IntPtr Load(string? executablePath, string? iconFilePath, out bool owned)
    {
        var handle = LoadFromExecutable(executablePath);
        if (handle == IntPtr.Zero)
        {
            handle = LoadFromFile(iconFilePath);
        }

        owned = handle != IntPtr.Zero;
        return owned ? handle : NativeMethods.LoadIcon(IntPtr.Zero, NativeMethods.IdiApplication);
    }

    /// <summary>The small (tray-sized) version of the first icon embedded in the file, or zero.</summary>
    public static IntPtr LoadFromExecutable(string? executablePath)
    {
        if (string.IsNullOrEmpty(executablePath) || !File.Exists(executablePath))
        {
            return IntPtr.Zero;
        }

        var small = new IntPtr[1];
        var large = new IntPtr[1];
        var extracted = NativeMethods.ExtractIconEx(executablePath, 0, large, small, 1);
        if (extracted == 0 || extracted == uint.MaxValue)
        {
            return IntPtr.Zero;
        }

        if (small[0] != IntPtr.Zero)
        {
            if (large[0] != IntPtr.Zero)
            {
                NativeMethods.DestroyIcon(large[0]);
            }

            return small[0];
        }

        return large[0];
    }

    /// <summary>The .ico file loaded at the small-icon size, or zero.</summary>
    public static IntPtr LoadFromFile(string? iconFilePath)
    {
        if (string.IsNullOrEmpty(iconFilePath) || !File.Exists(iconFilePath))
        {
            return IntPtr.Zero;
        }

        return NativeMethods.LoadImage(
            IntPtr.Zero,
            iconFilePath,
            NativeMethods.ImageIcon,
            NativeMethods.GetSystemMetrics(NativeMethods.SmCxSmIcon),
            NativeMethods.GetSystemMetrics(NativeMethods.SmCySmIcon),
            NativeMethods.LrLoadFromFile);
    }
}
