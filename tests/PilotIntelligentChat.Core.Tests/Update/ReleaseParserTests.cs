// Adapted for PilotIntelligentChat from PilotOpenTools/PilotLookUp (97839ac), Apache-2.0.
using System;
using System.IO;
using Xunit;

namespace PilotIntelligentChat.Update.Tests
{
    public class ReleaseParserTests
    {
        private static ReleaseInfo Parse(string json) => ReleaseParser.Parse(json, TestData.Repo, "PilotIntelligentChat.zip");

        [Fact]
        public void Parses_a_real_release()
        {
            var zip = new byte[] { 1, 2, 3, 4 };
            var release = Parse(TestData.ReleaseJson("2.9.0.0", zip));

            Assert.Equal("2.9.0.0", release.Tag);
            Assert.Equal(0, ModuleVersion.Compare(release.Version, new Version(2, 9, 0, 0)));
            Assert.Equal("PilotIntelligentChat.zip", release.AssetName);
            Assert.Equal(4, release.AssetSize);
            Assert.Equal(FileUtil.Sha256Hex(zip), release.Sha256);
            Assert.Equal("https://github.com/PilotOpenTools/PilotIntelligentChat/releases/download/2.9.0.0/PilotIntelligentChat.zip", release.AssetUrl);
            Assert.Equal("https://github.com/PilotOpenTools/PilotIntelligentChat/releases/tag/2.9.0.0", release.PageUrl);
            Assert.Equal(new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc), release.PublishedUtc);
            Assert.Equal("- что изменилось", release.Notes);
            Assert.True(release.CanInstall);
        }

        [Fact]
        public void Old_release_without_digest_is_readable_but_not_installable()
        {
            var release = Parse(TestData.ReleaseJson("2.7.0.0", withDigest: false));
            Assert.Null(release.Sha256);
            Assert.False(release.CanInstall);
        }

        [Theory]
        [InlineData("sha256:" + "AB" + "0123456789012345678901234567890123456789012345678901234567890123", null)]   // 66 символов
        [InlineData("sha1:0123456789012345678901234567890123456789", null)]
        [InlineData("sha256:xyz", null)]
        [InlineData("sha256:" + "g123456789012345678901234567890123456789012345678901234567890123", null)]
        [InlineData("", null)]
        [InlineData(null, null)]
        public void Digest_must_be_sha256_hex(string digest, string expected)
        {
            Assert.Equal(expected, ReleaseParser.ParseDigest(digest));
        }

        [Fact]
        public void Digest_is_lowercased()
        {
            var upper = "sha256:" + new string('A', 64);
            Assert.Equal(new string('a', 64), ReleaseParser.ParseDigest(upper));
        }

        [Fact]
        public void Prerelease_is_rejected()
        {
            Assert.Throws<InvalidDataException>(() => Parse(TestData.ReleaseJson("2.9.0.0", prerelease: true)));
        }

        [Fact]
        public void Draft_is_rejected()
        {
            var json = TestData.ReleaseJson("2.9.0.0").Replace("\"draft\":false", "\"draft\":true");
            Assert.Throws<InvalidDataException>(() => Parse(json));
        }

        [Theory]
        [InlineData("latest")]
        [InlineData("2.9.0-rc1")]
        [InlineData("release-2.9")]
        public void Tag_must_be_a_version(string tag)
        {
            Assert.Throws<InvalidDataException>(() => Parse(TestData.ReleaseJson(tag)));
        }

        [Fact]
        public void Missing_asset_is_rejected()
        {
            Assert.Throws<InvalidDataException>(() => Parse(TestData.ReleaseJson("2.9.0.0", asset: "Other.zip")));
        }

        [Theory]
        [InlineData("starter")]
        [InlineData("new")]
        public void Asset_still_uploading_is_rejected(string state)
        {
            Assert.Throws<InvalidDataException>(() => Parse(TestData.ReleaseJson("2.9.0.0", state: state)));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-5)]
        [InlineData(ReleaseParser.MaxAssetBytes + 1)]
        public void Asset_size_must_be_sane(long size)
        {
            Assert.Throws<InvalidDataException>(() => Parse(TestData.ReleaseJson("2.9.0.0", size: size)));
        }

        [Theory]
        [InlineData("https://evil.example/PilotOpenTools/PilotIntelligentChat/releases/download/2.9.0.0/PilotIntelligentChat.zip")]
        [InlineData("https://github.com/someone/else/releases/download/2.9.0.0/PilotIntelligentChat.zip")]
        [InlineData("https://github.com/PilotOpenTools/PilotIntelligentChat/releases/download/1.0.0.0/PilotIntelligentChat.zip")]
        [InlineData("http://github.com/PilotOpenTools/PilotIntelligentChat/releases/download/2.9.0.0/PilotIntelligentChat.zip")]
        [InlineData("https://user:pass@github.com/PilotOpenTools/PilotIntelligentChat/releases/download/2.9.0.0/PilotIntelligentChat.zip")]
        [InlineData("https://github.com.evil.example/PilotOpenTools/PilotIntelligentChat/releases/download/2.9.0.0/PilotIntelligentChat.zip")]
        [InlineData("not a url")]
        public void Download_url_must_belong_to_the_repository_and_tag(string url)
        {
            Assert.Throws<InvalidDataException>(() => Parse(TestData.ReleaseJson("2.9.0.0", downloadUrl: url)));
        }

        [Theory]
        [InlineData("")]
        [InlineData("{}")]
        [InlineData("not json")]
        [InlineData("[1,2]")]
        public void Garbage_is_an_error_not_an_exception_of_another_kind(string json)
        {
            Assert.Throws<InvalidDataException>(() => Parse(json));
        }

        [Fact]
        public void Page_url_outside_github_is_replaced()
        {
            var json = TestData.ReleaseJson("2.9.0.0").Replace("https://github.com/PilotOpenTools/PilotIntelligentChat/releases/tag/2.9.0.0", "https://evil.example/x");
            Assert.Equal("https://github.com/PilotOpenTools/PilotIntelligentChat/releases/tag/2.9.0.0", Parse(json).PageUrl);
        }

        [Theory]
        [InlineData("https://github.com/PilotOpenTools/PilotIntelligentChat/releases/download/2.9.0.0/PilotIntelligentChat.zip", true)]
        [InlineData("https://github.com/pilotopentools/pilotintelligentchat/releases/download/2.9.0.0/PilotIntelligentChat.zip", true)]
        [InlineData("https://github.com/PilotOpenTools/PilotIntelligentChat/releases/download/2.9.0.0/../../x.zip", false)]
        public void Release_download_check(string url, bool expected)
        {
            Assert.Equal(expected, ReleaseParser.IsReleaseDownload(url, TestData.Repo, "2.9.0.0"));
        }

        [Theory]
        [InlineData("https://github.com/x", true)]
        [InlineData("https://objects.githubusercontent.com/github-production-release-asset/1", true)]
        [InlineData("https://release-assets.githubusercontent.com/x", true)]
        [InlineData("http://github.com/x", false)]
        [InlineData("https://githubusercontent.com/x", false)]
        [InlineData("https://evilgithubusercontent.com/x", false)]
        [InlineData("https://github.com.evil.example/x", false)]
        [InlineData("https://user@github.com/x", false)]
        public void Redirect_allowlist(string url, bool expected)
        {
            Assert.Equal(expected, ReleaseParser.IsAllowedRedirect(new Uri(url)));
        }
    }
}
