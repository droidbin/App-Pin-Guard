using System.Diagnostics;
using Xunit;

namespace UnitTests;

/// <summary>The randomized on-screen PIN keypad and the setting that turns it on.</summary>
public sealed class RandomPinPadTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("wap-pad-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void EveryLayoutHoldsEachDigitExactlyOnce()
    {
        for (int i = 0; i < 500; i++)
            Assert.Equal(Enumerable.Range(0, 10), PinPad.Shuffled().OrderBy(digit => digit));
    }

    [Fact]
    public void LayoutsDiffer()
    {
        var layouts = Enumerable.Range(0, 20).Select(_ => string.Concat(PinPad.Shuffled())).Distinct();
        Assert.True(layouts.Count() > 1);
    }

    [Fact]
    public void ShuffleIsFisherYates()
    {
        var bounds = new List<int>();
        int[] digits = PinPad.Shuffled(bound => { bounds.Add(bound); return 0; });

        Assert.Equal(new[] { 10, 9, 8, 7, 6, 5, 4, 3, 2 }, bounds);
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 0 }, digits);
    }

    [Fact]
    public void KeypadIsOffUnlessItWasTurnedOn()
    {
        Assert.False(new UiSettings().RandomizePinPad);

        string path = Path.Combine(_directory, "ui.json");
        File.WriteAllText(path, "{\"SchemaVersion\":1,\"CloseToBackground\":true}");
        Assert.False(PolicyStore.Read<UiSettings>(path)!.RandomizePinPad);
    }

    [Fact]
    public void KeypadSettingSurvivesSaving()
    {
        string path = Path.Combine(_directory, "ui.json");
        PolicyStore.WriteAtomic(path, new UiSettings { RandomizePinPad = true });

        Assert.Contains("\"RandomizePinPad\":true", File.ReadAllText(path));
        Assert.True(PolicyStore.Read<UiSettings>(path)!.RandomizePinPad);
    }

    // The gate cannot read ui.json, so the service tells it in the answer that asks for the PIN.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GateResponseCarriesTheKeypadChoice(bool random)
    {
        var sent = new GateResponse { Nonce = GateSpool.NewNonce(), Result = GateSpool.ResultPrompt, RandomKeypad = random };
        Assert.Equal(random, GateResponse.Parse(sent.Serialize()).RandomKeypad);
    }
}

/// <summary>The packaged Uninstall.bat, up to the point where it would start removing things.</summary>
public sealed class PackagedUninstallGateTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("wap-bat-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string Data => Path.Combine(_directory, "data", "Windows App Protector");

    private (int ExitCode, string Output) Run()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root!.FullName, "VERSION"))) root = root.Parent;
        string script = File.ReadAllText(Path.Combine(root.FullName, "src", "Installer", "Uninstall.bat"))
            .Replace("\r\n", "\n");
        int from = script.IndexOf("set \"WAP_SERVICE=", StringComparison.Ordinal);
        int to = script.IndexOf("\n:verify", StringComparison.Ordinal);
        Assert.True(from > 0 && to > from);
        // Everything before the first change to the system, with the two branches it can take replaced by markers.
        // Set inside the script: Windows rewrites ProgramFiles when it starts a process.
        string harness = "@echo off\nsetlocal\n" +
            "set \"ProgramFiles=" + Path.Combine(_directory, "programs") + "\"\n" +
            "set \"ProgramData=" + Path.Combine(_directory, "data") + "\"\n" +
            script.Substring(from, to - from) +
            "\n:verify\necho VERIFY\nexit /b 0\n:remove\necho REMOVE\nexit /b 0\n";
        string batch = Path.Combine(_directory, "gate.bat");
        File.WriteAllText(batch, harness.Replace("\n", "\r\n"));

        var start = new ProcessStartInfo("cmd.exe", "/d /c \"" + batch + "\"")
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
        };
        using var process = Process.Start(start)!;
        process.StandardInput.Close();
        string output = process.StandardOutput.ReadToEnd();
        Assert.True(process.WaitForExit(30000));
        return (process.ExitCode, output);
    }

    private void Store(string name, string content)
    {
        Directory.CreateDirectory(Data);
        File.WriteAllText(Path.Combine(Data, name), content);
    }

    [Fact]
    public void OnlyTheBackupLeftRestoresItAndRefusesToRemove()
    {
        Store("secrets.json.bak", "pin record");

        var result = Run();

        Assert.Equal(1, result.ExitCode);
        Assert.DoesNotContain("REMOVE", result.Output);
        Assert.Equal("pin record", File.ReadAllText(Path.Combine(Data, "secrets.json")));
    }

    [Fact]
    public void AStoredPinRefusesToRemoveAndIsNotOverwritten()
    {
        Store("secrets.json", "current");
        Store("secrets.json.bak", "older");

        var result = Run();

        Assert.Equal(1, result.ExitCode);
        Assert.DoesNotContain("REMOVE", result.Output);
        Assert.Equal("current", File.ReadAllText(Path.Combine(Data, "secrets.json")));
    }

    [Fact]
    public void NoStoredPinAllowsRemovingLeftovers()
    {
        Assert.Contains("REMOVE", Run().Output);
    }

    [Fact]
    public void AnInstalledProgramChecksThePinItself()
    {
        string programs = Path.Combine(_directory, "programs", "Windows App Protector");
        Directory.CreateDirectory(programs);
        File.WriteAllText(Path.Combine(programs, "WindowsAppProtector.Service.exe"), string.Empty);
        Store("secrets.json.bak", "pin record");

        Assert.Contains("VERIFY", Run().Output);
    }
}
