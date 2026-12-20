using System.Text.RegularExpressions;
using Xunit;

namespace UnitTests;

/// <summary>Randomized PIN keypad: every layout is complete, and no digit is favoured.</summary>
public sealed class PinPadEdgeCaseTests
{
    private static readonly int[] AllDigits = Enumerable.Range(0, 10).ToArray();

    [Fact]
    public void LayoutIsNeverEmptyAndHasTenKeys()
    {
        for (int i = 0; i < 200; i++)
        {
            int[] layout = PinPad.Shuffled();
            Assert.Equal(10, layout.Length);
            Assert.All(layout, digit => Assert.InRange(digit, 0, 9));
        }
    }

    [Fact]
    public void ExtremeRandomSourcesStillGiveEachDigitOnce()
    {
        // Always the last index (no swap) and always index 0 (maximal movement).
        Assert.Equal(AllDigits, PinPad.Shuffled(bound => bound - 1));
        Assert.Equal(AllDigits, PinPad.Shuffled(bound => bound - 1).OrderBy(d => d));
        Assert.Equal(AllDigits, PinPad.Shuffled(_ => 0).OrderBy(d => d));
    }

    [Fact]
    public void EveryPositionIsReachableByEveryDigit()
    {
        // Each of the 10! orders is reachable only if each digit can land on each key.
        var seen = new bool[10, 10];
        var random = new Random(12345);
        for (int i = 0; i < 3000; i++)
        {
            int[] layout = PinPad.Shuffled(bound => random.Next(bound));
            for (int key = 0; key < 10; key++) seen[key, layout[key]] = true;
        }
        foreach (bool reached in seen) Assert.True(reached);
    }

    [Fact]
    public void FirstKeyIsNotBiasedTowardAnyDigit()
    {
        const int runs = 20000;
        var counts = new int[10];
        for (int i = 0; i < runs; i++) counts[PinPad.Shuffled()[0]]++;

        // Expected 2000 each, standard deviation about 42: a 300 margin only fails for a real bias.
        Assert.All(counts, count => Assert.InRange(count, 1700, 2300));
    }

    [Fact]
    public void LayoutIsNotTheFixedOrder()
    {
        var layouts = Enumerable.Range(0, 100).Select(_ => string.Concat(PinPad.Shuffled())).ToList();
        Assert.True(layouts.Distinct().Count() > 50);
    }
}

/// <summary>PIN entry boundaries: what the check accepts and what it refuses.</summary>
public sealed class PinEntryBoundaryTests
{
    private static readonly PinRecord Record = PinHash.Create("012345");

    [Theory]
    [InlineData("012345", true)]
    [InlineData("12345", false)]     // leading zero is part of the PIN
    [InlineData("0123456", false)]
    [InlineData("012345 ", false)]
    [InlineData(" 012345", false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("\t\n", false)]
    [InlineData("٠١٢٣٤٥", false)]    // Arabic-Indic digits are not the same PIN
    [InlineData("０１２３４５", false)] // full-width digits are not the same PIN
    public void OnlyTheExactPinIsAccepted(string typed, bool expected)
    {
        Assert.Equal(expected, PinHash.Verify(typed, Record));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(32)]
    [InlineData(1000)]
    public void PinsOfAnyReasonableLengthRoundTrip(int length)
    {
        string pin = new string('7', length);
        var record = PinHash.Create(pin);
        Assert.True(PinHash.Verify(pin, record));
        Assert.False(PinHash.Verify(pin + "7", record));
        Assert.False(PinHash.Verify(pin.Substring(1), record));
    }

    [Fact]
    public void RecordWithAnAbsurdIterationCountIsRefusedWithoutWorking()
    {
        var record = PinHash.Create("1234");
        record.Iterations = PinHash.MaxIterations + 1;
        Assert.False(PinHash.Verify("1234", record));
    }

    [Fact]
    public void SamePinGivesDifferentRecords()
    {
        var a = PinHash.Create("1234");
        var b = PinHash.Create("1234");
        Assert.NotEqual(a.Salt, b.Salt);
        Assert.NotEqual(a.Hash, b.Hash);
    }

    [Fact]
    public void RecordWithTruncatedHashOrSaltIsRefused()
    {
        var truncatedHash = PinHash.Create("1234");
        truncatedHash.Hash = Convert.ToBase64String(new byte[16]);
        var truncatedSalt = PinHash.Create("1234");
        truncatedSalt.Salt = Convert.ToBase64String(new byte[8]);

        Assert.False(PinHash.Verify("1234", truncatedHash));
        Assert.False(PinHash.Verify("1234", truncatedSalt));
        Assert.False(PinHash.IsValid(truncatedHash));
        Assert.False(PinHash.IsValid(truncatedSalt));
    }
}

/// <summary>The uninstall PIN check at its limits.</summary>
public sealed class UninstallGuardBoundaryTests
{
    private readonly PinRecord _record = PinHash.Create("482913");
    private LaunchAttemptState _stored = new();
    private DateTime _now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private bool Run(PinRecord? record, Queue<string> typed, List<string>? said = null) =>
        UninstallGuard.Verify(record!,
            () => new LaunchAttemptState { Failed = _stored.Failed, DeadlineUtcTicks = _stored.DeadlineUtcTicks },
            state => _stored = state,
            () => typed.Count == 0 ? string.Empty : typed.Dequeue(),
            () => _now,
            wait => _now += wait,
            text => said?.Add(text));

