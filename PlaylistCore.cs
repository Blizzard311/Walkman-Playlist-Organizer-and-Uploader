// Playlist model + storage backends.  The backend root is the "Music" folder,
// because that is what the .m3u8 entry paths are relative to.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using WpdTool;

namespace M3U8Tool
{
    public class DirEntry
    {
        public string Name;
        public bool IsFolder;
    }

    public sealed class PlaylistSnapshot
    {
        public readonly string FileId;
        public readonly byte[] Bytes;

        public PlaylistSnapshot(string fileId, byte[] bytes)
        {
            FileId = fileId;
            Bytes = bytes;
        }

        public bool Matches(PlaylistSnapshot other)
        {
            return other != null && FileId == other.FileId && Bytes.SequenceEqual(other.Bytes);
        }
    }

    public interface IBackend : IDisposable
    {
        string Label { get; }
        List<DirEntry> List(string relDir);          // relDir "" = the Music folder
        bool FileExists(string relPath);
        string ReadText(string relPath);
        PlaylistSnapshot ReadPlaylist(string relPath);
        void CreateText(string relPath, string text); // fail if the destination already exists
        void WriteText(string relPath, string text); // create or replace
        void Upload(string localFile, string relDir, string remoteName);
        void RenameFile(string from, string to);
        void DeleteFile(string relPath);
        void CreateDirectory(string relDir);          // no-op if it already exists
        List<string> ListFiles(string relDir);        // names only, for name-alignment checks
        bool IsRemote { get; }
    }

    // ---------------------------------------------------------------- local FS
    public class FsBackend : IBackend
    {
        readonly string root;
        public FsBackend(string root) { this.root = Path.GetFullPath(root); }

        public string Label { get { return root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + "   (本地文件夹)"; } }
        public bool IsRemote { get { return false; } }

