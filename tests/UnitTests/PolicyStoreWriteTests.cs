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

    [Fact]
    public void ReadReturnsNullForAMissingFile()
    {
        Assert.Null(PolicyStore.Read<PolicyDocument>(Target("policy.json")));
        Assert.Null(PolicyStore.Read<PolicyDocument>(Path.Combine(_directory, "no-such-folder", "policy.json")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ not json")]
    [InlineData("null")]
    [InlineData("{\"Revision\": \"abc\"}")]
    public void ReadReportsAnUnusableFileAsInvalidData(string content)
    {
        var path = Target("policy.json");
        File.WriteAllText(path, content);
        Assert.Throws<InvalidDataException>(() => PolicyStore.Read<PolicyDocument>(path));
    }

    [Fact]
    public void ReadRefusesAnOversizedFileWithoutLoadingIt()
    {
        var path = Target("ui.json");
        using (var stream = new FileStream(path, FileMode.Create))
            stream.SetLength(PolicyStore.MaxFileBytes + 1);
        Assert.Throws<InvalidDataException>(() => PolicyStore.Read<UiSettings>(path));
    }

    [Fact]
    public void SwapInFailsAtOnceWhenTheTemporaryFileIsGone()
    {
        var path = Target("policy.json");
        Write(path, 1);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.ThrowsAny<IOException>(() => FileSwap.SwapIn(path + ".missing.tmp", path));
        Assert.True(watch.ElapsedMilliseconds < 1000, "should not retry for a temporary file that does not exist");
        Assert.Equal(1, Read(path));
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
        // Racing replacements made Windows leave its own "name~RFxxxx.TMP" copy; neither that nor ours may stay.
        Assert.Single(Directory.GetFiles(_directory));
    }

    // The copy File.Replace could not delete (a scanner had the old file open) and a temporary file whose
    // delete was refused, both from earlier saves: the next save removes them.
    [Theory]
    [InlineData("policy.json")]
    [InlineData("secrets.json")]
    [InlineData("ui.json")]
    public void SaveRemovesLeftoversOfEarlierSaves(string name)
    {
        var path = Target(name);
        Write(path, 1);
        var replaceLeftover = path + "~RF1a2b3c.TMP";
        var staleTemporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(replaceLeftover, "previous contents");
        File.WriteAllText(staleTemporary, "half written");
        File.SetLastWriteTimeUtc(staleTemporary, DateTime.UtcNow - FileSwap.StaleTemporaryAge - TimeSpan.FromMinutes(1));

        Write(path, 2);

        Assert.Equal(2, Read(path));
        Assert.Equal(new[] { path }, Directory.GetFiles(_directory));
    }

    [Fact]
    public void SaveKeepsOtherFilesAndAFreshTemporaryOfAnotherWriter()
    {
        var path = Target("secrets.json");
        Write(path, 1);
        var fresh = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var otherLeftover = Target("policy.json") + "~RF1a2b3c.TMP";
        var unrelated = new[] { Target("secrets.json.bak"), Target("secrets.json~RFnothex.TMP"), Target("secrets.json.tmp") };
        File.WriteAllText(fresh, "in flight");
        File.WriteAllText(otherLeftover, "x");
        foreach (var file in unrelated) File.WriteAllText(file, "x");

        Write(path, 2);

        Assert.Equal(2, Read(path));
        Assert.True(File.Exists(fresh));
        Assert.True(File.Exists(otherLeftover));
        Assert.All(unrelated, file => Assert.True(File.Exists(file)));
    }

    // A leftover still held by the scanner cannot go yet; the save must succeed anyway and a later one removes it.
    [Fact]
    public void ALeftoverStillHeldOpenDoesNotFailTheSave()
    {
        var path = Target("secrets.json");
        Write(path, 1);
        var leftover = path + "~RF00ff.TMP";
        File.WriteAllText(leftover, "previous contents");

        using (new FileStream(leftover, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Write(path, 2);
            Assert.True(File.Exists(leftover));
        }
        Assert.Equal(2, Read(path));

        Write(path, 3);
        Assert.Equal(new[] { path }, Directory.GetFiles(_directory));
    }

    [Theory]
    [InlineData("secrets.json", "secrets.json~RF1a2b3c.TMP", true)]
    [InlineData("secrets.json", "SECRETS.JSON~rfABCDEF.tmp", true)]
    [InlineData("secrets.json", "secrets.json~RF.TMP", false)]
    [InlineData("secrets.json", "secrets.json~RFzz.TMP", false)]
    [InlineData("secrets.json", "policy.json~RF1a2b.TMP", false)]
    [InlineData("secrets.json", "secrets.json", false)]
    public void RecognisesReplaceLeftovers(string name, string candidate, bool expected)
    {
        Assert.Equal(expected, FileSwap.IsReplaceLeftover(name, candidate));
    }

    [Theory]
    [InlineData("secrets.json~RF1a2b3c.TMP", true)]
    [InlineData("secrets.json.0123456789abcdef0123456789abcdef.tmp", true)]
    [InlineData("secrets.json", false)]
    [InlineData("policy.json", false)]
    public void TheServiceWatcherIgnoresSwapTemporaries(string name, bool expected)
    {
        Assert.Equal(expected, FileSwap.IsSwapTemporary(name));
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