    [Fact]
    public void TheFifthTryIsStillChecked()
    {
        Assert.True(Run(_record, new Queue<string>(new[] { "1", "2", "3", "4", "482913" })));
        Assert.Equal(0, _stored.Failed);
    }

    [Fact]
    public void ASixthTryIsNeverOfferedInOneRun()
    {
        var typed = new Queue<string>(new[] { "1", "2", "3", "4", "5", "482913" });
        Assert.False(Run(_record, typed));
        Assert.Single(typed); // the right PIN was never read
    }

    [Fact]
    public void BlankInputCancelsAfterAWrongPinWithoutCountingTheCancel()
    {
        Assert.False(Run(_record, new Queue<string>(new[] { "1", "" })));
        Assert.Equal(1, _stored.Failed);
    }

    [Fact]
    public void TheFailureCountStopsAtFifteen()
    {
        _stored = new LaunchAttemptState { Failed = 15 };
        Run(_record, new Queue<string>(new[] { "1" }));
        Assert.Equal(15, _stored.Failed);
    }

    [Fact]
    public void ALockoutIsExplainedAndNeverPromptsForAPin()
    {
        _stored = new LaunchAttemptState { Failed = 5, DeadlineUtcTicks = _now.AddSeconds(30).Ticks };
        var typed = new Queue<string>(new[] { "482913" });
        var said = new List<string>();

        Assert.False(Run(_record, typed, said));
        Assert.Single(typed);
        Assert.Contains("30", Assert.Single(said));
    }
}

/// <summary>Restoring the PIN file from its .bak when that copy is itself empty, damaged or foreign.</summary>
public sealed class SecretsBackupEdgeCaseTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("wap-bak-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string Secrets => Path.Combine(_directory, "secrets.json");
    private string Backup => Secrets + ".bak";

    private void StoreGood(string pin)
    {
        PolicyStore.WriteAtomic(Secrets, new SecretsDocument { AppPin = PinHash.Create(pin) });
        PolicyStore.BackUp<SecretsDocument>(Secrets);
    }

    [Fact]
    public void EmptyBackupIsNotRestored()
    {
        File.WriteAllText(Backup, string.Empty);
        Assert.False(PolicyStore.Heal<SecretsDocument>(Secrets));
        Assert.False(File.Exists(Secrets));
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("\0\0\0\0")]
    [InlineData("null")]
    public void UnreadableBackupIsNotRestoredOverADamagedFile(string backup)
    {
        File.WriteAllText(Secrets, "{ also broken");
        File.WriteAllText(Backup, backup);

        Assert.False(PolicyStore.Heal<SecretsDocument>(Secrets));
        Assert.Equal("{ also broken", File.ReadAllText(Secrets));
        Assert.False(File.Exists(Secrets + ".damaged"));
    }

    [Fact]
    public void BackupWithABrokenPinRecordIsNotRestored()
    {
        PolicyStore.WriteAtomic(Backup, new SecretsDocument { AppPin = new PinRecord { Salt = "x", Hash = "y" } });
        Assert.False(PolicyStore.Heal<SecretsDocument>(Secrets));
        Assert.False(File.Exists(Secrets));
    }

    [Fact]
    public void BackupWithABrokenPerAppPinIsNotRestored()
    {
        var document = new SecretsDocument
        {
            AppPins = new List<AppPinEntry> { new AppPinEntry { AppId = "a", Pin = new PinRecord { Salt = "x", Hash = "y" } } },
        };
        PolicyStore.WriteAtomic(Backup, document);
        Assert.False(PolicyStore.Heal<SecretsDocument>(Secrets));
    }

    [Fact]
    public void BackupFromANewerVersionIsNotRestored()
    {
        PolicyStore.WriteAtomic(Backup, new SecretsDocument { SchemaVersion = 99 });
        Assert.False(PolicyStore.Heal<SecretsDocument>(Secrets));
        Assert.False(File.Exists(Secrets));
    }

    [Fact]
    public void EmptySecretsFileIsRestoredFromAGoodBackupAndKeptAside()
    {
        StoreGood("482913");
        File.WriteAllText(Secrets, string.Empty);

        Assert.True(PolicyStore.Heal<SecretsDocument>(Secrets));
        Assert.True(PinHash.Verify("482913", PolicyStore.Read<SecretsDocument>(Secrets)!.AppPin));
        Assert.Equal(string.Empty, File.ReadAllText(Secrets + ".damaged"));
    }

    [Fact]
    public void HealingTwiceChangesNothingTheSecondTime()
    {
        StoreGood("482913");
        File.Delete(Secrets);

        Assert.True(PolicyStore.Heal<SecretsDocument>(Secrets));
        Assert.False(PolicyStore.Heal<SecretsDocument>(Secrets));
    }

    [Fact]
    public void PerAppPinsAreRestoredToo()
    {
        var pin = PinHash.Create("9999");
        PolicyStore.WriteAtomic(Secrets, new SecretsDocument
        {
            AppPins = new List<AppPinEntry> { new AppPinEntry { AppId = "notepad", Pin = pin } },
        });
        PolicyStore.BackUp<SecretsDocument>(Secrets);
        File.Delete(Secrets);

        Assert.True(PolicyStore.Heal<SecretsDocument>(Secrets));
        var restored = PolicyStore.Read<SecretsDocument>(Secrets)!.AppPins!.Single();
        Assert.Equal("notepad", restored.AppId);
        Assert.True(PinHash.Verify("9999", restored.Pin));
    }

    [Fact]
    public void ABrokenPinRecordNeverReplacesTheGoodBackup()
    {
        StoreGood("482913");
        PolicyStore.WriteAtomic(Secrets, new SecretsDocument { AppPin = new PinRecord { Salt = "x", Hash = "y" } });

        PolicyStore.BackUp<SecretsDocument>(Secrets);

        Assert.True(PinHash.Verify("482913", PolicyStore.Read<SecretsDocument>(Backup)!.AppPin));
    }

    [Fact]
    public void MissingSecretsWithoutABackupStaysMissing()
    {
        Assert.False(PolicyStore.Heal<SecretsDocument>(Secrets));
        PolicyStore.BackUp<SecretsDocument>(Secrets);
        Assert.False(File.Exists(Backup));
    }
}

/// <summary>Every Korean/English pair in the UI has both texts, and they agree on placeholders.</summary>
public sealed class LocalizationParityTests
{
    private static readonly Regex Hangul = new("[가-힣]", RegexOptions.Compiled);
    private static readonly Regex Placeholder = new(@"\{\d+\}", RegexOptions.Compiled);
    private static readonly Regex XamlPair = new(@"\{l:Tr\s+'([^']*)'\s*,\s*'([^']*)'\s*\}", RegexOptions.Compiled);
    private static readonly Regex CodePair = new(
        @"\b(?:Loc|UiLanguage)\.T\(\s*""((?:[^""\\]|\\.)*)""\s*,\s*""((?:[^""\\]|\\.)*)""\s*\)", RegexOptions.Compiled);

    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "VERSION"))) directory = directory.Parent;
        return directory!.FullName;
    }

    private static IEnumerable<(string File, string Korean, string English)> Pairs(string pattern, Regex regex)
    {
        string source = Path.Combine(Root(), "src");
        foreach (string file in Directory.EnumerateFiles(source, pattern, SearchOption.AllDirectories))
        {
            if (file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)) continue;
            foreach (Match match in regex.Matches(File.ReadAllText(file)))
                yield return (Path.GetRelativePath(source, file), match.Groups[1].Value, match.Groups[2].Value);
        }
    }

    private static List<string> Problems(IEnumerable<(string File, string Korean, string English)> pairs)
    {
        var problems = new List<string>();
        foreach (var (file, korean, english) in pairs)
        {
            if (korean.Length == 0 || english.Length == 0) problems.Add($"{file}: empty text '{korean}' | '{english}'");
            else if (!Hangul.IsMatch(korean)) problems.Add($"{file}: Korean text has no Hangul '{korean}'");
            else if (Hangul.IsMatch(english)) problems.Add($"{file}: English text has Hangul '{english}'");
            else if (!Placeholder.Matches(korean).Select(m => m.Value).OrderBy(v => v)
                         .SequenceEqual(Placeholder.Matches(english).Select(m => m.Value).OrderBy(v => v)))
                problems.Add($"{file}: placeholders differ '{korean}' | '{english}'");
        }
        return problems;
    }

    [Fact]
    public void XamlPairsAreComplete()
    {
        var pairs = Pairs("*.axaml", XamlPair).ToList();
        Assert.NotEmpty(pairs);
        Assert.Empty(Problems(pairs));
    }

    [Fact]
    public void CodePairsAreComplete()
    {
        var pairs = Pairs("*.cs", CodePair).ToList();
        Assert.NotEmpty(pairs);
        Assert.Empty(Problems(pairs));
    }

    [Fact]
    public void EveryTrMarkupIsAWellFormedPair()
    {
        string source = Path.Combine(Root(), "src");
        foreach (string file in Directory.EnumerateFiles(source, "*.axaml", SearchOption.AllDirectories))
        {
            string text = File.ReadAllText(file);
            Assert.True(Regex.Matches(text, @"\{l:Tr\b").Count == XamlPair.Matches(text).Count,
                "Malformed {l:Tr} in " + file);
        }
    }
}
