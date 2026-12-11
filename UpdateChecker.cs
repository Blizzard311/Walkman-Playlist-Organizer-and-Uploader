using System;
using System.IO;
using System.Net;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace M3U8Tool
{
    static class UpdateChecker
    {
        const string Repository = "Blizzard311/Walkman-Playlist-Organizer-and-Uploader";
        const string LatestReleaseApi = "https://api.github.com/repos/" + Repository + "/releases/latest";
        internal const string ReleasesPage = "https://github.com/" + Repository + "/releases/latest";
        const int StartupTimeoutMilliseconds = 3000;

        [DataContract]
        sealed class Release
        {
            [DataMember(Name = "tag_name", IsRequired = true)]
            public string Tag { get; set; }

            [DataMember(Name = "draft", IsRequired = true)]
            public bool Draft { get; set; }

            [DataMember(Name = "prerelease", IsRequired = true)]
            public bool Prerelease { get; set; }
        }

        internal static string CheckForUpdate()
        {
            // The startup deadline also covers DNS, proxy discovery and response parsing.
            var check = Task.Factory.StartNew<string>(QueryLatestRelease, CancellationToken.None,
                TaskCreationOptions.None, TaskScheduler.Default);
            return check.Wait(StartupTimeoutMilliseconds) ? check.Result : null;
        }

        static string QueryLatestRelease()
        {
            try
            {
                // Older framework targets use legacy TLS defaults. Retain the system default when enabled.
                const SecurityProtocolType Tls12 = (SecurityProtocolType)3072;
                if (ServicePointManager.SecurityProtocol != 0)
                    ServicePointManager.SecurityProtocol = Tls12;

                var request = (HttpWebRequest)WebRequest.Create(LatestReleaseApi);
                request.UserAgent = "WalkmanPlaylistTool/" + AppInfo.Version;
                request.Accept = "application/vnd.github+json";
                request.KeepAlive = false;
                request.Timeout = StartupTimeoutMilliseconds;
                request.ReadWriteTimeout = StartupTimeoutMilliseconds;

                using (var response = request.GetResponse())
                using (var stream = response.GetResponseStream())
                    return FindNewerVersion(stream, AppInfo.Version);
            }
            catch (WebException ex)
            {
                using (ex.Response) return null;
            }
            catch (Exception ex) { Program.LogErr(ex); return null; }
        }

        internal static string FindNewerVersion(Stream stream, string installedVersion)
        {
            var serializer = new DataContractJsonSerializer(typeof(Release));
            Release release;
            try { release = (Release)serializer.ReadObject(stream); }
            catch (SerializationException) { return null; }

            if (release == null || release.Draft || release.Prerelease) return null;
            Version latest = ParseVersion(release.Tag);
            Version installed = ParseVersion(installedVersion);
            return latest != null && installed != null && latest > installed ? release.Tag : null;
        }

        static Version ParseVersion(string tag)
        {
            if (string.IsNullOrEmpty(tag) || !Regex.IsMatch(tag, @"\A[vV]?[0-9]+(?:\.[0-9]+){1,3}\z")) return null;
            Version version;
            if (!Version.TryParse(tag.TrimStart('v', 'V'), out version)) return null;
            return new Version(version.Major, version.Minor, Math.Max(0, version.Build), Math.Max(0, version.Revision));
        }
    }
}
