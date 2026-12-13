using System.Security.Cryptography;
using System.Text;
using WindowsAppProtector.Services;
using Xunit;

namespace UnitTests;

public sealed class Sha256HardeningTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("wap-sha-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [Fact]
    public void FileFingerprint_Matches_Known_Vector()
    {
        var path = Path.Combine(_dir, "abc.bin");
        File.WriteAllBytes(path, Encoding.ASCII.GetBytes("abc"));

        var (size, hash) = FileFingerprint.Compute(path);

        Assert.Equal(3, size);
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", hash);
    }

    [Fact]
    public void FileFingerprint_Empty_File_Has_Empty_Sha256_Constant()
    {
        var path = Path.Combine(_dir, "empty.bin");
        File.WriteAllBytes(path, Array.Empty<byte>());

        var (size, hash) = FileFingerprint.Compute(path);

        Assert.Equal(0, size);
        Assert.Equal("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", hash);
    }

    [Fact]
    public void FileFingerprint_Does_Not_Throw_For_Missing_Directory_Or_Bad_Paths()
    {
        Assert.Equal((0L, string.Empty), FileFingerprint.Compute(Path.Combine(_dir, "missing.exe")));
        Assert.Equal((0L, string.Empty), FileFingerprint.Compute(_dir));
        Assert.Equal((0L, string.Empty), FileFingerprint.Compute(string.Empty));
        Assert.Equal((0L, string.Empty), FileFingerprint.Compute("bad\0path"));
    }

    [Fact]
    public void FileFingerprint_Reads_A_File_Another_Process_Holds_Open()
    {
        var path = Path.Combine(_dir, "busy.bin");
        using (var writer = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
        {
            writer.Write(new byte[] { 1, 2, 3 });
            writer.Flush();
            var (size, hash) = FileFingerprint.Compute(path);
            Assert.Equal(3, size);
            Assert.Equal(64, hash.Length);
        }
    }

    [Theory]
    [InlineData("sha256:ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", true)]
    [InlineData("SHA256:BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD", true)]
    [InlineData("  sha256:ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad  ", true)]
    [InlineData("sha1:ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", false)]
    [InlineData("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", false)]
    [InlineData("sha256:abc", false)]
    [InlineData("sha256:zz7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", false)]
    [InlineData("sha256:", false)]
    [InlineData("", false)]
    public void Release_Digest_Is_Accepted_Only_When_A_Full_Sha256(string digest, bool valid)
    {
        Assert.Equal(valid, GitHubUpdateService.IsValidSha256(GitHubUpdateService.NormalizeSha256(digest)));
    }

    [Fact]
    public void NormalizeSha256_Tolerates_Null()
    {
        Assert.Equal(string.Empty, GitHubUpdateService.NormalizeSha256(null!));
        Assert.False(GitHubUpdateService.IsValidSha256(null!));
    }

    [Fact]
    public async Task DownloadInstaller_Refuses_Release_Without_Valid_Hash_Before_Any_Network_Call()
    {
        var release = new GitHubReleaseInfo(new Version(9, 9, 9), "v9.9.9", "x", "https://invalid.invalid/r",
            "Setup.exe", "https://invalid.invalid/Setup.exe", string.Empty);

        await Assert.ThrowsAsync<InvalidDataException>(() => new GitHubUpdateService().DownloadInstallerAsync(release));
    }
}

public sealed class PinHashHardeningTests
{
    [Fact]
    public void Verify_Rejects_Tampered_Iteration_Count_Without_Stalling()
    {
        var record = PinHash.Create("123456");
        record.Iterations = int.MaxValue;
        Assert.False(PinHash.Verify("123456", record));
    }

    [Fact]
    public void Verify_Uses_Default_Iterations_When_Count_Is_Not_Positive()
    {
        var record = PinHash.Create("123456");
        record.Iterations = 0;
        Assert.True(PinHash.Verify("123456", record));
        record.Iterations = -5;
        Assert.True(PinHash.Verify("123456", record));
    }

    [Fact]
    public void Verify_And_IsValid_Tolerate_Null_Fields_And_Null_Pin()
    {
        var record = PinHash.Create("123456");
        Assert.False(PinHash.Verify(null!, record));
        Assert.False(PinHash.Verify("123456", null!));
        Assert.False(PinHash.IsValid(new PinRecord { Salt = null!, Hash = "aGFzaA==" }));
        Assert.False(PinHash.IsValid(new PinRecord { Salt = "c2FsdA==", Hash = null! }));
        Assert.False(PinHash.Verify("123456", new PinRecord { Salt = null!, Hash = "aGFzaA==" }));
        Assert.False(PinHash.IsValid(null!));
    }

    [Fact]
    public void IsValid_Rejects_Wrong_Lengths_And_Accepts_Unset_Or_Created()
    {
        Assert.True(PinHash.IsValid(new PinRecord()));
        Assert.True(PinHash.IsValid(PinHash.Create("1234")));
        Assert.False(PinHash.IsValid(new PinRecord { Salt = "c2FsdA==", Hash = "aGFzaA==" }));
    }
}
