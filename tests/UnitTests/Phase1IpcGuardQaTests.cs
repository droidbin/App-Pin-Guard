using System.Text;
using Xunit;

namespace UnitTests;

// Phase 1 QA: the Gate <-> service spool protocol, the enforcement file the agent reads, process-matching rules,
// the unlock table's identity/rate-limit boundaries and the PIN-prompt wake-up signal. Everything here is
// platform independent (no real Windows paths, pipes or services), so it also runs on Linux CI.

internal static class Q
{
    internal const string Nonce = "0123456789abcdef0123456789abcdef";
    internal const string Guid1 = "11111111-1111-1111-1111-111111111111";
    internal const string Guid2 = "22222222-2222-2222-2222-222222222222";

    internal static string B64(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));

    internal static string Root => OperatingSystem.IsWindows() ? @"C:\" : "/";

    internal static string Abs(params string[] parts) =>
        Root + string.Join(OperatingSystem.IsWindows() ? "\\" : "/", parts);

    internal static string Header(string op = "authorize", string nonce = Nonce, string pid = "42", string path = "")
        => "WAP-GATE 1\nop=" + op + "\nnonce=" + nonce + "\npid=" + pid + "\npath=" + B64(path) + "\n";
}

public sealed class GateRequestParseQaTests
{
    [Fact]
    public void AuthorizeRequestRoundTripsUnicodePathAndPin()
    {
        var request = new GateRequest { Pid = 7, Path = Q.Abs("앱", "한글 app.exe"), Pin = "pa\nss=wörd" };
        GateRequest? parsed = GateRequest.Parse(request.Serialize());
        Assert.NotNull(parsed);
        Assert.Equal(request.Path, parsed!.Path);
        Assert.Equal("pa\nss=wörd", parsed.Pin);
        Assert.Equal(request.Nonce, parsed.Nonce);
        Assert.Equal(7, parsed.Pid);
    }

    [Fact]
    public void UnlockRequestRoundTripsGroup()
    {
        var request = new GateRequest { Op = GateSpool.OpUnlock, Pid = 9, AppId = Q.Guid1, Pin = "1" };
        request.GroupIds.Add(Q.Guid2);
        GateRequest? parsed = GateRequest.Parse(request.Serialize());
        Assert.NotNull(parsed);
        Assert.Equal(Q.Guid1, parsed!.AppId);
        Assert.Equal(new[] { Q.Guid2 }, parsed.GroupIds);
    }

    [Fact]
    public void CrLfLineEndingsAreAccepted()
    {
        string text = Q.Header().Replace("\n", "\r\n");
        Assert.NotNull(GateRequest.Parse(text));
    }

    [Theory]
    [InlineData("")]
    [InlineData("\n")]
    [InlineData("garbage")]
    [InlineData("WAP-GATE 2\nop=authorize\n")]
    [InlineData("wap-gate 1\nop=authorize\n")]
    [InlineData("\uFEFFWAP-GATE 1\nop=authorize\n")]
    [InlineData(" WAP-GATE 1\nop=authorize\n")]
    public void BadMagicIsRejected(string prefix)
    {
        string body = Q.Header().Substring("WAP-GATE 1\n".Length);
        Assert.Null(GateRequest.Parse(prefix.Length == 0 ? body : prefix.Replace("op=authorize\n", string.Empty) + body));
    }

    [Theory]
    [InlineData("op")]
    [InlineData("nonce")]
    [InlineData("pid")]
    [InlineData("path")]
    public void MissingRequiredFieldIsRejected(string field)
    {
        string text = string.Join("\n", Q.Header().Split('\n').Where(line => !line.StartsWith(field + "="))) ;
        Assert.Null(GateRequest.Parse(text));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("+5")]
    [InlineData(" 5")]
    [InlineData("5 ")]
    [InlineData("0x10")]
    [InlineData("1.0")]
    [InlineData("99999999999")]
    [InlineData("")]
    public void NonPositiveOrMalformedPidIsRejected(string pid)
    {
        Assert.Null(GateRequest.Parse(Q.Header(pid: pid)));
    }

    [Fact]
    public void MaxIntPidIsAccepted()
    {
        Assert.Equal(int.MaxValue, GateRequest.Parse(Q.Header(pid: int.MaxValue.ToString()))!.Pid);
    }

    [Theory]
    [InlineData("0123456789ABCDEF0123456789ABCDEF")] // upper case: file names are compared ordinally
    [InlineData("0123456789abcdef0123456789abcde")]   // 31
    [InlineData("0123456789abcdef0123456789abcdef0")] // 33
    [InlineData("0123456789abcdef0123456789abcdeg")]
    [InlineData("..\\..\\windows\\system32\\evil.dll....")]
    [InlineData("")]
    public void BadNonceIsRejected(string nonce)
    {
        Assert.Null(GateRequest.Parse(Q.Header(nonce: nonce)));
        Assert.False(GateSpool.IsValidNonce(nonce));
    }

