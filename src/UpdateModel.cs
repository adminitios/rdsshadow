using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace RdsShadow
{
    [DataContract]
    public sealed class ReleaseAsset
    {
        [DataMember(Name = "name")] public string Name { get; set; }
        [DataMember(Name = "browser_download_url")] public string Url { get; set; }
        [DataMember(Name = "size")] public long Size { get; set; }
        [DataMember(Name = "digest")] public string Digest { get; set; }
    }
    [DataContract]
    public sealed class PublicRelease
    {
        [DataMember(Name = "tag_name")] public string Tag { get; set; }
        [DataMember(Name = "draft")] public bool Draft { get; set; }
        [DataMember(Name = "prerelease")] public bool Prerelease { get; set; }
        [DataMember(Name = "assets")] public List<ReleaseAsset> Assets { get; set; }
    }
    public sealed class UpdateCandidate
    {
        public Version Version;
        public bool Prerelease;
        public ReleaseAsset Installer, Checksums;
    }
    public static class UpdateRules
    {
        public const string Repository = "https://github.com/adminitios/rdsshadow";
        public static Version ParseTag(string tag)
        {
            Version version;
            return tag != null && Regex.IsMatch(tag, @"\Av[0-9]+\.[0-9]+\.[0-9]+\z") && Version.TryParse(tag.Substring(1), out version) ? version : null;
        }
        public static UpdateCandidate Select(IEnumerable<PublicRelease> releases, Version installed, bool previews)
        {
            var release = (releases ?? Enumerable.Empty<PublicRelease>())
                .Where(r => r != null && !r.Draft && (previews || !r.Prerelease) && ParseTag(r.Tag) != null)
                .OrderByDescending(r => ParseTag(r.Tag)).FirstOrDefault();
            if (release == null || ParseTag(release.Tag) <= new Version(installed.Major, installed.Minor, Math.Max(0, installed.Build))) return null;
            string name = "RdsShadow-" + ParseTag(release.Tag) + "-setup.exe";
            var installer = Asset(release, name, 64L * 1024 * 1024);
            var sums = Asset(release, "SHA256SUMS.txt", 128 * 1024);
            return new UpdateCandidate { Version = ParseTag(release.Tag), Prerelease = release.Prerelease, Installer = installer, Checksums = sums };
        }
        private static ReleaseAsset Asset(PublicRelease release, string name, long maxSize)
        {
            var matches = (release.Assets ?? new List<ReleaseAsset>()).Where(a => a != null && a.Name == name).ToArray();
            string expected = Repository + "/releases/download/" + release.Tag + "/" + name;
            if (matches.Length != 1 || matches[0].Url != expected || matches[0].Size <= 0 || matches[0].Size > maxSize)
                throw new InvalidDataException(L.T("Выпуск не содержит однозначного проверяемого установщика и контрольных сумм."));
            return matches[0];
        }
        public static string Checksum(string text, string filename)
        {
            var matches = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(line => Regex.Match(line, @"\A([0-9a-fA-F]{64})[ \t]+\*?(.+)\z"))
                .Where(m => m.Success && m.Groups[2].Value == filename).ToArray();
            if (matches.Length != 1) throw new InvalidDataException(L.T("Контрольная сумма установщика отсутствует или повторяется."));
            return matches[0].Groups[1].Value.ToLowerInvariant();
        }
        public static bool HashMatches(Stream stream, string expected)
        {
            if (expected == null || !Regex.IsMatch(expected, @"\A[0-9a-fA-F]{64}\z")) return false;
            using (var sha = SHA256.Create())
                return string.Equals(BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", ""), expected, StringComparison.OrdinalIgnoreCase);
        }
        public static bool AllowedDownloadRedirect(Uri uri)
        {
            if (uri == null || uri.Scheme != "https" || !uri.IsDefaultPort || uri.UserInfo.Length != 0) return false;
            return uri.Host == "release-assets.githubusercontent.com" || uri.Host == "objects.githubusercontent.com" || uri.Host == "github.com";
        }
    }
}
