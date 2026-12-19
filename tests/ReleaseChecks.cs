using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using M3U8Tool;
using WpdTool;

static class ReleaseChecks
{
    static void Check(string name, bool passed)
    {
        if (!passed) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }

    [STAThread]
    static void Main()
    {
        Check("v2.32.0 detects the stable v2.33 release",
            UpdateTag("v2.33", installed: "2.32.0") == "v2.33"
            && UpdateTag("v2.33", draft: true, installed: "2.32.0") == null
            && UpdateTag("v2.33", prerelease: true, installed: "2.32.0") == null);
        Check("startup check finds a newer stable release",
            UpdateTag("v2.33.1") == "v2.33.1" && UpdateTag("v2.34") == "v2.34");
        Check("startup check handles older and equivalent tags",
            UpdateTag("v2.31") == null && UpdateTag("v2.32") == null && UpdateTag("v2.32.0") == null
            && UpdateTag("v2.33.0") == null && UpdateTag("v" + AppInfo.Version) == null
            && UpdateTag("v" + AppInfo.WindowsVersion) == null);
        Check("startup check ignores draft, prerelease and invalid tags",
            UpdateTag("v2.34", draft: true) == null && UpdateTag("v2.34", prerelease: true) == null
            && UpdateTag("v2.34-rc1") == null);
        using (var invalid = new MemoryStream(Encoding.UTF8.GetBytes("{broken")))
            Check("startup check tolerates an invalid release response", UpdateChecker.FindNewerVersion(invalid, AppInfo.Version) == null);

        var patterns = Rules.AudioFileFilter.Split(new[] { '|' })[1].Split(new[] { ';' });
        Check("the upload picker includes all supported audio formats",
            Rules.AudioExt.All(ext => patterns.Contains("*" + ext)));

        string root = Path.Combine(Path.GetTempPath(), "walkman-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var uploadFolders = new UploadFolderHistory(root);
            const string walkman = "walkman\0sd\0Music";
            const string internalStorage = "walkman\0internal\0Music";
            Check("upload history distinguishes a missing choice from the Music folder", uploadFolders.Read(walkman) == null);
            uploadFolders.Remember(walkman, "专辑/Jazz");
            Check("the last upload folder survives reopening and is scoped to a storage volume",
                new UploadFolderHistory(root).Read(walkman) == "专辑/Jazz" && uploadFolders.Read(internalStorage) == null);
            uploadFolders.Remember(walkman, "");
            Check("the Music folder itself can be remembered", new UploadFolderHistory(root).Read(walkman) == "");
            string windowsSource = Path.Combine(root, "Downloads", "歌曲");
            Directory.CreateDirectory(windowsSource);
            uploadFolders.RememberSourceDirectory(windowsSource);
            Check("the source directory survives reopening independently of the destination",
                new UploadFolderHistory(root).ReadSourceDirectory() == windowsSource && uploadFolders.Read(walkman) == "");
            Directory.Delete(windowsSource);
            Check("an unavailable source directory uses the file picker default", uploadFolders.ReadSourceDirectory() == null);

            var fs = new FsBackend(root);
            string old = "#EXTM3U\r\nold.mp3\r\n";
            fs.CreateText("mix.m3u8", old);
            string target = Path.Combine(root, "mix.m3u8");
            Check("in-place exports are distinguished from copies with the same name",
                fs.IsSamePath("mix.m3u8", Path.Combine(root, ".", "mix.m3u8"))
                && !fs.IsSamePath("mix.m3u8", Path.Combine(root, "copies", "mix.m3u8"))
                && !fs.IsSamePath("mix.m3u8", Path.Combine(root, "mix.m3u")));
            if (Environment.OSVersion.Platform == PlatformID.Win32NT)
                Check("Windows recognizes a case-only difference in the export path",
                    fs.IsSamePath("mix.m3u8", Path.Combine(root, "MIX.M3U8")));

            // A hidden WinForms window needs a display on Mono. Do not show it or
            // start automatic device discovery during these state checks.
            if (Environment.OSVersion.Platform == PlatformID.Win32NT || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")))
            {
                using (var form = new MainForm())
                {
                    var doc = PlaylistDoc.Parse("mix.m3u8", old);
                    form.SetPlaylistDocument(doc, fs.ReadPlaylist(doc.Name));
                    Check("a verified playlist is clean", !form.HasUnsavedPlaylist());
                    doc.Items[0].Path = "edited.mp3";
                    Check("an edit is protected", form.HasUnsavedPlaylist());
                    form.SetPlaylistDocument(doc, null);
                    Check("an unverified write still protects the displayed contents", form.HasUnsavedPlaylist());
                    form.SetPlaylistDocument(null);
                    Check("an empty editor needs no confirmation", !form.HasUnsavedPlaylist());
                }
            }
            byte[] original = File.ReadAllBytes(target);
            bool rejected = false;
            try { fs.WriteText("mix.m3u8", new string('x', 8192) + "\ud800"); }
            catch (EncoderFallbackException) { rejected = true; }
            Check("failed save preserves the original bytes", rejected && File.ReadAllBytes(target).SequenceEqual(original));
            fs.WriteText("mix.m3u8", old.Replace("old.mp3", "new.mp3"));
            Check("complete save replaces the playlist", fs.ReadText("mix.m3u8").Contains("new.mp3"));
            fs.RenameFile("mix.m3u8", "renamed.m3u8");
            Check("rename preserves the playlist", !fs.FileExists("mix.m3u8") && fs.FileExists("renamed.m3u8"));

            var chinese = new byte[] { 0xd6, 0xd0, 0xce, 0xc4, 0x2e, 0x6d, 0x70, 0x33 };
            Check("GBK M3U path", PlaylistDoc.Decode("old.m3u", chinese) == "\u4e2d\u6587.mp3");
            var ambiguous = new byte[] { 0xd0, 0xa1, 0x2e, 0x6d, 0x70, 0x33 };
            Check("GBK candidate matches an existing Chinese track",
                PlaylistDoc.Decode("old.m3u", ambiguous, path => path == "\u5c0f.mp3", null) == "\u5c0f.mp3");
            Check("UTF-8 candidate matches an existing Cyrillic track",
                PlaylistDoc.Decode("old.m3u", ambiguous, path => path == "\u0421.mp3", null) == "\u0421.mp3");
            Check("unresolved encoding offers a preview of both readings",
                PlaylistDoc.Decode("old.m3u", ambiguous, path => false, (utf, gbk) =>
                    utf == "\u0421.mp3" && gbk == "\u5c0f.mp3") == "\u5c0f.mp3");
            Check("explicit UTF-8 M3U8 takes precedence",
                PlaylistDoc.Decode("mix.m3u8", ambiguous, path => true, null) == "\u0421.mp3");
            Check("encoded M3U can be reopened without guessing",
                PlaylistDoc.Decode("old.m3u", PlaylistDoc.Encode("\u5c0f.mp3")) == "\u5c0f.mp3");
            var loaded = fs.ReadPlaylist("renamed.m3u8");
            Check("unchanged playlist retains its revision", loaded.Matches(fs.ReadPlaylist("renamed.m3u8")));
            fs.RenameFile("renamed.m3u8", "archive.m3u8");
            fs.CreateText("renamed.m3u8", fs.ReadText("archive.m3u8"));
            if (Environment.OSVersion.Platform == PlatformID.Win32NT)
                Check("different Windows file with identical bytes has a different identity",
                    !loaded.Matches(fs.ReadPlaylist("renamed.m3u8")));
            var hash = PlaylistDoc.Parse("old.m3u8", "#EXTM3U\n#comment\n#EXTINF:-1,#intro\n#intro.mp3\n");
            Check("legacy hash track and comment", hash.Items.Single().Path == "#intro.mp3"
                && hash.Serialize().Contains(@".\#intro.mp3") && hash.Header.Contains("#comment"));
            Check("dot paths compare consistently", Rules.PathKey(@"album\.\a.mp3") == Rules.PathKey("./album/a.mp3"));

            var playlist = PlaylistDoc.Parse("mix.m3u8", "#EXTM3U\nAlbum/a.mp3\n./Album/a.mp3\n");
            var batch = new[] { new TrackItem { Path = @"album\a.mp3" }, new TrackItem { Path = @"album\b.mp3" } };
            Check("adding a folder appends only new paths and preserves existing duplicates",
                playlist.AddMissingTracks(batch) == 1 && playlist.AddMissingTracks(batch) == 0 && playlist.Items.Count == 3);

            string source = Path.Combine(root, "input.mp3");
            File.WriteAllText(source, "first");
            fs.Upload(source, "album", "a.mp3");
            fs.Upload(source, "album", "a.mp3");
            File.WriteAllText(source, "other");
            rejected = false;
            try { fs.Upload(source, "album", "a.mp3"); }
            catch (IOException) { rejected = true; }
            Check("different recording at the same name is preserved", rejected &&
                File.ReadAllText(Path.Combine(root, "album", "a.mp3")) == "first");

            var writer = (Action<Stream, uint, Func<byte[], int, int>>)Delegate.CreateDelegate(
                typeof(Action<Stream, uint, Func<byte[], int, int>>),
                typeof(WpdSession).GetMethod("WriteStream", BindingFlags.Static | BindingFlags.NonPublic));
            var input = new CountingInput(2147483648L + 77);
            long written = 0;
            writer(input, 128 * 1024, (b, n) => { written += n; return n; });
            Check("MTP writer streams beyond 2 GiB", written == input.Length && input.LargestBuffer <= 256 * 1024);
            rejected = false;
            try { writer(new CountingInput(60000), 0, (b, n) => n - 1); }
            catch (IOException) { rejected = true; }
            Check("MTP short write stops the transfer", rejected);
            var matches = (Func<string, bool>)Delegate.CreateDelegate(typeof(Func<string, bool>),
                typeof(MainForm).GetMethod("IsWalkmanName", BindingFlags.Static | BindingFlags.NonPublic));
            Check("auto-connect recognizes Walkman model names", matches("NW-A306") && matches("SONY WALKMAN") && !matches("Pixel 8"));
        }
        finally { Directory.Delete(root, true); }
    }

    static string UpdateTag(string tag, bool draft = false, bool prerelease = false, string installed = AppInfo.Version)
    {
        string json = "{\"tag_name\":\"" + tag + "\",\"draft\":" + (draft ? "true" : "false")
            + ",\"prerelease\":" + (prerelease ? "true" : "false") + "}";
        using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(json)))
            return UpdateChecker.FindNewerVersion(stream, installed);
    }

    sealed class CountingInput : Stream
    {
        readonly long length;
        long position;
        public int LargestBuffer;
        public CountingInput(long size) { length = size; }
        public override int Read(byte[] buffer, int offset, int count)
        {
            LargestBuffer = Math.Max(LargestBuffer, buffer.Length);
            int n = (int)Math.Min(length - position, count);
            position += n;
            return n;
        }
        public override long Length { get { return length; } }
        public override long Position { get { return position; } set { throw new NotSupportedException(); } }
        public override bool CanRead { get { return true; } }
        public override bool CanWrite { get { return false; } }
        public override bool CanSeek { get { return false; } }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
        public override void SetLength(long size) { throw new NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
    }
}