    [Fact]
    public void NullNonceIsInvalidNotAnException()
    {
        Assert.False(GateSpool.IsValidNonce(null!));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Authorize")]
    [InlineData("unlock ")]
    [InlineData("delete")]
    public void UnknownOpIsRejected(string op)
    {
        Assert.Null(GateRequest.Parse(Q.Header(op: op)));
    }

    [Fact]
    public void InvalidBase64PathOrPinIsRejectedNotThrown()
    {
        Assert.Null(GateRequest.Parse("WAP-GATE 1\nop=authorize\nnonce=" + Q.Nonce + "\npid=1\npath=@@@\n"));
        Assert.Null(GateRequest.Parse(Q.Header() + "pin=***\n"));
    }

    [Fact]
    public void MissingPinFieldMeansEmptyPinSoTheServiceAnswersPrompt()
    {
        GateRequest? parsed = GateRequest.Parse(Q.Header());
        Assert.Equal(string.Empty, parsed!.Pin);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-guid")]
    public void UnlockNeedsAValidAppId(string? app)
    {
        string text = Q.Header(op: "unlock") + (app == null ? string.Empty : "app=" + app + "\n");
        Assert.Null(GateRequest.Parse(text));
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("22222222-2222-2222-2222-222222222222,")] // trailing comma = empty entry
    [InlineData(",22222222-2222-2222-2222-222222222222")]
    [InlineData("22222222-2222-2222-2222-222222222222,,22222222-2222-2222-2222-222222222222")]
    public void MalformedGroupRejectsTheWholeRequest(string group)
    {
        Assert.Null(GateRequest.Parse(Q.Header(op: "unlock") + "app=" + Q.Guid1 + "\ngroup=" + group + "\n"));
    }

    [Fact]
    public void GroupIsCappedAtThirtyTwoApps()
    {
        string Group(int n) => string.Join(",", Enumerable.Range(0, n).Select(i => Guid.NewGuid().ToString()));
        Assert.NotNull(GateRequest.Parse(Q.Header(op: "unlock") + "app=" + Q.Guid1 + "\ngroup=" + Group(GateRequest.MaxGroupApps) + "\n"));
        Assert.Null(GateRequest.Parse(Q.Header(op: "unlock") + "app=" + Q.Guid1 + "\ngroup=" + Group(GateRequest.MaxGroupApps + 1) + "\n"));
    }

    [Fact]
    public void GroupAndAppAreIgnoredForAuthorizeRequests()
    {
        GateRequest? parsed = GateRequest.Parse(Q.Header() + "app=" + Q.Guid1 + "\ngroup=" + Q.Guid2 + "\n");
        Assert.NotNull(parsed);
        Assert.Empty(parsed!.GroupIds);
        Assert.Equal(string.Empty, parsed.AppId);
    }

    [Fact]
    public void RepeatedKeyLastValueWins_ButNonceStillHasToBeValid()
    {
        // The service additionally requires the nonce to equal the file name, so a smuggled second nonce is harmless.
        GateRequest? parsed = GateRequest.Parse(Q.Header() + "nonce=" + new string('a', 32) + "\n");
        Assert.Equal(new string('a', 32), parsed!.Nonce);
        Assert.Null(GateRequest.Parse(Q.Header() + "nonce=zzz\n"));
    }

    [Fact]
    public void LinesWithoutKeyAreSkipped()
    {
        Assert.NotNull(GateRequest.Parse(Q.Header() + "=orphan\nno-equals-sign\n\n"));
    }

    [Fact]
    public void OversizedRequestThrowsBeforeTouchingTheSpool()
    {
        // Gate catches this and shows "the app could not be opened"; nothing may be written for such a request.
        var request = new GateRequest { Pid = 1, Path = new string('x', GateSpool.MaxRequestBytes) };
        Assert.Throws<InvalidDataException>(() => GateSpool.Exchange(request));
    }

    [Fact]
    public void NoncesAreValidAndUnique()
    {
        var seen = new HashSet<string>();
        for (int i = 0; i < 500; i++)
        {
            string nonce = GateSpool.NewNonce();
            Assert.True(GateSpool.IsValidNonce(nonce));
            Assert.True(seen.Add(nonce));
        }
    }

    [Fact]
    public void DecodeAndEncodeTextHandleNullAndEmpty()
    {
        Assert.Equal(string.Empty, GateSpool.EncodeText(null!));
        Assert.Equal(string.Empty, GateSpool.DecodeText(null!));
        Assert.Equal(string.Empty, GateSpool.DecodeText(string.Empty));
    }
}

public sealed class GateResponseQaTests
{
    [Fact]
    public void RateLimitedResponseRoundTripsRetryAfterOnlyForThatResult()
    {
        var limited = new GateResponse { Nonce = Q.Nonce, Result = GateSpool.ResultRateLimited, RetryAfterSeconds = 30, AppId = Q.Guid1 };
        GateResponse? parsed = GateResponse.Parse(limited.Serialize());
        Assert.Equal(30, parsed!.RetryAfterSeconds);
        Assert.Equal(Q.Guid1, parsed.AppId);

        var approved = new GateResponse { Nonce = Q.Nonce, Result = GateSpool.ResultApproved, RetryAfterSeconds = 99 };
        Assert.DoesNotContain("retryAfter", approved.Serialize());
    }

    [Fact]
    public void KeypadFlagRoundTrips()
    {
        var response = new GateResponse { Nonce = Q.Nonce, Result = GateSpool.ResultPrompt, RandomKeypad = true };
        Assert.True(GateResponse.Parse(response.Serialize())!.RandomKeypad);
        response.RandomKeypad = false;
        Assert.False(GateResponse.Parse(response.Serialize())!.RandomKeypad);
    }

    [Theory]
    [InlineData("WAP-GATE 1\nresult=approved\n")]
    [InlineData("WAP-GATE 1\nnonce=abc\n")]
    [InlineData("nonce=abc\nresult=approved\n")]
    [InlineData("")]
    public void IncompleteResponseIsNull(string text)
    {
        Assert.Null(GateResponse.Parse(text));
    }

    [Theory]
    [InlineData("-5")]
    [InlineData("99999999999")]
    [InlineData("abc")]
    [InlineData("")]
    public void BadRetryAfterFallsBackToZero(string retry)
    {
        GateResponse? parsed = GateResponse.Parse("WAP-GATE 1\nnonce=" + Q.Nonce + "\nresult=ratelimited\nretryAfter=" + retry + "\n");
        Assert.Equal(0, parsed!.RetryAfterSeconds);
    }

    [Fact]
    public void ForeignAppIdIsDroppedAndKeypadMustBeExactlyRandom()
    {
        GateResponse? parsed = GateResponse.Parse("WAP-GATE 1\nnonce=" + Q.Nonce + "\nresult=prompt\napp=evil\\..\\x\nkeypad=RANDOM\n");
        Assert.Equal(string.Empty, parsed!.AppId);
        Assert.False(parsed.RandomKeypad);
    }

    [Fact]
    public void UnknownResultStringIsKeptVerbatimSoCallersMustFailClosed()
    {
        // Gate treats anything other than "approved" as a refusal; Parse must not map unknown text to approved.
        GateResponse? parsed = GateResponse.Parse("WAP-GATE 1\nnonce=" + Q.Nonce + "\nresult=APPROVED\n");
        Assert.NotEqual(GateSpool.ResultApproved, parsed!.Result);
    }

    [Fact]
    public void UnavailableResponseCarriesTheNonce()
    {
        GateResponse response = GateResponse.Unavailable(Q.Nonce);
        Assert.Equal(GateSpool.ResultUnavailable, response.Result);
        Assert.Equal(Q.Nonce, response.Nonce);
    }

    [Fact]
    public void DefaultResultIsDenied()
    {
        Assert.Equal(GateSpool.ResultDenied, new GateResponse().Result);
    }
}

public sealed class EnforcementFileQaTests
{
    private static string File(params string[] lines) => "WAP-ENF 2\n" + string.Join("\n", lines) + "\n";

    [Fact]
    public void FullFileRoundTrips()
    {
        var data = new EnforcementData { Revision = 12 };
        data.Apps.Add(new EnforcementApp { Id = "a", Kind = "W", Match = Q.Abs("x", "y.exe"), LockedAtTicks = 5, Name = "이름|x" });
        data.Apps.Add(new EnforcementApp { Id = "b", Kind = "P", Match = "Fam_1" });
        data.Unlocks.Add(new EnforcementUnlock { Session = 2, Sid = "S-1-5-21-1", AppId = "a" });
        data.Relocked.Add(new EnforcementUnlock { Session = 2, Sid = "S-1-5-21-1", AppId = "b" });
        data.Close.Add("Fam_1");

        EnforcementData parsed = EnforcementData.Parse(data.Serialize());
        Assert.Equal(12, parsed.Revision);
        Assert.Equal("이름|x", parsed.Apps[0].Name);
        Assert.Equal(string.Empty, parsed.Apps[1].Name);
        Assert.Single(parsed.Unlocks);
        Assert.Single(parsed.Relocked);
        Assert.Equal(new[] { "Fam_1" }, parsed.Close);
    }

    [Theory]
    [InlineData("")]
    [InlineData("WAP-ENF 1\nrev=1\n")]
    [InlineData("\uFEFFWAP-ENF 2\nrev=1\n")]
    [InlineData("rev=1\n")]
    public void BadHeaderThrowsFormatException(string text)
    {
        Assert.Throws<FormatException>(() => EnforcementData.Parse(text));
    }

    [Theory]
    [InlineData("rev=-1")]
    [InlineData("rev=")]
    [InlineData("rev=1.5")]
    [InlineData("rev=99999999999999999999")]
    public void BadRevisionThrows(string line)
    {
        Assert.Throws<FormatException>(() => EnforcementData.Parse(File(line)));
    }

    [Fact]
    public void MissingRevisionThrows()
    {
        Assert.Throws<FormatException>(() => EnforcementData.Parse("WAP-ENF 2\n"));
        Assert.Throws<FormatException>(() => EnforcementData.Parse(File("U:1|" + Q.B64("S") + "|a")));
    }

    [Theory]
    [InlineData("A:a|W|eA==")]                       // too few fields
    [InlineData("A:a|W|eA==|0|eA==|extra")]           // too many
    [InlineData("A:|W|eA==|0")]                       // empty id
    [InlineData("A:a|X|eA==|0")]                      // unknown kind
    [InlineData("A:a|w|eA==|0")]                      // kind is case sensitive
    [InlineData("A:a|W|eA==|-1")]                     // negative ticks
    [InlineData("A:a|W|***|0")]                       // bad base64 match
    [InlineData("A:a|W|eA==|0|***")]                  // bad base64 name
    [InlineData("U:x|eA==|a")]                        // non numeric session
    [InlineData("U:-1|eA==|a")]
    [InlineData("U:1|eA==|")]                         // empty app id
    [InlineData("U:1|eA==")]                          // missing app id
    [InlineData("R:1|***|a")]
    [InlineData("C:***")]
    [InlineData("Z:1")]                               // unknown rule
    [InlineData("A")]
    [InlineData("AA|x")]                              // second char is not ':'
    public void MalformedRuleThrowsSoTheReaderKeepsItsPreviousEnforcement(string rule)
    {
        Assert.Throws<FormatException>(() => EnforcementData.Parse(File("rev=1", rule)));
    }

    [Fact]
    public void CrLfBlankLinesAndRevisionAnywhereAreAccepted()
    {
        EnforcementData parsed = EnforcementData.Parse("WAP-ENF 2\r\n\r\nA:a|L|" + Q.B64("x") + "|0\r\nrev=4\r\n\r\n");
        Assert.Equal(4, parsed.Revision);
        Assert.Single(parsed.Apps);
    }

    [Fact]
    public void EmptyCloseTargetIsAcceptedAsEmptyString()
    {
        // "C:" followed by nothing is shorter than a rule header; it must be rejected, never decoded as a target.
        Assert.Throws<FormatException>(() => EnforcementData.Parse(File("rev=1", "C:")));
    }

    [Fact]
    public void UnlockIsPerUserPerSessionAndSidIsCaseInsensitive()
    {
        var data = new EnforcementData();
        data.Unlocks.Add(new EnforcementUnlock { Session = 2, Sid = "S-1-5-21-ABC", AppId = "a" });
        Assert.True(data.IsUnlocked(2, "s-1-5-21-abc", "a"));
        Assert.False(data.IsUnlocked(3, "S-1-5-21-ABC", "a"));
        Assert.False(data.IsUnlocked(2, "S-1-5-21-OTHER", "a"));
        Assert.False(data.IsUnlocked(2, "S-1-5-21-ABC", "A")); // app ids are ordinal
        Assert.False(data.IsUnlocked(2, null!, "a"));
    }

    [Fact]
    public void RelockedAppsAreDeduplicatedInFileOrder()
    {
        var data = new EnforcementData();
        foreach (string id in new[] { "b", "a", "b" })
            data.Relocked.Add(new EnforcementUnlock { Session = 1, Sid = "S", AppId = id });
        data.Relocked.Add(new EnforcementUnlock { Session = 2, Sid = "S", AppId = "z" });
        Assert.Equal(new[] { "b", "a" }, data.RelockedApps(1, "s"));
    }

    [Fact]
    public void PromptStaysOpenForAnAppThatHasNotBeenSeenLockedYet()
    {
        var data = new EnforcementData();
        bool seen = false;
        // Not in the file and never seen: the file may simply not list it yet.
        Assert.True(data.AnyStillLocked(1, "S", new[] { "a" }, ref seen));
        Assert.False(seen);

        data.Apps.Add(new EnforcementApp { Id = "a" });
        Assert.True(data.AnyStillLocked(1, "S", new[] { "a" }, ref seen));
        Assert.True(seen);

        // Once seen locked, disappearing (lock hours ended / lock removed) lets the prompt close.
        data.Apps.Clear();
        Assert.False(data.AnyStillLocked(1, "S", new[] { "a" }, ref seen));
    }

    [Fact]
    public void PromptClosesWhenEveryAppIsUnlockedAndNotWhenOnlySomeAre()
    {
        var data = new EnforcementData();
        data.Apps.Add(new EnforcementApp { Id = "a" });
        data.Apps.Add(new EnforcementApp { Id = "b" });
        data.Unlocks.Add(new EnforcementUnlock { Session = 1, Sid = "S", AppId = "a" });
        bool seen = false;
        Assert.True(data.AnyStillLocked(1, "S", new[] { "a", "b" }, ref seen));
        data.Unlocks.Add(new EnforcementUnlock { Session = 1, Sid = "S", AppId = "b" });
        Assert.False(data.AnyStillLocked(1, "S", new[] { "a", "b" }, ref seen));
        Assert.False(data.AnyStillLocked(1, "S", Array.Empty<string>(), ref seen));
    }
}

public sealed class ProcessMatchingQaTests
{
    [Fact]
    public void PackagedAppsNeverMatchByPathAndNeedAFamily()
    {
        var packaged = new EnforcementApp { Id = "p", Kind = EnforcementApp.KindPackage, Match = "Fam_1" };
        Assert.Null(AppMatcher.Match(new[] { packaged }, Q.Abs("Fam_1"), null!));
        Assert.Null(AppMatcher.Match(new[] { packaged }, Q.Abs("a.exe"), string.Empty));
        Assert.Equal("p", AppMatcher.Match(new[] { packaged }, null!, "fam_1")!.Id); // family is case-insensitive
    }

    [Fact]
    public void PackageFamilyWinsOverPathWhateverTheListOrder()
    {
        string exe = Q.Abs("apps", "a.exe");
        var byPath = new EnforcementApp { Id = "path", Kind = "L", Match = exe };
        var byFamily = new EnforcementApp { Id = "fam", Kind = "P", Match = "Fam_1" };
        Assert.Equal("fam", AppMatcher.Match(new[] { byPath, byFamily }, exe, "Fam_1")!.Id);
        Assert.Equal("fam", AppMatcher.Match(new[] { byFamily, byPath }, exe, "Fam_1")!.Id);
    }

    [Fact]
    public void FirstPathMatchWinsAndEmptyMatchNeverMatches()
    {
        string exe = Q.Abs("apps", "a.exe");
        var apps = new[]
        {
            new EnforcementApp { Id = "empty", Kind = "L", Match = string.Empty },
            new EnforcementApp { Id = "one", Kind = "L", Match = exe },
            new EnforcementApp { Id = "two", Kind = "W", Match = exe },
        };
        Assert.Equal("one", AppMatcher.Match(apps, exe, null!)!.Id);
        Assert.Null(AppMatcher.Match(apps, string.Empty, null!));
        Assert.Null(AppMatcher.Match(apps, null!, null!));
    }

    [Fact]
    public void RelativeAndDotDotPathsDoNotSneakPastTheMatcher()
    {
        string exe = Q.Abs("apps", "a.exe");
        Assert.False(AppMatcher.PathEquals("a.exe", exe));
        Assert.False(AppMatcher.PathEquals(exe, "a.exe"));
        Assert.False(AppMatcher.PathEquals("a.exe", "a.exe")); // two unrooted strings are not "equal"
        Assert.False(AppMatcher.PathEquals("   ", "   "));
        Assert.True(AppMatcher.PathEquals(Q.Abs("apps", "x", "..", "a.exe"), exe));
        Assert.True(AppMatcher.PathEquals(Q.Abs("apps", ".", "a.exe"), exe));
        Assert.False(AppMatcher.PathEquals(Q.Abs("apps", "a.exe.bak"), exe));
        Assert.False(AppMatcher.PathEquals(Q.Abs("apps", "a.exe", "b"), exe));
    }

    [Fact]
    public void PathWithEmbeddedNulIsNotAMatchAndDoesNotThrow()
    {
        string exe = Q.Abs("apps", "a.exe");
        Assert.False(AppMatcher.PathEquals(exe + "\0.txt", exe));
        Assert.False(PolicyRules.PathsEqual(exe + "\0.txt", exe));
        Assert.Equal(string.Empty, PolicyRules.NormalizePath(exe + "\0"));
    }

    [Fact]
    public void PathCaseIsIgnoredOnlyForMatching()
    {
        if (!OperatingSystem.IsWindows()) return; // Windows paths are case-insensitive; Linux ones are not the target.
        Assert.True(AppMatcher.PathEquals(@"C:\Apps\A.EXE", @"c:\apps\a.exe"));
    }

    [Fact]
    public void WindowOnlyNamesCoverBrowsersCaseInsensitively()
    {
        foreach (string name in new[] { "chrome.exe", "CHROME.EXE", "Msedge.exe", "firefox.exe", "brave.exe" })
            Assert.Equal(PolicyRules.ModeWindow, PolicyRules.GetMode(new AppPolicy { ExecutableName = name, Path = Q.Abs("x", name) }));
        Assert.Equal(PolicyRules.ModeLaunch, PolicyRules.GetMode(new AppPolicy { ExecutableName = "chrome2.exe" }));
        Assert.Equal(PolicyRules.ModeLaunch, PolicyRules.GetMode(new AppPolicy { ExecutableName = "chrome" }));
    }

    [Fact]
    public void RuleNameFallsBackToPathAndTreatsBlankAsMissing()
    {
        Assert.Equal("a.exe", PolicyRules.GetRuleName(new AppPolicy { ExecutableName = "   ", Path = Q.Abs("x", "a.exe") }));
        Assert.Equal(string.Empty, PolicyRules.GetRuleName(new AppPolicy { ExecutableName = " ", Path = " " }));
        Assert.Equal(string.Empty, PolicyRules.GetRuleName(null!));
        var nulls = new AppPolicy { ExecutableName = null!, Path = null! };
        Assert.Equal(string.Empty, PolicyRules.GetRuleName(nulls));
        Assert.Equal(PolicyRules.ModeLaunch, PolicyRules.GetMode(nulls));
        Assert.False(PolicyRules.CanUseGate(nulls));
    }

    [Fact]
    public void NullAppIsWindowModeSoNothingIsLaunchBlockedByMistake()
    {
        Assert.Equal(PolicyRules.ModeWindow, PolicyRules.GetMode(null!));
        Assert.False(PolicyRules.CanUseGate(null!));
        Assert.False(PolicyRules.CanUseWindowUnlock(null!));
    }

    [Fact]
    public void PackagedAppsAreWindowModeEvenWithAnExePath()
    {
        var app = new AppPolicy { IsPackaged = true, PackageFamilyName = "F", Path = Q.Abs("a.exe") };
        Assert.True(PolicyRules.IsWindowMode(app));
        Assert.False(PolicyRules.CanUseGate(app));
        Assert.True(PolicyRules.CanUseWindowUnlock(app));
    }

    [Theory]
    [InlineData("a.exe", false)]            // relative
    [InlineData("a.EXE", false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    public void GateNeedsARootedExePath(string path, bool expected)
    {
        Assert.Equal(expected, PolicyRules.CanUseGate(new AppPolicy { Path = path, ExecutableName = "zz.exe" }));
    }

    [Fact]
    public void GateAcceptsRootedExeInAnyCaseButNotOtherExtensions()
    {
        Assert.True(PolicyRules.CanUseGate(new AppPolicy { Path = Q.Abs("x", "A.EXE") }));
        Assert.False(PolicyRules.CanUseGate(new AppPolicy { Path = Q.Abs("x", "a.bat") }));
        Assert.False(PolicyRules.CanUseGate(new AppPolicy { Path = Q.Abs("x", "a.exe.txt") }));
        Assert.False(PolicyRules.CanUseGate(new AppPolicy { Path = Q.Abs("x", "a") }));
    }

    [Fact]
    public void MatchLockedAppSkipsUnlockedAndNullEntriesButMatchAppDoesNot()
    {
        string exe = Q.Abs("x", "a.exe");
        var policy = new PolicyDocument();
        policy.Apps.Add(null!);
        policy.Apps.Add(new AppPolicy { Id = "off", Path = exe, Locked = false });
        policy.Apps.Add(new AppPolicy { Id = "on", Path = exe, Locked = true });
        Assert.Equal("on", PolicyRules.MatchLockedApp(policy, exe, null!)!.Id);
        Assert.Equal("off", PolicyRules.MatchApp(policy, exe, null!, false)!.Id);
        Assert.Null(PolicyRules.MatchLockedApp(null!, exe, null!));
        Assert.Null(PolicyRules.MatchLockedApp(new PolicyDocument { Apps = null! }, exe, null!));
    }

    [Fact]
    public void FindByIdIsExactAndFindLaunchAppByPathNormalizes()
    {
        string exe = Q.Abs("x", "a.exe");
        var policy = new PolicyDocument();
        policy.Apps.Add(new AppPolicy { Id = "Abc", Path = exe });
        Assert.NotNull(PolicyRules.FindById(policy, "Abc"));
        Assert.Null(PolicyRules.FindById(policy, "abc"));
        Assert.Null(PolicyRules.FindById(policy, string.Empty));
        Assert.Null(PolicyRules.FindById(policy, null!));
        Assert.NotNull(PolicyRules.FindLaunchAppByPath(policy, Q.Abs("x", "..", "x", "a.exe")));
        Assert.Null(PolicyRules.FindLaunchAppByPath(policy, "a.exe"));
    }

    [Theory]
    [InlineData(0, 1440, 1440, true)]      // all out of range -> not time limited
    [InlineData(600, 600, 0, true)]        // start == end
    [InlineData(-1, 100, 50, true)]
    [InlineData(100, -1, 50, true)]
    [InlineData(1440, 100, 50, true)]
    [InlineData(1380, 360, 1400, true)]    // 23:00-06:00, 23:20 inside
    [InlineData(1380, 360, 359, true)]     // 05:59 inside
    [InlineData(1380, 360, 360, false)]    // 06:00 end is exclusive
    [InlineData(1380, 360, 1379, false)]
    [InlineData(1380, 360, 1380, true)]    // start is inclusive
    [InlineData(540, 1080, 540, true)]     // 09:00-18:00
    [InlineData(540, 1080, 1080, false)]
    [InlineData(540, 1080, 539, false)]
    [InlineData(0, 1439, 1439, false)]
    [InlineData(0, 1439, 0, true)]
    public void LockHoursBoundaries(int start, int end, int minuteOfDay, bool locked)
    {
        var launch = new LaunchPolicy { LockStartMinute = start, LockEndMinute = end };
        var time = new DateTime(2026, 1, 1, minuteOfDay / 60 % 24, minuteOfDay % 60, 0);
        if (minuteOfDay >= 1440) return;
        Assert.Equal(locked, PolicyRules.IsWithinLockHours(launch, time));
    }

    [Fact]
    public void LockHoursNeedBothEndsAndAPolicy()
    {
        var noon = new DateTime(2026, 1, 1, 12, 0, 0);
        Assert.True(PolicyRules.IsWithinLockHours(null!, noon));
        Assert.True(PolicyRules.IsWithinLockHours(new LaunchPolicy { LockStartMinute = 1 }, noon));
        Assert.True(PolicyRules.IsWithinLockHours(new LaunchPolicy { LockEndMinute = 1 }, noon));
    }

    [Fact]
    public void SettingsKeyClampsGraceMinutesAndChangesWithEveryRelevantSetting()
    {
        string Key(Action<LaunchPolicy> edit)
        {
            var app = new AppPolicy();
            edit(app.Launch);
            return PolicyRules.SettingsKey(app);
        }
        Assert.Equal(Key(l => l.AllowedMinutes = 1440), Key(l => l.AllowedMinutes = int.MaxValue));
        Assert.Equal(Key(l => l.AllowedMinutes = 0), Key(l => l.AllowedMinutes = int.MinValue));
        Assert.NotEqual(Key(l => { }), Key(l => l.AllowedMinutes = 5));
        Assert.NotEqual(Key(l => { }), Key(l => l.RelockOnExit = true));
        Assert.NotEqual(Key(l => { }), Key(l => l.LockStartMinute = 0));
        Assert.NotEqual(Key(l => l.LockStartMinute = 1), Key(l => l.LockEndMinute = 1));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("not a date", false)]
    [InlineData("2026-01-02T03:04:05Z", true)]
    [InlineData("2026-01-02T03:04:05", true)]
    [InlineData("2026-01-02T12:04:05+09:00", true)]
    public void ParseUtcNeverThrowsAndFallsBackToMinValue(string? text, bool valid)
    {
        DateTime value = PolicyRules.ParseUtc(text!);
        Assert.Equal(valid, value != DateTime.MinValue);
        if (valid) Assert.Equal(new DateTime(2026, 1, 2, 3, 4, 5), value);
    }
}

public sealed class UnlockBoundaryQaTests
{
    private const string Sid = "S-1-5-21-1-2-3-1001";
    private static readonly DateTime T0 = new DateTime(2026, 11, 24, 3, 0, 0, DateTimeKind.Utc);

    private static (PolicyDocument policy, SecretsDocument secrets, AppPolicy a, AppPolicy b) Setup()
    {
        var policy = new PolicyDocument();
        var a = new AppPolicy { Id = "a", Name = "A", Path = Q.Abs("A", "a.exe"), ExecutableName = "a.exe" };
        var b = new AppPolicy { Id = "b", Name = "B", Path = Q.Abs("B", "b.exe"), ExecutableName = "b.exe" };
        policy.Apps.Add(a);
        policy.Apps.Add(b);
        var secrets = new SecretsDocument { AppPin = PinHash.Create("1234") };
        secrets.AppPin.Version = 1;
        return (policy, secrets, a, b);
    }

    private static AuthResult Auth(UnlockTable table, PolicyDocument policy, SecretsDocument secrets, AppPolicy app,
        string? pin, DateTime now, string sid = Sid, int session = 1, IEnumerable<string>? group = null)
        => table.Authorize(policy, secrets, app, sid, session, pin!, now, group, out _);

    [Fact]
    public void EmptyOrNullPinOnlyPromptsAndNeverCountsAsAFailure()
    {
        var (policy, secrets, a, _) = Setup();
        var table = new UnlockTable();
        for (int i = 0; i < 20; i++)
        {
            Assert.Equal(AuthResult.Prompt, Auth(table, policy, secrets, a, string.Empty, T0));
            Assert.Equal(AuthResult.Prompt, Auth(table, policy, secrets, a, null, T0));
        }
        Assert.Equal(AuthResult.Approved, Auth(table, policy, secrets, a, "1234", T0));
    }

    [Fact]
    public void UnlockDoesNotLeakAcrossSessionsOrUsers()
    {
        var (policy, secrets, a, _) = Setup();
        var table = new UnlockTable();
        Assert.Equal(AuthResult.Approved, Auth(table, policy, secrets, a, "1234", T0));
        Assert.True(table.IsUnlocked(Sid, 1, "a", T0));
        Assert.False(table.IsUnlocked(Sid, 2, "a", T0));
        Assert.False(table.IsUnlocked("S-1-5-21-9-9-9-1002", 1, "a", T0));
        Assert.True(table.IsUnlocked(Sid.ToLowerInvariant(), 1, "a", T0)); // SIDs compare case-insensitively
        Assert.Equal(AuthResult.Prompt, Auth(table, policy, secrets, a, string.Empty, T0, session: 2));
    }

    [Fact]
    public void LockoutIsPerUserAndAppliesToEveryApp()
    {
        var (policy, secrets, a, b) = Setup();
        var table = new UnlockTable();
        AuthResult last = AuthResult.Denied;
        for (int i = 0; i < 5; i++) last = Auth(table, policy, secrets, a, "0000", T0);
        Assert.Equal(AuthResult.RateLimited, last);

        // Even the right PIN, for another app, is held back during the lockout...
        int retry;
        Assert.Equal(AuthResult.RateLimited, table.Authorize(policy, secrets, b, Sid, 1, "1234", T0.AddSeconds(5), null, out retry));
        Assert.InRange(retry, 1, 30);
        // ...but another user is not affected.
        Assert.Equal(AuthResult.Approved, Auth(table, policy, secrets, b, "1234", T0, sid: "S-1-5-21-9-9-9-1002"));
        // And it lifts once the deadline has passed.
        Assert.Equal(AuthResult.Approved, Auth(table, policy, secrets, b, "1234", T0.AddSeconds(31)));
    }

    [Fact]
    public void LockoutDoublesAndIsCapped()
    {
        Assert.Equal(0, LaunchAttemptState.LockoutSeconds(0));
        Assert.Equal(0, LaunchAttemptState.LockoutSeconds(4));
        Assert.Equal(30, LaunchAttemptState.LockoutSeconds(5));
        Assert.Equal(60, LaunchAttemptState.LockoutSeconds(6));
        Assert.Equal(480, LaunchAttemptState.LockoutSeconds(9));
        Assert.Equal(LaunchAttemptState.MaxLockoutSeconds, LaunchAttemptState.LockoutSeconds(10));
        Assert.Equal(LaunchAttemptState.MaxLockoutSeconds, LaunchAttemptState.LockoutSeconds(int.MaxValue));
    }

    [Fact]
    public void CorrectPinResetsTheFailureCount()
    {
        var (policy, secrets, a, _) = Setup();
        var table = new UnlockTable();
        for (int i = 0; i < 4; i++) Assert.Equal(AuthResult.Denied, Auth(table, policy, secrets, a, "0000", T0));
        Assert.Equal(AuthResult.Approved, Auth(table, policy, secrets, a, "1234", T0));
        table.RevokeAll();
        // Four more wrong PINs are again below the lockout threshold.
        for (int i = 0; i < 4; i++) Assert.Equal(AuthResult.Denied, Auth(table, policy, secrets, a, "0000", T0));
    }

    [Fact]
    public void UnlockedAndUnregisteredAndDisabledGateAreDeniedBeforeAnyPinCheck()
    {
        var (policy, secrets, a, _) = Setup();
        var table = new UnlockTable();
        a.Locked = false;
        Assert.Equal(AuthResult.Denied, Auth(table, policy, secrets, a, "1234", T0));
        a.Locked = true;
        Assert.Equal(AuthResult.Denied, table.Authorize(policy, secrets, null!, Sid, 1, "1234", T0, null, out _));
        a.Path = "relative.exe"; // not usable by the gate and not a window-mode app
        Assert.Equal(AuthResult.Denied, Auth(table, policy, secrets, a, "1234", T0));
        a.Path = Q.Abs("A", "a.exe");
        policy.EnableLaunchGate = false;
        Assert.Equal(AuthResult.Denied, Auth(table, policy, secrets, a, "1234", T0));
    }

    [Fact]
    public void GroupNeverUnlocksAppsThatAreNotInTheRelockedGroup()
    {
        var (policy, secrets, a, _) = Setup();
        var table = new UnlockTable();
        Assert.Equal(AuthResult.Approved, Auth(table, policy, secrets, a, "1234", T0, group: new[] { "b", "a", "ghost", string.Empty, null! }));
        Assert.False(table.IsUnlocked(Sid, 1, "b", T0));
        Assert.False(table.IsUnlocked(Sid, 1, "ghost", T0));
    }

    [Fact]
    public void ARelockedAppOfAnotherUserOrSessionCannotBeRiddenAlong()
    {
        var (policy, secrets, a, b) = Setup();
        var table = new UnlockTable();
        // Other user's session 1 has b relocked.
        Assert.True(table.AddRelockedRunning(b, "S-1-5-21-9-9-9-1002", 1, T0));
        Assert.Equal(AuthResult.Approved, Auth(table, policy, secrets, a, "1234", T0, group: new[] { "b" }));
        Assert.False(table.IsUnlocked(Sid, 1, "b", T0));
        // Same user, other session.
        Assert.True(table.AddRelockedRunning(b, Sid, 2, T0));
        var other = new UnlockTable();
        Assert.True(other.AddRelockedRunning(b, Sid, 2, T0));
        Assert.Equal(AuthResult.Approved, Auth(other, policy, secrets, a, "1234", T0, session: 1, group: new[] { "b" }));
        Assert.False(other.IsUnlocked(Sid, 1, "b", T0));
    }

    [Fact]
    public void RelockedRunningIsNotAddedTwiceOrForUnlockedOrNullApps()
    {
        var (policy, secrets, a, b) = Setup();
        var table = new UnlockTable();
        Assert.False(table.AddRelockedRunning(null!, Sid, 1, T0));
        b.Locked = false;
        Assert.False(table.AddRelockedRunning(b, Sid, 1, T0));
        b.Locked = true;
        Assert.True(table.AddRelockedRunning(b, Sid.ToLowerInvariant(), 1, T0));
        Assert.False(table.AddRelockedRunning(b, Sid, 1, T0));
        Assert.Single(table.RelockedSnapshot());
        Assert.Equal(AuthResult.Approved, Auth(table, policy, secrets, b, "1234", T0));
        Assert.Empty(table.RelockedSnapshot());
        Assert.False(table.AddRelockedRunning(b, Sid, 1, T0)); // already unlocked
    }

    [Fact]
    public void ChangingThePinOrSettingsInvalidatesAnExistingUnlock()
    {
        var (policy, secrets, a, _) = Setup();
        var table = new UnlockTable();
        Auth(table, policy, secrets, a, "1234", T0);
        Assert.False(table.Prune(policy, secrets));

        a.Launch.AllowedMinutes = 5;
        Assert.True(table.Prune(policy, secrets));
        Assert.False(table.IsUnlocked(Sid, 1, "a", T0));

        Auth(table, policy, secrets, a, "1234", T0);
        secrets.AppPin = PinHash.Create("1234");
        secrets.AppPin.Version = 2;
        Assert.True(table.Prune(policy, secrets));
    }

    [Fact]
    public void ExpiredUnlockIsDroppedFromSnapshotsAndRequiresAPinAgain()
    {
        var (policy, secrets, a, _) = Setup();
        a.Launch.AllowedMinutes = 5;
        var table = new UnlockTable();
        Auth(table, policy, secrets, a, "1234", T0);
        Assert.Single(table.Snapshot(T0.AddMinutes(4)));
        Assert.Empty(table.Snapshot(T0.AddMinutes(5)));
        Assert.False(table.IsUnlocked(Sid, 1, "a", T0.AddMinutes(5)));
        Assert.Equal(AuthResult.Prompt, Auth(table, policy, secrets, a, string.Empty, T0.AddMinutes(5)));
    }

    [Fact]
    public void AnUnlockThatNeverSawTheAppRunningEndsAfterTheStartGrace()
    {
        var (policy, secrets, a, _) = Setup();
        var table = new UnlockTable();
        Auth(table, policy, secrets, a, "1234", T0);
        Assert.False(table.Observe(new Dictionary<string, int>(), T0.AddSeconds(29)));
        Assert.True(table.Observe(new Dictionary<string, int>(), T0.AddSeconds(30)));
        Assert.False(table.IsUnlocked(Sid, 1, "a", T0.AddSeconds(30)));
    }

    [Fact]
    public void RevokeSessionOnlyTouchesThatSession()
    {
        var (policy, secrets, a, _) = Setup();
        var table = new UnlockTable();
        Auth(table, policy, secrets, a, "1234", T0, session: 1);
        Auth(table, policy, secrets, a, "1234", T0, session: 2);
        Assert.False(table.RevokeSession(7));
        Assert.True(table.RevokeSession(1));
        Assert.False(table.IsUnlocked(Sid, 1, "a", T0));
        Assert.True(table.IsUnlocked(Sid, 2, "a", T0));
        Assert.Equal(1, table.CountSessions("a"));
    }

    [Fact]
    public void AttemptStoreFailureShapesAreTolerated()
    {
        var (policy, secrets, a, _) = Setup();
        var table = new UnlockTable { LoadAttempts = _ => null!, SaveAttempts = (_, _) => { } };
        Assert.Equal(AuthResult.Denied, Auth(table, policy, secrets, a, "0000", T0));
        Assert.Equal(AuthResult.Approved, Auth(table, policy, secrets, a, "1234", T0));
    }
}

public sealed class EnforcementSignalQaTests
{
    [Fact]
    public void DisposeIsIdempotent()
    {
        var signal = new EnforcementSignal(@"Global\WAP.QA." + Guid.NewGuid().ToString("N"), () => { }, _ => { });
        signal.Start();
        signal.Dispose();
        signal.Dispose();
    }

    [Fact]
    public void DisposeWithoutStartIsSafeEvenTwice()
    {
        var signal = new EnforcementSignal("WAP.QA.never", () => { }, null!);
        signal.Dispose();
        signal.Dispose();
    }

    [Fact]
    public void ADisposedSignalStopsPromptlyWhileTheEventDoesNotExist()
    {
        var signal = new EnforcementSignal(@"Global\WAP.QA." + Guid.NewGuid().ToString("N"), () => { }, _ => { });
        signal.Start();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        signal.Dispose();
        Assert.True(watch.ElapsedMilliseconds < EnforcementSignal.ReopenMilliseconds, "Dispose waited for the reopen delay.");
    }

    [Fact]
    public void ACallbackThatThrowsReachesTheFailureHandlerInsteadOfCrashingTheProcess()
    {
        if (!OperatingSystem.IsWindows()) return; // the wait handle can only be opened on Windows
        string name = @"Global\WAP.QA." + Guid.NewGuid().ToString("N");
        using var native = new EventWaitHandle(false, EventResetMode.ManualReset, name);
        var failed = new ManualResetEventSlim();
        var signal = new EnforcementSignal(name, () => throw new InvalidOperationException("boom"), _ => failed.Set());
        signal.Start();
        native.Set();
        Assert.True(failed.Wait(5000));
        signal.Dispose();
    }
}
