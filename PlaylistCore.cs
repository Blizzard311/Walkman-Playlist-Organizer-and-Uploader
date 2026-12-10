// Playlist model + storage backends.  The backend root is the "Music" folder,
// because that is what the .m3u8 entry paths are relative to.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using WpdTool;

namespace M3U8Tool
{
    public class DirEntry
    {
        public string Name;
        public bool IsFolder;
    }

    public interface IBackend : IDisposable
    {
        string Label { get; }
        List<DirEntry> List(string relDir);          // relDir "" = the Music folder
        bool FileExists(string relPath);
        string ReadText(string relPath);
        void CreateText(string relPath, string text); // fail if the destination already exists
        void WriteText(string relPath, string text); // create or replace
        void Upload(string localFile, string relDir, string remoteName);
        void DeleteFile(string relPath);
        void CreateDirectory(string relDir);          // no-op if it already exists
        List<string> ListFiles(string relDir);        // names only, for name-alignment checks
        bool IsRemote { get; }
    }

    // ---------------------------------------------------------------- local FS
    public class FsBackend : IBackend
    {
        readonly string root;
        public FsBackend(string root) { this.root = root; }

        public string Label { get { return root + "   (本地文件夹)"; } }
        public bool IsRemote { get { return false; } }

        string Full(string rel)
        {
            if (string.IsNullOrEmpty(rel)) return root;
            return Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar));
        }

        public List<DirEntry> List(string relDir)
        {
            var outp = new List<DirEntry>();
            var di = new DirectoryInfo(Full(relDir));
            if (!di.Exists) return outp;
            foreach (var d in di.GetDirectories()) outp.Add(new DirEntry { Name = d.Name, IsFolder = true });
            foreach (var f in di.GetFiles()) outp.Add(new DirEntry { Name = f.Name, IsFolder = false });
            return outp;
        }

        public bool FileExists(string rel) { return File.Exists(Full(rel)); }
        public string ReadText(string rel) { return File.ReadAllText(Full(rel), Encoding.UTF8); }

        public void CreateText(string rel, string text)
        {
            string path = Full(rel);
            string temp = Path.Combine(Path.GetDirectoryName(path), Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllText(temp, text, new UTF8Encoding(true));
                File.Move(temp, path);
            }
            finally { File.Delete(temp); }
        }

        public void WriteText(string rel, string text)
        {
            string p = Full(rel);
            Directory.CreateDirectory(Path.GetDirectoryName(p));
            File.WriteAllText(p, text, new UTF8Encoding(true));
        }

        public void Upload(string localFile, string relDir, string remoteName)
        {
            string dir = Full(relDir);
            Directory.CreateDirectory(dir);
            File.Copy(localFile, Path.Combine(dir, remoteName), true);
        }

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
            if (id == null) return outp;
            foreach (var e in s.Children(id)) outp.Add(new DirEntry { Name = e.Name, IsFolder = e.IsFolder });
            return outp;
        }

        public bool FileExists(string relPath) { return s.ResolveFile(basePath + "/" + relPath.Replace('\\', '/')) != null; }
        public string ReadText(string relPath) { return s.ReadTextFile(basePath + "/" + relPath.Replace('\\', '/')); }

        public void CreateText(string relPath, string text) { WriteText(relPath, text, false); }

        public void WriteText(string relPath, string text) { WriteText(relPath, text, true); }

        void WriteText(string relPath, string text, bool replaceExisting)
        {
            // Straight from memory - no TEMP file, so nothing can fail on ACLs
            // or leave litter behind (that was the "访问被拒绝" on save).
            string dir = DirId(ParentOf(relPath));
            if (dir == null) throw new Exception("目标文件夹不存在：" + ParentOf(relPath));
            byte[] bytes = new UTF8Encoding(true).GetBytes(text);
            s.UploadBytes(bytes, dir, NameOf(relPath), replaceExisting);
        }

        public void Upload(string localFile, string relDir, string remoteName)
        {
            string dir = DirId(relDir);
            if (dir == null) throw new Exception("目标文件夹不存在：" + relDir);
            s.Upload(localFile, dir, remoteName);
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

        public static PlaylistDoc Parse(string name, string text)
        {
            var doc = new PlaylistDoc { Name = name };
            var pending = new List<string>();
            // The header is only the leading directives (#EXTM3U and friends).
            // The moment a #EXTINF *or the first track path* shows up, every later
            // '#' line belongs to a track - otherwise a comment sitting after the
            // tracks would be hoisted back up into the header on save.
            bool headerDone = false;

            foreach (var raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                string line = raw.TrimEnd();
                if (line.Length == 0) continue;

                if (line.StartsWith("#"))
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
