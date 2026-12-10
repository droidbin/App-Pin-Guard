using System.Collections.Concurrent;
using Xunit;

namespace UnitTests;

/// <summary>
/// Saving policy.json, secrets.json and ui.json while something else touches the file for a moment.
/// The reported failure was Windows error 1175 out of File.Replace, which a competing replacement produces.
/// </summary>
public sealed class PolicyStoreWriteTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("wap-store-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string Target(string name) => Path.Combine(_directory, name);

    private static void Write(string path, long marker)
    {
        switch (Path.GetFileName(path))
        {
            case "policy.json":
                PolicyStore.WriteAtomic(path, new PolicyDocument { Revision = marker });
                break;
            case "secrets.json":
                PolicyStore.WriteAtomic(path, new SecretsDocument { AppPin = new PinRecord { Version = marker } });
                break;
            default:
                PolicyStore.WriteAtomic(path, new UiSettings { IdleLockMinutes = (int)marker });
                break;
        }
    }

    // Its own thread, not the thread pool: a busy CI runner can keep a pool thread (and so the release)
    // waiting for seconds, past the save's retry budget, which made these tests fail now and then.
    private static Thread ReleaseLater(FileStream handle)
    {
        var release = new Thread(() =>
        {
            Thread.Sleep(250);
            handle.Dispose();
        }) { IsBackground = true };
        release.Start();
        return release;
    }

    private static long Read(string path) => Path.GetFileName(path) switch
    {
        "policy.json" => PolicyStore.Read<PolicyDocument>(path)!.Revision,
        "secrets.json" => PolicyStore.Read<SecretsDocument>(path)!.AppPin.Version,
        _ => PolicyStore.Read<UiSettings>(path)!.IdleLockMinutes,
    };

    [Theory]
    [InlineData("policy.json")]
    [InlineData("secrets.json")]
    [InlineData("ui.json")]
    public void SaveSurvivesAShortLockByAnotherProgram(string name)
    {
        var path = Target(name);
        Write(path, 1);

        // A scanner-like handle: reading, without allowing the file to be replaced.
        var handle = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var release = ReleaseLater(handle);

        Write(path, 2);

        release.Join();
        Assert.Equal(2, Read(path));
        Assert.Single(Directory.GetFiles(_directory));
    }

    [Theory]
    [InlineData("policy.json")]
    [InlineData("secrets.json")]
    [InlineData("ui.json")]
    public async Task SaveSurvivesACompetingReplacement(string name)
    {
        var path = Target(name);
        Write(path, 1);
        var failures = new ConcurrentBag<string>();

        // Two replacements at once is what yields ERROR_UNABLE_TO_REMOVE_REPLACED (1175).
        var writers = Enumerable.Range(0, 2).Select(_ => Task.Factory.StartNew(() =>
        {
            for (var i = 0; i < 150; i++)
            {
                try
                {
                    Write(path, 7);
                }
                catch (Exception ex)
                {
                    failures.Add($"{ex.GetType().Name} {ex.HResult & 0xFFFF} {ex.Message}");
                }
            }
        }, TaskCreationOptions.LongRunning)).ToArray();
        await Task.WhenAll(writers);

        Assert.Empty(failures.Distinct());
        Assert.Equal(7, Read(path));
        // Racing replacements can make Windows leave its own "name~RFxxxx.TMP" copy; none of ours may stay.
        Assert.DoesNotContain(Directory.GetFiles(_directory),
            file => file != path && !Path.GetFileName(file).StartsWith(name + "~RF", StringComparison.Ordinal));
    }

    // enforcement.txt (service) and the window agent's journal are plain text swapped in the same way.
    [Theory]
    [InlineData("enforcement.txt")]
    [InlineData("hidden-windows.txt")]
    public void TextFileSwapSurvivesAShortLock(string name)
    {
        var path = Target(name);
        File.WriteAllText(path, "old");
        File.WriteAllText(path + ".tmp", "new");
        var handle = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var release = ReleaseLater(handle);

        FileSwap.SwapIn(path + ".tmp", path);

        release.Join();
        Assert.Equal("new", File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(_directory));
    }

    [Theory]
    [InlineData("policy.json")]
    [InlineData("secrets.json")]
    [InlineData("ui.json")]
    public void ALastingLockKeepsTheStoredFileAndNamesIt(string name)
    {
        var path = Target(name);
        Write(path, 1);

        Exception? failure;
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            failure = Record.Exception(() => Write(path, 2));
        }

        Assert.IsType<IOException>(failure);
        Assert.Contains(name, failure!.Message);
        Assert.Equal(1, Read(path));
        Assert.Single(Directory.GetFiles(_directory));
    }
}