        string Full(string rel)
        {
            if (string.IsNullOrEmpty(rel)) return root;
            return Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar));
        }

        internal bool IsSamePath(string rel, string path)
        {
            var comparison = Environment.OSVersion.Platform == PlatformID.Win32NT
                ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return string.Equals(Path.GetFullPath(Full(rel)), Path.GetFullPath(path), comparison);
        }

        public List<DirEntry> List(string relDir)
        {
            var outp = new List<DirEntry>();
            var di = new DirectoryInfo(Full(relDir));
            foreach (var d in di.GetDirectories()) outp.Add(new DirEntry { Name = d.Name, IsFolder = true });
            foreach (var f in di.GetFiles()) outp.Add(new DirEntry { Name = f.Name, IsFolder = false });
            return outp;
        }

        public bool FileExists(string rel) { return File.Exists(Full(rel)); }
        public string ReadText(string rel) { return PlaylistDoc.Decode(rel, ReadPlaylist(rel).Bytes, FileExists, null); }

        [StructLayout(LayoutKind.Sequential)]
        struct FileInformation
        {
            public uint Attributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
            public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle file, out FileInformation info);

        public PlaylistSnapshot ReadPlaylist(string rel)
        {
            string path = Full(rel);
            using (var input = File.OpenRead(path))
            using (var bytes = new MemoryStream())
            {
                FileInformation info;
                string id = File.GetCreationTimeUtc(path).Ticks.ToString();
                if (Environment.OSVersion.Platform == PlatformID.Win32NT && GetFileInformationByHandle(input.SafeFileHandle, out info))
                    id = string.Format("{0}:{1}:{2}:{3}:{4}", info.Volume, info.IndexHigh, info.IndexLow,
                        info.Created.dwHighDateTime, info.Created.dwLowDateTime);
                input.CopyTo(bytes);
                return new PlaylistSnapshot(id, bytes.ToArray());
            }
        }

        public void CreateText(string rel, string text) { SaveText(Full(rel), text, false); }
        public void WriteText(string rel, string text) { SaveText(Full(rel), text, true); }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool MoveFileEx(string source, string destination, uint flags);

        internal static void SaveText(string path, string text, bool replace)
        {
            string dir = Path.GetDirectoryName(path);
            Directory.CreateDirectory(dir);
            string temp = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    using (var writer = new StreamWriter(stream, new UTF8Encoding(true, true)))
                    {
                        writer.Write(text);
                        writer.Flush();
                        stream.Flush(true);
                    }
                }
                if (!replace || !File.Exists(path)) File.Move(temp, path);
                else if (Environment.OSVersion.Platform == PlatformID.Win32NT)
                {
                    // A same-volume rename also works on removable FAT/exFAT media.
                    const uint ReplaceExistingAndWriteThrough = 0x1 | 0x8;
                    if (!MoveFileEx(temp, path, ReplaceExistingAndWriteThrough))
                        throw new IOException("无法替换歌单：" + path,
                            new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));
                }
                else File.Replace(temp, path, null);
            }
            finally { File.Delete(temp); }
        }

        public void Upload(string localFile, string relDir, string remoteName)
        {
            string dir = Full(relDir);
            Directory.CreateDirectory(dir);
            string dest = Path.Combine(dir, remoteName);
            using (var source = File.OpenRead(localFile))
            {
                if (!File.Exists(dest))
                {
                    string temp = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".tmp");
                    try
                    {
                        using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                            source.CopyTo(output);
                        try { File.Move(temp, dest); return; }
                        catch (IOException) { if (!File.Exists(dest)) throw; }
                        source.Position = 0;
                    }
                    finally { File.Delete(temp); }
                }
                using (var prior = File.OpenRead(dest))
                    if (prior.Length != source.Length ||
                        !Transfer.SameContents(source, buffer => prior.Read(buffer, 0, buffer.Length)))
                        throw Transfer.NameConflict(remoteName);
            }
        }

        public void RenameFile(string from, string to) { File.Move(Full(from), Full(to)); }

        public void DeleteFile(string rel) { if (File.Exists(Full(rel))) File.Delete(Full(rel)); }

        public void CreateDirectory(string relDir)
        {
            if (string.IsNullOrEmpty(relDir)) return;
            Directory.CreateDirectory(Full(relDir));
        }

        public List<string> ListFiles(string relDir)
        {
            var outp = new List<string>();
            var di = new DirectoryInfo(Full(relDir));
            if (!di.Exists) return outp;
            foreach (var f in di.GetFiles()) outp.Add(f.Name);
            return outp;
        }

        public void Dispose() { }
    }

    internal static class Transfer
    {
        internal static IOException NameConflict(string name)
        {
            return new IOException("目标已有同名但内容不同的文件：" + name + "。请改名或选择其他文件夹。");
        }

        internal static bool SameContents(Stream source, Func<byte[], int> readOther)
        {
            var left = new byte[64 * 1024];
            var right = new byte[left.Length];
            int count;
            while ((count = readOther(right)) > 0)
            {
                int offset = 0;
                while (offset < count)
                {
                    int n = source.Read(left, offset, count - offset);
                    if (n == 0) return false;
                    offset += n;
                }
                for (int i = 0; i < count; i++)
                    if (left[i] != right[i]) return false;
            }
            return source.ReadByte() == -1;
        }
    }

    // ------------------------------------------------------------------- MTP
    public class WpdBackend : IBackend
    {
        readonly WpdSession s;
        readonly string basePath;
        readonly string baseId;

        public WpdBackend(WpdSession session, string basePath)
        {
            this.s = session;
            this.basePath = string.IsNullOrEmpty(basePath) ? "Music" : basePath;
            baseId = s.ResolveDir(this.basePath);
            if (baseId == null) throw new Exception("设备上找不到 " + this.basePath + " 文件夹。");
        }

        public string Label { get { return s.DeviceName + " / " + s.StorageName + " / " + basePath + "   (MTP)"; } }
        public bool IsRemote { get { return true; } }

        string DirId(string relDir)
        {
            if (string.IsNullOrEmpty(relDir)) return baseId;
            string cur = baseId;
            foreach (var part in relDir.Split(new char[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var e = s.FindChild(cur, part);
                if (e == null) return null;
                cur = e.Id;
            }
            return cur;
        }

        string ParentOf(string relPath)
        {
            var parts = relPath.Split(new char[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length <= 1) return "";
            return string.Join("/", parts, 0, parts.Length - 1);
        }

        string NameOf(string relPath)
        {
            var parts = relPath.Split(new char[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
            return parts[parts.Length - 1];
        }

        public List<DirEntry> List(string relDir)
        {
            var outp = new List<DirEntry>();
            string id = DirId(relDir);
            if (id == null) throw new DirectoryNotFoundException("设备上找不到文件夹：" + relDir);
            foreach (var e in s.Children(id)) outp.Add(new DirEntry { Name = e.Name, IsFolder = e.IsFolder });
            return outp;
        }

        public bool FileExists(string relPath) { return s.ResolveFile(basePath + "/" + relPath.Replace('\\', '/')) != null; }
        public PlaylistSnapshot ReadPlaylist(string relPath)
        {
            return s.ReadPlaylistFile(basePath + "/" + relPath.Replace('\\', '/'));
        }

        public string ReadText(string relPath) { return PlaylistDoc.Decode(relPath, ReadPlaylist(relPath).Bytes, FileExists, null); }

        public void CreateText(string relPath, string text) { WriteText(relPath, text, false); }

        public void WriteText(string relPath, string text) { WriteText(relPath, text, true); }

        void WriteText(string relPath, string text, bool replaceExisting)
        {
            // Straight from memory - no TEMP file, so nothing can fail on ACLs
            // or leave litter behind (that was the "访问被拒绝" on save).
            string dir = DirId(ParentOf(relPath));
            if (dir == null) throw new Exception("目标文件夹不存在：" + ParentOf(relPath));
            byte[] bytes = PlaylistDoc.Encode(text);
            s.UploadBytes(bytes, dir, NameOf(relPath), replaceExisting);
        }

        public void Upload(string localFile, string relDir, string remoteName)
        {
            string dir = DirId(relDir);
            if (dir == null) throw new Exception("目标文件夹不存在：" + relDir);
            s.Upload(localFile, dir, remoteName);
        }

        public void RenameFile(string from, string to)
        {
            s.RenameFile(DirId(ParentOf(from)), NameOf(from), NameOf(to));
        }

        public void DeleteFile(string relPath)
        {
            var e = s.ResolveFile(basePath + "/" + relPath.Replace('\\', '/'));
            if (e != null) s.DeleteObject(e.Id);
        }

        /// <summary>
        /// Creates every missing level of relDir under the Music folder.  The
        /// device may not list a brand-new folder on the next enumeration, so a
        /// null id from CreateFolder is treated as "created, not listed yet":
        /// fine for the last level, and for an intermediate one we fall back to
        /// re-resolving the path.
        /// </summary>
        public void CreateDirectory(string relDir)
        {
            var parts = relDir.Split(new char[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
            string cur = baseId;
            for (int i = 0; i < parts.Length; i++)
            {
                var existing = s.FindChild(cur, parts[i]);
                if (existing != null) { cur = existing.Id; continue; }

                string made = s.CreateFolder(cur, parts[i]);
                if (made != null) { cur = made; continue; }

                if (i == parts.Length - 1) return;   // created, just not listed yet

                // an intermediate level we cannot descend into yet
                var again = s.FindChild(cur, parts[i]);
                if (again != null) { cur = again.Id; continue; }
                throw new Exception("文件夹已创建，但设备未能及时刷新目录。\r\n"
                    + "请点一下「刷新」再试，或重新连接设备。");
            }
        }

        public List<string> ListFiles(string relDir)
        {
            var outp = new List<string>();
            string id = DirId(relDir);
            if (id == null) return outp;
            foreach (var e in s.Children(id)) if (!e.IsFolder) outp.Add(e.Name);
            return outp;
        }

        public void Dispose() { s.Dispose(); }
    }

    // ------------------------------------------------------------- playlist
    public class TrackItem
    {
        public List<string> Pre = new List<string>();   // raw lines before the path (e.g. #EXTINF)
        public string Path = "";
        public int ExistsState = 0;                     // 0 = unknown, 1 = present, 2 = missing

        public string FileName
        {
            get
            {
                var p = Path.Split(new char[] { '\\', '/' });
                return p[p.Length - 1];
            }
        }
    }

    public class PlaylistDoc
    {
        public string Name = "";
        public List<string> Header = new List<string>();
        public List<TrackItem> Items = new List<TrackItem>();
        public List<string> Trailer = new List<string>();

        internal int AddMissingTracks(IEnumerable<TrackItem> tracks)
        {
            var paths = new HashSet<string>(Items.Select(item => Rules.PathKey(item.Path)), StringComparer.OrdinalIgnoreCase);
            int before = Items.Count;
            Items.AddRange(tracks.Where(item => paths.Add(Rules.PathKey(item.Path))));
            return Items.Count - before;
        }

        public static string Decode(string name, byte[] bytes)
        {
            return Decode(name, bytes, null, null);
        }

        public static byte[] Encode(string text)
        {
            var encoding = new UTF8Encoding(true, true);
            return encoding.GetPreamble().Concat(encoding.GetBytes(text)).ToArray();
        }

        public static string Decode(string name, byte[] bytes, Func<string, bool> fileExists, Func<string, string, bool> chooseGbk)
        {
            var utf8 = new UTF8Encoding(true, true);
            Encoding[] encodings = {
                new UTF32Encoding(false, true, true), new UTF32Encoding(true, true, true),
                utf8, new UnicodeEncoding(false, true, true), new UnicodeEncoding(true, true, true)
            };
            foreach (var encoding in encodings)
            {
                var bom = encoding.GetPreamble();
                if (bytes.Take(bom.Length).SequenceEqual(bom))
                    return encoding.GetString(bytes, bom.Length, bytes.Length - bom.Length);
            }
            bool legacy = name.EndsWith(".m3u", StringComparison.OrdinalIgnoreCase);
            string unicode;
            try { unicode = utf8.GetString(bytes); }
            catch (DecoderFallbackException)
            {
                if (legacy) return StrictGbk().GetString(bytes);
                throw new InvalidDataException("歌单含有无效的 UTF-8 文本，请确认编码：" + name);
            }
            if (!legacy || bytes.All(value => value < 128)) return unicode;

            string gbk;
            try { gbk = StrictGbk().GetString(bytes); }
            catch (DecoderFallbackException) { return unicode; }
            if (gbk == unicode) return unicode;
            // A BOM-less M3U can be valid in both encodings. Only distinct paths
            // that actually exist can distinguish them without asking the user.
            var utfPaths = TrackPaths(name, unicode);
            var gbkPaths = TrackPaths(name, gbk);
            if (fileExists != null)
            {
                bool utfMatch = utfPaths.Except(gbkPaths, StringComparer.OrdinalIgnoreCase).Any(fileExists);
                bool gbkMatch = gbkPaths.Except(utfPaths, StringComparer.OrdinalIgnoreCase).Any(fileExists);
                if (utfMatch != gbkMatch) return gbkMatch ? gbk : unicode;
            }
            if (chooseGbk == null) throw new InvalidDataException("无法确定歌单使用 UTF-8 还是 GBK，请在工具中打开并选择编码。");
            var lineSeparator = new[] { '\n' };
            var samples = unicode.Split(lineSeparator).Zip(gbk.Split(lineSeparator), (u, g) => new { Utf = u, Gbk = g })
                .First(pair => pair.Utf != pair.Gbk);
            var carriageReturn = new[] { '\r' };
            return chooseGbk(samples.Utf.TrimEnd(carriageReturn), samples.Gbk.TrimEnd(carriageReturn)) ? gbk : unicode;
        }

        static Encoding StrictGbk()
        {
            return Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        }

        static IEnumerable<string> TrackPaths(string name, string text)
        {
            return Parse(name, text).Items.Select(item => Rules.PathKey(item.Path))
                .Where(path => !Path.IsPathRooted(path) && path.IndexOf(':') < 0 && !path.Split(new[] { '/' }).Contains(".."));
        }

        public static PlaylistDoc Parse(string name, string text)
        {
            return Parse(name, text, null);
        }

        public static PlaylistDoc Parse(string name, string text, Func<string, bool> fileExists)
        {
            var doc = new PlaylistDoc { Name = name };
            var pending = new List<string>();
            // The header is only the leading directives (#EXTM3U and friends).
            // The moment a #EXTINF *or the first track path* shows up, every later
            // '#' line belongs to a track - otherwise a comment sitting after the
            // tracks would be hoisted back up into the header on save.
            bool headerDone = false;

            foreach (var raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split(new[] { '\n' }))
            {
                string line = raw.TrimEnd((char[])null);
                if (line.Length == 0) continue;

                bool hashLine = line.StartsWith("#", StringComparison.Ordinal);
                bool legacyTrack = hashLine && Rules.IsAudioLike(line) && line.IndexOf(':') < 0
                    && ((pending.Count > 0 && pending[pending.Count - 1] == Rules.ExtInfFor(line.Split(new[] { '\\', '/' }).Last()))
                        || (fileExists != null && fileExists(line)));
                if (hashLine && !legacyTrack)
                {
                    if (!headerDone && !line.StartsWith("#EXTINF", StringComparison.OrdinalIgnoreCase))
                    {
                        doc.Header.Add(line);
                        continue;
                    }
                    headerDone = true;
                    pending.Add(line);
                    continue;
                }

                headerDone = true;
                // ".\\" disambiguates a path beginning with '#' from a directive.
                if (line.StartsWith(@".\#", StringComparison.Ordinal) || line.StartsWith("./#", StringComparison.Ordinal))
                    line = line.Substring(2);
                var it = new TrackItem { Path = line };
                it.Pre.AddRange(pending);
                pending.Clear();
                doc.Items.Add(it);
            }

            doc.Trailer.AddRange(pending);
            if (doc.Header.Count == 0) doc.Header.Add("#EXTM3U");
            return doc;
        }

        public string Serialize()
        {
            var sb = new StringBuilder();
            foreach (var h in Header) sb.Append(h).Append("\r\n");
            foreach (var it in Items)
            {
                foreach (var p in it.Pre) sb.Append(p).Append("\r\n");
                if (it.Path.StartsWith("#", StringComparison.Ordinal)) sb.Append(@".\");
                sb.Append(it.Path).Append("\r\n");
            }
            foreach (var t in Trailer) sb.Append(t).Append("\r\n");
            return sb.ToString();
        }
    }

    public static class Rules
    {
        public static readonly HashSet<string> AudioExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".flac",".mp3",".wav",".m4a",".ape",".aac",".wma",".dsf",".dff",".aif",".aiff",".m4b",".alac",".mp4",".mka"
        };

        internal static string AudioFileFilter
        {
            get { return "音频文件|" + string.Join(";", AudioExt.Select(ext => "*" + ext)) + "|所有文件|*.*"; }
        }

        public static readonly HashSet<string> NotPlayableExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".ogg",".oga",".opus",".spx"
        };

        /// <summary>Side-car files that must share the audio file's base name.</summary>
        public static readonly HashSet<string> CompanionExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".lrc",".txt",".jpg",".jpeg",".png",".bmp"
        };

        public static string Ext(string name)
        {
            int i = name.LastIndexOf('.');
            return i < 0 ? "" : name.Substring(i);
        }

        public static bool IsAudio(string name) { return AudioExt.Contains(Ext(name)); }

        /// <summary>
        /// Anything that is an audio *file* even if the Walkman cannot play it
        /// (.ogg/.opus).  Used where we only care about "this is the same song in
        /// another format" - notably the base-name alignment when replacing an
        /// unplayable .ogg with a .flac of the same track.
        /// </summary>
        public static bool IsAudioLike(string name)
        {
            string e = Ext(name);
            return AudioExt.Contains(e) || NotPlayableExt.Contains(e);
        }

        // Strip current-directory components but preserve rooted and parent-relative paths.
        public static string PathKey(string path)
        {
            string normalized = path.Replace('\\', '/');
            return (normalized.StartsWith("/", StringComparison.Ordinal) ? "/" : "")
                + string.Join("/", normalized.Split(new[] { '/' }).Where(part => part.Length > 0 && part != "."));
        }

        /// <summary>
        /// The Walkman sorts case-insensitively but still by Unicode code point,
        /// comparing path components left to right.  Verified against the device.
        /// </summary>
        public static int ComparePath(string a, string b)
        {
            var pa = a.Split(new char[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
            var pb = b.Split(new char[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
            int n = Math.Min(pa.Length, pb.Length);
            for (int i = 0; i < n; i++)
            {
                int c = string.Compare(pa[i], pb[i], StringComparison.OrdinalIgnoreCase);
                if (c != 0) return c;
                c = string.CompareOrdinal(pa[i], pb[i]);
                if (c != 0) return c;
            }
            return pa.Length.CompareTo(pb.Length);
        }

        public class PathComparer : IComparer<TrackItem>
        {
            public int Compare(TrackItem x, TrackItem y) { return ComparePath(x.Path, y.Path); }
        }

        /// <summary>Strips decrypt-tool/copy suffixes so two spellings of the same song match.</summary>
        public static string NormalizeBase(string fileNameWithoutExt)
        {
            string s = fileNameWithoutExt ?? "";
            s = Regex.Replace(s, @"_(kgg|kgm|kgma|krc|kgmflac)-dec$", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\s*\(\d+\)\s*$", "");
            return s.Trim().ToLowerInvariant();
        }

        public static string ExtInfFor(string fileName)
        {
            string b = fileName;
            int i = b.LastIndexOf('.');
            if (i > 0) b = b.Substring(0, i);
            return "#EXTINF:-1," + b;
        }
    }
}
