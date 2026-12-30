using Xunit;

namespace BluetoothBatteryTray.Tests;

public sealed class ApplicationUpdaterValidationTests
{
    [Theory]
    [InlineData("v1.2.3", 1, 2, 3)]
    [InlineData("v0.0.0", 0, 0, 0)]
    public void ParsesStableThreeComponentVersionTag(string tag, int major, int minor, int build)
    {
        Assert.True(ApplicationUpdater.TryParseVersionTag(tag, out var version));
        Assert.Equal(new Version(major, minor, build), version);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1.2.3")]
    [InlineData("v1.2")]
    [InlineData("v1.2.3.4")]
    [InlineData("v1.2.3-preview")]
    public void RejectsInvalidVersionTags(string? tag)
    {
        Assert.False(ApplicationUpdater.TryParseVersionTag(tag, out _));
    }

    [Fact]
    public void ParsesValidSha256Digest()
    {
        const string digest = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        Assert.True(ApplicationUpdater.TryParseSha256($"sha256:{digest}", out var parsed));
        Assert.Equal(digest, parsed);
    }

    [Theory]
    [InlineData("sha256:")]
    [InlineData("sha256:0123456789abcdef")]
    [InlineData("sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef0")]
    [InlineData("sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdeg")]
    [InlineData(null)]
    public void RejectsInvalidSha256Digest(string? value)
    {
        Assert.False(ApplicationUpdater.TryParseSha256(value, out var parsed));
        Assert.Equal(string.Empty, parsed);
    }
}
