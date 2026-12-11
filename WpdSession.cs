// A persistent WPD session: enumerate, read, write, upload and delete objects
// on a connected portable device (MTP).  Built on the interop in WpdInterop.cs.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using M3U8Tool;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace WpdTool
{
    public class WpdEntry
    {
        public string Id;
        public string Name;
        public bool IsFolder;
    }

    public class DeviceInfo
    {
        public string Id;
        public string Name;
        public override string ToString() { return Name; }
    }

    public class WpdSession : IDisposable
    {
        IPortableDevice dev;
        IPortableDeviceContent content;
        IPortableDeviceProperties props;
        IPortableDeviceResources res;
        IPortableDeviceKeyCollection nameCtKeys;

        public string DeviceName = "";
        public string StorageName = "";
        public string StorageId = "";

        static readonly PropKey P_PARENT = new PropKey("EF6B490D-5CD8-437A-AFFC-DA8B60EE4A3C", 3);
        static readonly PropKey P_NAME   = new PropKey("EF6B490D-5CD8-437A-AFFC-DA8B60EE4A3C", 4);
        static readonly PropKey P_FORMAT = new PropKey("EF6B490D-5CD8-437A-AFFC-DA8B60EE4A3C", 6);
        static readonly PropKey P_CT     = new PropKey("EF6B490D-5CD8-437A-AFFC-DA8B60EE4A3C", 7);
        static readonly PropKey P_SIZE   = new PropKey("EF6B490D-5CD8-437A-AFFC-DA8B60EE4A3C", 11);
        static readonly PropKey P_ORIG   = new PropKey("EF6B490D-5CD8-437A-AFFC-DA8B60EE4A3C", 12);
        static readonly PropKey P_CNAME  = new PropKey("204D9F0C-2292-4080-9F42-40664E70F859", 2);
        static readonly PropKey P_CMAJ   = new PropKey("204D9F0C-2292-4080-9F42-40664E70F859", 3);
        static readonly PropKey P_CMIN   = new PropKey("204D9F0C-2292-4080-9F42-40664E70F859", 4);
        static readonly PropKey P_CREV   = new PropKey("204D9F0C-2292-4080-9F42-40664E70F859", 5);
        static readonly PropKey P_RESDEF = new PropKey("E81E79BE-34F0-41BF-B53F-F1A06AE87842", 0);

        static readonly Guid CT_FOLDER     = new Guid("27E2E392-A111-48E0-AB0C-E17705A05F85");
        static readonly Guid CT_FUNCTIONAL = new Guid("99ED0160-17FF-4C44-9D98-1D7A6F941921");
        static readonly Guid CT_FILE       = new Guid("0085E0A6-8D34-45D7-BC5C-447E59C73D48");

        // GetStream's dwMode takes STGM flags, NOT Win32 GENERIC_* access rights.
        // Passing 0x80000000 makes the device answer E_INVALIDARG, which the CLR
        // surfaces as ArgumentException ("值不在预期的范围内").
        const uint STGM_READ = 0x00000000;
        const string DEVICE_OBJECT_ID = "DEVICE";

        public static List<DeviceInfo> FindDevices()
        {
            var list = new List<DeviceInfo>();
            var mgr = (IPortableDeviceManager)new PortableDeviceManager();
            try
            {
                uint n = 0;
                mgr.GetDevices(null, ref n);
                if (n == 0) return list;
                var ids = new string[n];
                mgr.GetDevices(ids, ref n);
                for (uint i = 0; i < n; i++)
                {
                    var sb = new StringBuilder(260);
                    uint len = 260;
                    try { mgr.GetDeviceFriendlyName(ids[i], sb, ref len); } catch { }
                    list.Add(new DeviceInfo { Id = ids[i], Name = sb.ToString() });
                }
            }
            finally { Marshal.ReleaseComObject(mgr); }
            return list;
        }

        /// <summary>Opens the device and selects the storage volume by name (case-sensitive).</summary>
        public void Open(string deviceId, string storageName, string deviceLabel)
        {
            Open(deviceId, storageName, deviceLabel, null);
        }

        public void Open(string deviceId, string storageName, string deviceLabel, Func<List<WpdEntry>, WpdEntry> chooseStorage)
        {
            DeviceName = deviceLabel ?? "";
            dev = (IPortableDevice)new PortableDevice();
            var ci = (IPortableDeviceValues)new PortableDeviceValues();
            PropKey k;
            k = P_CNAME; ci.SetStringValue(ref k, "M3U8 Manager");
            k = P_CMAJ;  ci.SetUnsignedIntegerValue(ref k, 1);
            k = P_CMIN;  ci.SetUnsignedIntegerValue(ref k, 0);
            k = P_CREV;  ci.SetUnsignedIntegerValue(ref k, 0);
            try { dev.Open(deviceId, ci); }
            finally { Marshal.ReleaseComObject(ci); }

            dev.Content(out content);
            content.Properties(out props);
            content.Transfer(out res);

            nameCtKeys = (IPortableDeviceKeyCollection)new PortableDeviceKeyCollection();
            k = P_NAME; nameCtKeys.Add(ref k);
            k = P_CT;   nameCtKeys.Add(ref k);
            k = P_ORIG; nameCtKeys.Add(ref k);

            var root = Children(DEVICE_OBJECT_ID);
            if (root.Count == 0) root = Children("");

            var volumes = root.Where(e => e.IsFolder).ToList();
            if (volumes.Count == 0) throw new IOException("设备上没有找到可用的存储卷。");
            var volume = volumes.FirstOrDefault(e => string.Equals(e.Name, storageName, StringComparison.OrdinalIgnoreCase));
            if (volume == null && volumes.Count == 1) volume = volumes[0];
            if (volume == null && chooseStorage != null) volume = chooseStorage(volumes);
            if (volume == null) throw new IOException("请点击「连接 Walkman」并选择存储卷。");
            StorageId = volume.Id;
            StorageName = volume.Name;
        }

        public List<WpdEntry> Children(string parentId)
        {
            var list = new List<WpdEntry>();
            IEnumPortableDeviceObjectIDs en = null;
            content.EnumObjects(0, parentId, null, out en);
            if (en == null) return list;
            try
            {
                while (true)
                {
                    var ids = new string[32];
                    uint got = 0;
                    en.Next((uint)ids.Length, ids, ref got);
                    if (got == 0) break;
                    for (uint i = 0; i < got; i++)
                    {
                        string name; Guid ct;
                        ReadNameType(ids[i], out name, out ct);
                        list.Add(new WpdEntry
                        {
                            Id = ids[i],
                            Name = name,
                            IsFolder = (ct == CT_FOLDER || ct == CT_FUNCTIONAL)
                        });
                    }
                    if (got < ids.Length) break;
                }
            }
            finally { Marshal.ReleaseComObject(en); }
            return list;
        }

        void ReadNameType(string objectId, out string name, out Guid ct)
        {
            name = null; ct = Guid.Empty;
            IPortableDeviceValues v = null;
            try
            {
                props.GetValues(objectId, nameCtKeys, out v);
                PropKey k = P_NAME;
                try { string s; v.GetStringValue(ref k, out s); name = s; } catch { }
                k = P_CT;
                try { Guid g = Guid.Empty; v.GetGuidValue(ref k, ref g); ct = g; } catch { }
                if (ct != CT_FOLDER && ct != CT_FUNCTIONAL)
                {
                    k = P_ORIG;
                    try { string file; v.GetStringValue(ref k, out file); if (!string.IsNullOrEmpty(file)) name = file; }
                    catch (COMException) { }
                }
            }
            finally { if (v != null) Marshal.ReleaseComObject(v); }
            if (string.IsNullOrEmpty(name)) throw new IOException("无法读取设备中的项目名称，请刷新后重试。");
        }

        public WpdEntry FindChild(string parentId, string name)
        {
            foreach (var e in Children(parentId))
                if (string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase)) return e;
            return null;
        }

        /// <summary>Resolves a "/"-separated path relative to the storage root. "" returns the root.</summary>
        public string ResolveDir(string relPath)
        {
            string cur = StorageId;
            if (string.IsNullOrEmpty(relPath)) return cur;
            foreach (var part in relPath.Split(new char[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var e = FindChild(cur, part);
                if (e == null) return null;
                cur = e.Id;
            }
            return cur;
        }

        public WpdEntry ResolveFile(string relPath)
        {
            if (string.IsNullOrEmpty(relPath)) return null;
            var parts = relPath.Split(new char[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
            string cur = StorageId;
            for (int i = 0; i < parts.Length - 1; i++)
            {
                var d = FindChild(cur, parts[i]);
                if (d == null) return null;
                cur = d.Id;
            }
            return FindChild(cur, parts[parts.Length - 1]);
        }

        static int StreamRead(IStream st, byte[] buffer)
        {
            IntPtr p = Marshal.AllocHGlobal(4);
            try
            {
                Marshal.WriteInt32(p, 0);
                st.Read(buffer, buffer.Length, p);
                return Marshal.ReadInt32(p);
            }
            finally { Marshal.FreeHGlobal(p); }
        }

        public byte[] ReadAllBytes(string objectId)
        {
            IStream st = null;
            PropKey k = P_RESDEF;
            uint bufSize = 0;
            res.GetStream(objectId, ref k, STGM_READ, ref bufSize, out st);
            if (st == null) throw new Exception("无法读取对象流。");
            try
            {
                using (var ms = new MemoryStream())
                {
                    var buf = new byte[64 * 1024];
                    while (true)
                    {
                        int read = StreamRead(st, buf);
                        if (read <= 0) break;
                        ms.Write(buf, 0, read);
                    }
                    return ms.ToArray();
                }
            }
            finally { Marshal.ReleaseComObject(st); }
        }

        public string ReadTextFile(string relPath)
        {
            return PlaylistDoc.Decode(relPath, ReadPlaylistFile(relPath).Bytes);
        }

        public PlaylistSnapshot ReadPlaylistFile(string relPath)
        {
            var e = ResolveFile(relPath);
            if (e == null || e.IsFolder) throw new FileNotFoundException("设备上找不到文件：" + relPath);
            return new PlaylistSnapshot(e.Id, ReadAllBytes(e.Id));
        }

        /// <summary>Reads a Guid-valued property, or Guid.Empty if the device has none.</summary>
        public Guid GetGuidProperty(string objectId, PropKey key)
        {
            IPortableDeviceValues v = null;
            try
            {
                props.GetValues(objectId, null, out v);
                PropKey k = key;
                Guid g = Guid.Empty;
                try { v.GetGuidValue(ref k, ref g); } catch { }
                return g;
            }
            catch { return Guid.Empty; }
            finally { if (v != null) Marshal.ReleaseComObject(v); }
        }

        /// <summary>FindChild that tolerates a transient device-busy error.</summary>
        WpdEntry FindChildSafe(string parentId, string name)
        {
            try { return FindChild(parentId, name); }
            catch { return null; }
        }

        /// <summary>
        /// Per the WPD docs a folder needs PARENT_ID + NAME + CONTENT_TYPE(folder)
        /// + WPD_OBJECT_FORMAT(PROPERTIES_ONLY); some devices also want
        /// WPD_OBJECT_ORIGINAL_FILE_NAME.  Instead of hard-coding the format GUID
        /// it is read back off the parent folder, so it is always the value this
        /// particular device uses.
        ///
        /// Android creates the folder as a normal object transfer carrying the
        /// "association" (folder) format with an empty payload (the properties-only
        /// command answers E_FAIL).  Two quirks have to be handled:
        ///   * right after creating, the device is briefly ERROR_NOT_READY
        ///     (0x80070015) and enumeration fails - so read-backs are retried and
        ///     never allowed to turn a successful creation into a reported failure;
        ///   * the new folder may not show up in the listing for a while, which is
        ///     why null ("created, not listed yet") is a valid result.
        /// Returns the new object id, or null when it was created but is not
        /// listed yet.
        /// </summary>
        public string CreateFolder(string parentId, string name)
        {
            if (parentId == null) throw new Exception("上级文件夹不存在。");
            var existing = FindChildSafe(parentId, name);
            if (existing != null) return existing.Id;

            Guid fmt = GetGuidProperty(parentId, P_FORMAT);

            bool sent = false;
            Exception lastError = null;
            for (int attempt = 0; attempt < 3 && !sent; attempt++)
            {
                try
                {
                    var dv = BuildFolderValues(parentId, name, fmt);
                    IStream st = null; uint buf = 0; string cookie;
                    content.CreateObjectWithPropertiesAndData(dv, out st, ref buf, out cookie);
                    if (st != null)
                    {
                        try { st.Commit(0); } finally { Marshal.ReleaseComObject(st); }
                    }
                    sent = true;
                }
                catch (Exception ex)
                {
                    lastError = ex;
                    // the folder may have been created even though the call errored
                    System.Threading.Thread.Sleep(700);
                    var chk = FindChildSafe(parentId, name);
                    if (chk != null) return chk.Id;
                }
            }
            if (!sent)
                throw new Exception("新建文件夹失败：" + (lastError == null ? "未知错误" : lastError.Message));

            // wait for it to show up; failure here only means "not listed yet"
            for (int i = 0; i < 10; i++)
            {
                System.Threading.Thread.Sleep(300);
                var made = FindChildSafe(parentId, name);
                if (made != null) return made.Id;
            }
            return null;
        }

        IPortableDeviceValues BuildFolderValues(string parentId, string name, Guid fmt)
        {
            var vals = (IPortableDeviceValues)new PortableDeviceValues();
            PropKey k;
            k = P_PARENT; vals.SetStringValue(ref k, parentId);
            k = P_NAME;   vals.SetStringValue(ref k, name);
            k = P_ORIG;   vals.SetStringValue(ref k, name);
            k = P_CT;     Guid g = CT_FOLDER; vals.SetGuidValue(ref k, ref g);
            if (fmt != Guid.Empty) { k = P_FORMAT; vals.SetGuidValue(ref k, ref fmt); }
            return vals;
        }

        public void DeleteObject(string objectId)
        {
            var coll = (IPortableDevicePropVariantCollection)new PortableDevicePropVariantCollection();
            var pv = new PropVariant();
            pv.vt = 31; // VT_LPWSTR
            pv.p = Marshal.StringToCoTaskMemUni(objectId);
            try
            {
                coll.Add(ref pv);
                IPortableDevicePropVariantCollection results = null;
                try
                {
                    int result = content.Delete(0, coll, out results);
                    Marshal.ThrowExceptionForHR(result);
                    if (result != 0) throw new IOException("设备未能删除该文件。");
                }
                finally { if (results != null) Marshal.ReleaseComObject(results); }
            }
            finally
            {
                Marshal.FreeCoTaskMem(pv.p);
                Marshal.ReleaseComObject(coll);
            }
        }

        public bool DeleteChild(string parentId, string name)
        {
            var e = FindChild(parentId, name);
            if (e == null) return false;
            DeleteObject(e.Id);
            return true;
        }

        public void RenameFile(string parentId, string from, string to)
        {
            if (FindChild(parentId, to) != null) throw new IOException("设备上已有同名文件：" + to);
            var entry = FindChild(parentId, from);
            if (entry == null) throw new FileNotFoundException("找不到原歌单：" + from);
            var values = (IPortableDeviceValues)new PortableDeviceValues();
            IPortableDeviceValues results = null;
            try
            {
                // Change the filename on the existing object, keeping its contents and ID.
                PropKey key = P_ORIG;
                values.SetStringValue(ref key, to);
                props.SetValues(entry.Id, values, out results);
                int hr = 0;
                results.GetErrorValue(ref key, ref hr);
                Marshal.ThrowExceptionForHR(hr);
            }
            finally
            {
                if (results != null) Marshal.ReleaseComObject(results);
                Marshal.ReleaseComObject(values);
            }
        }

        public void Upload(string localPath, string parentId, string remoteName)
        {
            if (parentId == null) throw new IOException("目标文件夹不存在。");
            using (var source = File.OpenRead(localPath))
            {
                var existing = FindChild(parentId, remoteName);
                if (existing == null) { CreateFile(source, parentId, remoteName); return; }
                if (existing.IsFolder) throw Transfer.NameConflict(remoteName);
                IStream remote = null;
                PropKey key = P_RESDEF;
                uint bufferSize = 0;
                try
                {
                    res.GetStream(existing.Id, ref key, STGM_READ, ref bufferSize, out remote);
                    if (remote == null) throw new IOException("无法核对设备上的文件：" + remoteName);
                    if (!Transfer.SameContents(source, buffer => StreamRead(remote, buffer)))
                        throw Transfer.NameConflict(remoteName);
                }
                finally { if (remote != null) Marshal.ReleaseComObject(remote); }
            }
        }

        /// <summary>
        /// Creates/replaces a file in parentId straight from memory.  Used for the
        /// playlists so nothing ever has to touch the TEMP directory.
        /// </summary>
        public void UploadBytes(byte[] bytes, string parentId, string remoteName, bool replaceExisting = true)
        {
            if (parentId == null) throw new Exception("目标文件夹不存在。");
            var existing = Children(parentId).FirstOrDefault(entry =>
                string.Equals(entry.Name, remoteName, StringComparison.OrdinalIgnoreCase));
            if (existing == null)
            {
                CreateFile(bytes, parentId, remoteName);
                return;
            }
            if (!replaceExisting || existing.IsFolder)
                throw new IOException("设备上已有同名文件或文件夹：" + remoteName);

            // A disconnect after deleting the original must still leave a complete
            // copy on the device. Verify the backup before touching the original.
            byte[] previous = ReadAllBytes(existing.Id);
            string backupName = "Walkman-backup-" + Guid.NewGuid().ToString("N") + ".bak";
            CreateFile(previous, parentId, backupName);
            WpdEntry backup = WaitForVerifiedFile(parentId, backupName, previous);
            if (backup == null)
                throw new IOException("无法验证设备上的备份，原文件未替换：" + existing.Name);

            try
            {
                DeleteObject(existing.Id);
                CreateFile(bytes, parentId, remoteName);
                if (WaitForVerifiedFile(parentId, remoteName, bytes) == null)
                    throw new IOException("未能核对设备上新写入的文件。");
            }
            catch (Exception ex)
            {
                try
                {
                    if (FindChild(parentId, existing.Name) == null && FindChild(parentId, remoteName) == null)
                        CreateFile(previous, parentId, existing.Name);
                }
                catch (Exception recoveryError) { System.Diagnostics.Trace.TraceWarning(recoveryError.ToString()); }
                throw new IOException("替换文件失败：" + remoteName + "。旧文件备份已保留在同一文件夹："
                    + backupName + "\r\n" + ex.Message, ex);
            }

            try { DeleteObject(backup.Id); }
            catch (Exception ex) { System.Diagnostics.Trace.TraceWarning(ex.ToString()); }
        }

        WpdEntry WaitForVerifiedFile(string parentId, string name, byte[] expected)
        {
            for (int attempt = 0; attempt < 10; attempt++)
            {
                if (attempt > 0) System.Threading.Thread.Sleep(300);
                var entry = FindChildSafe(parentId, name);
                if (entry == null || entry.IsFolder) continue;

                try { if (expected.SequenceEqual(ReadAllBytes(entry.Id))) return entry; }
                catch (COMException) { }
            }
            return null;
        }

        void CreateFile(byte[] bytes, string parentId, string remoteName)
        {
            using (var source = new MemoryStream(bytes, false)) CreateFile(source, parentId, remoteName);
        }

        void CreateFile(Stream source, string parentId, string remoteName)
        {
            var vals = (IPortableDeviceValues)new PortableDeviceValues();
            IStream st = null;
            IntPtr written = IntPtr.Zero;
            try
            {
                PropKey k;
                k = P_PARENT; vals.SetStringValue(ref k, parentId);
                k = P_NAME;   vals.SetStringValue(ref k, remoteName);
                k = P_ORIG;   vals.SetStringValue(ref k, remoteName);
                k = P_CT;     Guid g = CT_FILE; vals.SetGuidValue(ref k, ref g);
                k = P_SIZE;   vals.SetUnsignedLargeIntegerValue(ref k, (ulong)source.Length);

                uint bufSize = 0; string cookie;
                content.CreateObjectWithPropertiesAndData(vals, out st, ref bufSize, out cookie);
                if (st == null) throw new IOException("设备拒绝创建文件：" + remoteName);

                written = Marshal.AllocHGlobal(sizeof(int));
                WriteStream(source, bufSize, (chunk, n) =>
                {
                    Marshal.WriteInt32(written, 0);
                    st.Write(chunk, n, written);
                    return Marshal.ReadInt32(written);
                });
                st.Commit(0);
            }
            catch
            {
                if (st != null) { try { st.Revert(); } catch (COMException) { } }
                throw;
            }
            finally
            {
                if (written != IntPtr.Zero) Marshal.FreeHGlobal(written);
                if (st != null) Marshal.ReleaseComObject(st);
                Marshal.ReleaseComObject(vals);
            }
        }

        internal static void WriteStream(Stream source, uint optimalSize, Func<byte[], int, int> write)
        {
            const uint limit = 256 * 1024;
            var buffer = new byte[optimalSize == 0 ? limit : Math.Min(optimalSize, limit)];
            long expected = source.Length - source.Position;
            long total = 0;
            int count;
            while ((count = source.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (write(buffer, count) != count) throw new IOException("设备未能写入完整文件。");
                total += count;
            }
            if (total != expected) throw new IOException("传输期间源文件大小发生变化。");
        }

        public void Dispose()
        {
            try { if (dev != null) dev.Close(); } catch { }
            if (nameCtKeys != null) { try { Marshal.ReleaseComObject(nameCtKeys); } catch { } nameCtKeys = null; }
            if (res != null) { try { Marshal.ReleaseComObject(res); } catch { } res = null; }
            if (props != null) { try { Marshal.ReleaseComObject(props); } catch { } props = null; }
            if (content != null) { try { Marshal.ReleaseComObject(content); } catch { } content = null; }
            if (dev != null) { try { Marshal.ReleaseComObject(dev); } catch { } dev = null; }
        }
    }
}
