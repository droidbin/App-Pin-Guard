using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using WindowsAppProtector.Localization;

namespace WindowsAppProtector.Services;

public sealed class GitHubUpdateService
{
    private const string Owner = "droidbin";
    private const string Repository = "App-Pin-Guard";
    private const string ApiUrl = "https://api.github.com/repos/" + Owner + "/" + Repository + "/releases/latest";
    internal const string UpdateStagingPrefix = "WindowsAppProtector.Update";
    private const string TokenEnvironmentVariable = "WINDOWS_APP_PROTECTOR_GITHUB_TOKEN";
    private static readonly HttpClient HttpClient = CreateHttpClient();

    public Version CurrentVersion =>
        Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0, 0);

    public const string StableChannel = "stable";
    public const string BetaChannel = "beta";

    private const string ListUrl = "https://api.github.com/repos/" + Owner + "/" + Repository + "/releases?per_page=30";

    public async Task<UpdateCheckResult> CheckForUpdateAsync(
        string channel = StableChannel, CancellationToken cancellationToken = default)
    {
        try
        {
            return string.Equals(channel, BetaChannel, StringComparison.OrdinalIgnoreCase)
                ? await CheckBetaChannelAsync(cancellationToken)
                : await CheckStableChannelAsync(cancellationToken);
        }
        catch (HttpRequestException)
        {
            return UpdateCheckResult.Failed(Loc.T(
                "GitHub에 연결할 수 없습니다. 인터넷 연결을 확인한 뒤 다시 시도하세요.",
                "Could not reach GitHub. Check your internet connection and try again."));
        }
        catch (JsonException)
        {
            return UpdateCheckResult.Failed(Loc.T(
                "GitHub 릴리즈 정보가 올바르지 않습니다. 잠시 후 다시 시도하세요.",
                "The GitHub release information is not valid. Try again later."));
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return UpdateCheckResult.Failed(Loc.T(
                "GitHub 응답이 너무 오래 걸립니다. 잠시 후 다시 시도하세요.",
                "GitHub took too long to answer. Try again later."));
        }
    }

    private async Task<UpdateCheckResult> CheckBetaChannelAsync(CancellationToken cancellationToken)
    {
        using var response = await HttpClient.GetAsync(ListUrl, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return UpdateCheckResult.Failed(
                Loc.T($"GitHub 릴리즈 정보를 확인할 수 없습니다. ({(int)response.StatusCode})",
                    $"Could not read the GitHub release information. ({(int)response.StatusCode})"));
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            return UpdateCheckResult.Failed(Loc.T("GitHub 릴리즈 목록을 해석할 수 없습니다.", "Could not parse the GitHub release list."));
        }

        GitHubReleaseInfo? best = null;
        var bestRank = (Version: new Version(0, 0, 0, 0), Pre: -1);
        foreach (var item in document.RootElement.EnumerateArray())
        {
            if (item.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True)
            {
                continue;
            }

            var tag = GetString(item, "tag_name");
            if (!TryParseRank(tag, out var rank) || FindInstallerAsset(item) is not { } asset)
            {
                continue;
            }

            if (best is null || CompareRank(rank, bestRank) > 0)
            {
                best = new GitHubReleaseInfo(rank.Version, tag, GetString(item, "name"),
                    GetString(item, "html_url"), asset.Name, asset.DownloadUrl, asset.Sha256);
                bestRank = rank;
            }
        }

        if (best is null)
        {
            return UpdateCheckResult.Failed(Loc.T("설치 가능한 릴리즈를 찾을 수 없습니다.", "No installable release was found."));
        }

        var informational = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? string.Empty;
        var current = TryParseRank(informational, out var currentRank)
            ? currentRank
            : (NormalizeVersion(CurrentVersion), int.MaxValue);
        return CompareRank(bestRank, current) > 0
            ? UpdateCheckResult.Available(best)
            : UpdateCheckResult.NotAvailable(best);
    }

    /// <summary>Parses "v2.0.0-beta.6" into (2.0.0.0, 6). Stable releases rank above any beta of the same version.</summary>
    internal static bool TryParseRank(string tagName, out (Version Version, int Pre) rank)
    {
        rank = (new Version(0, 0, 0, 0), int.MaxValue);
        if (!TryParseVersion(tagName, out var version))
        {
            return false;
        }

        var normalized = tagName.Trim();
        var plus = normalized.IndexOf('+');
        if (plus >= 0)
        {
            normalized = normalized[..plus];
        }

        var dash = normalized.IndexOf('-');
        var pre = int.MaxValue;
        if (dash >= 0)
        {
            var suffix = normalized[(dash + 1)..];
            var dot = suffix.LastIndexOf('.');
            pre = dot >= 0 && int.TryParse(suffix[(dot + 1)..], out var number) ? number : 0;
        }

        rank = (NormalizeVersion(version), pre);
        return true;
    }

    internal static int CompareRank((Version Version, int Pre) left, (Version Version, int Pre) right)
    {
        var comparison = left.Version.CompareTo(right.Version);
        return comparison != 0 ? comparison : left.Pre.CompareTo(right.Pre);
    }

    private async Task<UpdateCheckResult> CheckStableChannelAsync(CancellationToken cancellationToken)
    {
        using var response = await HttpClient.GetAsync(ApiUrl, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return UpdateCheckResult.Failed(
                Loc.T("GitHub에 배포된 최신 릴리즈가 없습니다. 저장소의 Releases에 v버전 태그와 Setup.exe를 포함한 published release를 먼저 만들어야 합니다.",
                    "No published release exists on GitHub. Create a release with a version tag and Setup.exe first."));
        }

        if (!response.IsSuccessStatusCode)
        {
            return UpdateCheckResult.Failed(
                Loc.T($"GitHub 릴리즈 정보를 확인할 수 없습니다. ({(int)response.StatusCode})",
                    $"Could not read the GitHub release information. ({(int)response.StatusCode})"));
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var root = document.RootElement;

        var tagName = GetString(root, "tag_name");
        if (!TryParseVersion(tagName, out var latestVersion))
        {
            return UpdateCheckResult.Failed(Loc.T("GitHub 릴리즈 버전을 해석할 수 없습니다.", "Could not parse the GitHub release version."));
        }

        var asset = FindInstallerAsset(root);
        if (asset is null)
        {
            return UpdateCheckResult.Failed(Loc.T("릴리즈에서 Setup.exe 또는 WindowsAppProtector.zip을 찾을 수 없습니다.", "The release has no Setup.exe or WindowsAppProtector.zip."));
        }

        var release = new GitHubReleaseInfo(
            latestVersion,
            tagName,
            GetString(root, "name"),
            GetString(root, "html_url"),
            asset.Value.Name,
            asset.Value.DownloadUrl,
            asset.Value.Sha256);

        var isCurrentPrerelease = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?.Contains('-', StringComparison.Ordinal) == true;
        return IsNewerRelease(latestVersion, CurrentVersion, isCurrentPrerelease)
            ? UpdateCheckResult.Available(release)
            : UpdateCheckResult.NotAvailable(release);
    }

    public async Task<string> DownloadInstallerAsync(
        GitHubReleaseInfo release,
        CancellationToken cancellationToken = default)
    {
        // Refuse before anything is downloaded: an installer that cannot be verified is never started.
        if (!IsValidSha256(release.Sha256))
        {
            throw new InvalidDataException(Loc.T("릴리스에 유효한 SHA-256 검증 정보가 없습니다. 설치를 중단했습니다.", "The release has no valid SHA-256 information. Installation stopped."));
        }

        if (!IsSafeAssetName(release.AssetName) || !IsAllowedDownloadUrl(release.AssetDownloadUrl))
        {
            throw new InvalidDataException(Loc.T("릴리스의 다운로드 정보가 올바르지 않습니다. 설치를 중단했습니다.", "The release download information is not valid. Installation stopped."));
        }

        // The installer is verified here and then started with administrator rights, so it is downloaded into
        // a folder only SYSTEM and Administrators can write, not the user's %TEMP%: unelevated code in the same
        // account could otherwise replace it (or, for the zip asset, what is unpacked) after the hash check.
        SecureStaging.DeleteStale(UpdateStagingPrefix, keep: string.Empty);
        var updateDirectory = SecureStaging.CreateDirectory(UpdateStagingPrefix);
        try
        {
            var assetPath = Path.Combine(updateDirectory, release.AssetName);
            await DownloadFileAsync(release.AssetDownloadUrl, assetPath, cancellationToken);
            await VerifySha256Async(assetPath, release.Sha256, cancellationToken);
            return ExtractSetupIfPackaged(assetPath, updateDirectory);
        }
        catch
        {
            // A failed or tampered download must not stay behind (or be found again by a retry).
            try { Directory.Delete(updateDirectory, recursive: true); } catch { }
            throw;
        }
    }

    private static async Task DownloadFileAsync(string url, string assetPath, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await HttpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            // Redirects are followed automatically, so where the bytes really come from is checked here.
            if (response.RequestMessage?.RequestUri is not { } finalUri || !IsAllowedFinalUri(finalUri))
            {
                throw new InvalidDataException(Loc.T("릴리스의 다운로드 정보가 올바르지 않습니다. 설치를 중단했습니다.", "The release download information is not valid. Installation stopped."));
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new IOException(Loc.T(
                    $"업데이트 파일을 다운로드할 수 없습니다. ({(int)response.StatusCode})",
                    $"Could not download the update file. ({(int)response.StatusCode})"));
            }

            await using var downloadStream = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using var fileStream = new FileStream(assetPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await downloadStream.CopyToAsync(fileStream, cancellationToken);
            await fileStream.FlushAsync(cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            throw new IOException(Loc.T(
                "업데이트 파일을 다운로드하는 중 연결이 끊겼습니다. 인터넷 연결을 확인한 뒤 다시 시도하세요.",
                "The connection was lost while downloading the update. Check your internet connection and try again."), ex);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new IOException(Loc.T(
                "업데이트 파일 다운로드가 시간 초과되었습니다. 다시 시도하세요.",
                "Downloading the update timed out. Try again."), ex);
        }
    }

    /// <summary>Throws InvalidDataException unless the file's SHA-256 equals the expected hex digest; deletes the file then.</summary>
    internal static async Task VerifySha256Async(string path, string expectedHex, CancellationToken cancellationToken = default)
    {
        if (!IsValidSha256(expectedHex))
        {
            throw new InvalidDataException(Loc.T("릴리스에 유효한 SHA-256 검증 정보가 없습니다. 설치를 중단했습니다.", "The release has no valid SHA-256 information. Installation stopped."));
        }

        byte[] actualHash;
        await using (var assetStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            actualHash = await SHA256.HashDataAsync(assetStream, cancellationToken);
        }

        if (!CryptographicOperations.FixedTimeEquals(actualHash, Convert.FromHexString(expectedHex)))
        {
            try { File.Delete(path); } catch { }
            throw new InvalidDataException(Loc.T(
                "다운로드한 업데이트 파일의 SHA-256이 릴리스 정보와 일치하지 않습니다. 파일이 손상되었거나 변조되었을 수 있어 설치하지 않았습니다.",
                "The SHA-256 of the downloaded file does not match the release. It may be corrupted or tampered with, so it was not installed."));
        }
    }

    /// <summary>Returns the Setup.exe to start: the asset itself, or the one inside the verified zip.</summary>
    internal static string ExtractSetupIfPackaged(string assetPath, string updateDirectory)
    {
        if (Path.GetExtension(assetPath).Equals(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return assetPath;
        }

        if (Path.GetExtension(assetPath).Equals(".zip", StringComparison.OrdinalIgnoreCase))
        {
            var extractDirectory = Path.Combine(updateDirectory, "package");
            try
            {
                ZipFile.ExtractToDirectory(assetPath, extractDirectory);
            }
            catch (InvalidDataException ex)
            {
                throw new InvalidDataException(Loc.T("다운로드한 업데이트 패키지가 손상되었습니다.", "The downloaded update package is damaged."), ex);
            }

            var setupPath = Directory
                .EnumerateFiles(extractDirectory, "Setup.exe", SearchOption.AllDirectories)
                .FirstOrDefault();

            if (!string.IsNullOrWhiteSpace(setupPath))
            {
                return setupPath;
            }
        }

        throw new InvalidOperationException(Loc.T("다운로드한 업데이트 패키지에서 Setup.exe를 찾을 수 없습니다.", "Setup.exe was not found in the downloaded package."));
    }

    /// <summary>A bare file name: no folder, no "..", no characters Windows rejects.</summary>
    internal static bool IsSafeAssetName(string name)
    {
        return !string.IsNullOrWhiteSpace(name) &&
            name == Path.GetFileName(name) &&
            name != "." && name != ".." &&
            name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
    }

    internal static bool IsHttpsUrl(string url)
    {
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;
    }

    /// <summary>Only a release asset of this repository, over HTTPS, is ever requested.</summary>
    internal static bool IsAllowedDownloadUrl(string url)
    {
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
            uri.IsDefaultPort && uri.Host == "github.com" &&
            uri.AbsolutePath.StartsWith("/" + Owner + "/" + Repository + "/releases/download/", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>After redirects: the asset URL itself, or a GitHub asset host (their names have changed before).</summary>
    internal static bool IsAllowedFinalUri(Uri uri)
    {
        return uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort &&
            (IsAllowedDownloadUrl(uri.AbsoluteUri) ||
                uri.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase));
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient();
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("AppPINGuard", "1.0"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        var token = ReadGitHubToken();
        if (!string.IsNullOrWhiteSpace(token))
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return client;
    }

    private static string ReadGitHubToken()
    {
        var token = Environment.GetEnvironmentVariable(TokenEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(token))
        {
            return token.Trim();
        }

        try
        {
            var tokenPath = Path.Combine(WapPaths.Root, "github-token.txt");
            return File.Exists(tokenPath) ? File.ReadAllText(tokenPath).Trim() : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static (string Name, string DownloadUrl, string Sha256)? FindInstallerAsset(JsonElement root)
    {
        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        (string Name, string DownloadUrl, string Sha256)? zipAsset = null;
        foreach (var asset in assets.EnumerateArray())
        {
            var name = GetString(asset, "name");
            var downloadUrl = GetString(asset, "browser_download_url");
            var digest = GetString(asset, "digest");
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(downloadUrl))
            {
                continue;
            }

            if (name.Equals("Setup.exe", StringComparison.OrdinalIgnoreCase))
            {
                return (name, downloadUrl, NormalizeSha256(digest));
            }

            if (name.Equals("WindowsAppProtector.zip", StringComparison.OrdinalIgnoreCase))
            {
                zipAsset = (name, downloadUrl, NormalizeSha256(digest));
            }
        }

        return zipAsset;
    }

    internal static string NormalizeSha256(string digest)
    {
        const string prefix = "sha256:";
        if (digest == null)
        {
            return string.Empty;
        }

        digest = digest.Trim();
        return digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? digest[prefix.Length..].Trim()
            : string.Empty;
    }

    internal static bool IsValidSha256(string? value)
    {
        return value is not null && value.Length == 64 && value.All(Uri.IsHexDigit);
    }

    private static string GetString(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var property) &&
            property.ValueKind == JsonValueKind.String
                ? property.GetString() ?? string.Empty
                : string.Empty;
    }

    internal static bool IsNewerRelease(Version latestVersion, Version currentVersion, bool isCurrentPrerelease)
    {
        var versionComparison = NormalizeVersion(latestVersion).CompareTo(NormalizeVersion(currentVersion));
        return versionComparison > 0 || (versionComparison == 0 && isCurrentPrerelease);
    }

    internal static bool TryParseVersion(string tagName, out Version version)
    {
        version = new Version(0, 0, 0, 0);
        var normalized = tagName.Trim();
        if (normalized.StartsWith("v", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[1..];
        }

        var metadataStart = normalized.IndexOfAny(new[] { '-', '+' });
        if (metadataStart >= 0)
        {
            normalized = normalized[..metadataStart];
        }

        return Version.TryParse(normalized, out version!);
    }

    internal static Version NormalizeVersion(Version version)
    {
        return new Version(
            Math.Max(version.Major, 0),
            Math.Max(version.Minor, 0),
            Math.Max(version.Build, 0),
            Math.Max(version.Revision, 0));
    }
}

public sealed record GitHubReleaseInfo(
    Version LatestVersion,
    string TagName,
    string ReleaseName,
    string ReleasePageUrl,
    string AssetName,
    string AssetDownloadUrl,
    string Sha256);

public sealed class UpdateCheckResult
{
    private UpdateCheckResult(bool isUpdateAvailable, GitHubReleaseInfo? release, string errorMessage)
    {
        IsUpdateAvailable = isUpdateAvailable;
        Release = release;
        ErrorMessage = errorMessage;
    }

    public bool IsUpdateAvailable { get; }

    public GitHubReleaseInfo? Release { get; }

    public string ErrorMessage { get; }

    public static UpdateCheckResult Available(GitHubReleaseInfo release)
    {
        return new UpdateCheckResult(true, release, string.Empty);
    }

    public static UpdateCheckResult NotAvailable(GitHubReleaseInfo release)
    {
        return new UpdateCheckResult(false, release, string.Empty);
    }

    public static UpdateCheckResult Failed(string errorMessage)
    {
        return new UpdateCheckResult(false, null, errorMessage);
    }
}
