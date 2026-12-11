using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace M3U8Tool
{
    sealed class UploadFolderHistory
    {
        const string SourceKey = "windows-source";
        readonly string folder;

        internal UploadFolderHistory(string localAppData)
        {
            if (!string.IsNullOrEmpty(localAppData))
                folder = Path.Combine(localAppData, "WalkmanPlaylistTool", "UploadFolders");
        }

        internal string Read(string key)
        {
            if (folder == null || key == null) return null;
            try
            {
                string path = FilePath(key);
                // An empty saved path means the Music folder itself.
                return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : null;
            }
            catch (Exception ex) { Program.LogErr(ex); return null; }
        }

        internal void Remember(string key, string target)
        {
            if (folder == null || key == null) return;
            try { FsBackend.SaveText(FilePath(key), target, true); }
            catch (Exception ex) { Program.LogErr(ex); }
        }

        internal string ReadSourceDirectory()
        {
            string source = Read(SourceKey);
            return Directory.Exists(source) ? source : null;
        }

        internal void RememberSourceDirectory(string source)
        {
            if (!string.IsNullOrEmpty(source)) Remember(SourceKey, source);
        }

        string FilePath(string key)
        {
            using (var sha = SHA256.Create())
            {
                var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(key.ToUpperInvariant()));
                return Path.Combine(folder, BitConverter.ToString(hash) + ".txt");
            }
        }
    }
}
