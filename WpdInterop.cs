// WPD (Windows Portable Devices) interop for the M3U8 playlist manager.
// Interface GUIDs and vtable slot order were read out of the registered
// PortableDeviceApi type library, so the order below is exact - changing it
// will corrupt the vtable and crash.
using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace WpdTool
{
    [StructLayout(LayoutKind.Sequential)]
    public struct PropKey
    {
        public Guid fmtid;
        public uint pid;
        public PropKey(string g, uint p) { fmtid = new Guid(g); pid = p; }
    }

    // minimal PROPVARIANT - only VT_LPWSTR is ever used here
    [StructLayout(LayoutKind.Explicit)]
    public struct PropVariant
    {
        [StructLayout(LayoutKind.Sequential)]
        struct CountedPointer
        {
            public uint Count;
            public IntPtr Pointer;
        }

        [FieldOffset(0)] public ushort vt;
        [FieldOffset(2)] public ushort r1;
        [FieldOffset(4)] public ushort r2;
        [FieldOffset(6)] public ushort r3;
        [FieldOffset(8)] public IntPtr p;
        // Reserve the full native union size on both x86 and x64.
        [FieldOffset(8)] CountedPointer storage;
    }

    // ---- coclasses ----
    [ComImport, Guid("0AF10CEC-2ECD-4B92-9581-34F6AE0637F3")] public class PortableDeviceManager { }
    [ComImport, Guid("728A21C5-3D9E-48D7-9810-864848F0F404")] public class PortableDevice { }
    [ComImport, Guid("0C15D503-D017-47CE-9016-7B3F978721CC")] public class PortableDeviceValues { }
    [ComImport, Guid("08A99E2F-6D6D-4B80-AF5A-BAF2BCBE4CB9")] public class PortableDevicePropVariantCollection { }
    [ComImport, Guid("DE2D022D-2480-43BE-97F0-D1FA2CF98F4F")] public class PortableDeviceKeyCollection { }

    [ComImport, Guid("A1567595-4C2F-4574-A6FA-ECEF917B9A40"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IPortableDeviceManager
    {
        void GetDevices([In, Out, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr, SizeParamIndex = 1)] string[] pPnPDeviceIDs, ref uint pcPnPDeviceIDs);
        void RefreshDeviceList();
        void GetDeviceFriendlyName([MarshalAs(UnmanagedType.LPWStr)] string id, [MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder name, ref uint pcch);
        void GetDeviceDescription([MarshalAs(UnmanagedType.LPWStr)] string id, [MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder d, ref uint pcch);
        void GetDeviceManufacturer([MarshalAs(UnmanagedType.LPWStr)] string id, [MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder m, ref uint pcch);
        void GetDeviceProperty([MarshalAs(UnmanagedType.LPWStr)] string id, [MarshalAs(UnmanagedType.LPWStr)] string prop, IntPtr data, ref uint cb, ref uint type);
        void GetPrivateDevices([In, Out, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr, SizeParamIndex = 1)] string[] ids, ref uint count);
    }

    [ComImport, Guid("DADA2357-E0AD-492E-98DB-DD61C53BA353"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IPortableDeviceKeyCollection
    {
        void GetCount(out uint pcElems);
        void GetAt(uint dwIndex, out PropKey pKey);
        void Add(ref PropKey key);
        void Clear();
        void RemoveAt(uint dwIndex);
    }

    [ComImport, Guid("89B2E422-4F1B-4316-BCEF-A44AFEA83EB3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IPortableDevicePropVariantCollection
    {
        void GetCount(out uint pcElems);
        void GetAt(uint dwIndex, out PropVariant pValue);
        void Add(ref PropVariant pValue);
        void RemoveAt(uint dwIndex);
        void Clear();
        void GetType(out ushort pvt);
        void ChangeType(ushort vType);
    }

    // slot order defines the vtable
    [ComImport, Guid("6848F6F2-3155-4F86-B6F5-263EEEAB3143"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IPortableDeviceValues
    {
        void GetCount(ref uint c);
        void GetAt(uint i, ref PropKey k, IntPtr v);
        void SetValue(ref PropKey k, IntPtr v);
        void GetValue(ref PropKey k, IntPtr v);
        void SetStringValue(ref PropKey k, [MarshalAs(UnmanagedType.LPWStr)] string v);
        void GetStringValue(ref PropKey k, [MarshalAs(UnmanagedType.LPWStr)] out string v);
        void SetUnsignedIntegerValue(ref PropKey k, uint v);
        void GetUnsignedIntegerValue(ref PropKey k, ref uint v);
        void SetSignedIntegerValue(ref PropKey k, int v);
        void GetSignedIntegerValue(ref PropKey k, ref int v);
        void SetUnsignedLargeIntegerValue(ref PropKey k, ulong v);
        void GetUnsignedLargeIntegerValue(ref PropKey k, ref ulong v);
        void SetSignedLargeIntegerValue(ref PropKey k, long v);
        void GetSignedLargeIntegerValue(ref PropKey k, ref long v);
        void SetFloatValue(ref PropKey k, float v);
        void GetFloatValue(ref PropKey k, ref float v);
        void SetErrorValue(ref PropKey k, int v);
        void GetErrorValue(ref PropKey k, ref int v);
        void SetKeyValue(ref PropKey k, ref PropKey v);
        void GetKeyValue(ref PropKey k, ref PropKey v);
        void SetBoolValue(ref PropKey k, int v);
        void GetBoolValue(ref PropKey k, ref int v);
        void SetIUnknownValue(ref PropKey k, object v);
        void GetIUnknownValue(ref PropKey k, out object v);
        void SetGuidValue(ref PropKey k, ref Guid v);
        void GetGuidValue(ref PropKey k, ref Guid v);
        void SetBufferValue(ref PropKey k, ref byte v, uint cb);
        void GetBufferValue(ref PropKey k, IntPtr v, ref uint cb);
        void SetIPortableDeviceValuesValue(ref PropKey k, IPortableDeviceValues v);
        void GetIPortableDeviceValuesValue(ref PropKey k, out IPortableDeviceValues v);
        void SetIPortableDevicePropVariantCollectionValue(ref PropKey k, IPortableDevicePropVariantCollection v);
        void GetIPortableDevicePropVariantCollectionValue(ref PropKey k, out IPortableDevicePropVariantCollection v);
        void SetIPortableDeviceKeyCollectionValue(ref PropKey k, IPortableDeviceKeyCollection v);
        void GetIPortableDeviceKeyCollectionValue(ref PropKey k, out IPortableDeviceKeyCollection v);
        void SetIPortableDeviceValuesCollectionValue(ref PropKey k, IntPtr v);
        void GetIPortableDeviceValuesCollectionValue(ref PropKey k, out IntPtr v);
        void RemoveValue(ref PropKey k);
        void CopyValuesFromPropertyStore(IntPtr s);
        void CopyValuesToPropertyStore(IntPtr s);
        void Clear();
    }

    [ComImport, Guid("10ECE955-CF41-4728-BFA0-41EEDF1BBF19"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IEnumPortableDeviceObjectIDs
    {
        void Next(uint cObjects, [In, Out, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr, SizeParamIndex = 0)] string[] pObjIDs, ref uint pcFetched);
        void Skip(uint cObjects);
        void Reset();
        void Clone(out IntPtr ppenum);
        void Cancel();
    }

    [ComImport, Guid("7F6D695C-03DF-4439-A809-59266BEEE3A6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IPortableDeviceProperties
    {
        void GetSupportedProperties([MarshalAs(UnmanagedType.LPWStr)] string id, out IPortableDeviceKeyCollection keys);
        void GetPropertyAttributes([MarshalAs(UnmanagedType.LPWStr)] string id, ref PropKey k, out IPortableDeviceValues attrs);
        void GetValues([MarshalAs(UnmanagedType.LPWStr)] string id, IPortableDeviceKeyCollection keys, out IPortableDeviceValues values);
        void SetValues([MarshalAs(UnmanagedType.LPWStr)] string id, IPortableDeviceValues values, out IPortableDeviceValues results);
        void Delete([MarshalAs(UnmanagedType.LPWStr)] string id, IPortableDeviceKeyCollection keys);
        void Cancel();
    }

    [ComImport, Guid("FD8878AC-D841-4D17-891C-E6829CDB6934"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IPortableDeviceResources
    {
        void GetSupportedResources([MarshalAs(UnmanagedType.LPWStr)] string objectId, out IPortableDeviceKeyCollection keys);
        void GetResourceAttributes([MarshalAs(UnmanagedType.LPWStr)] string objectId, ref PropKey key, out IPortableDeviceValues attrs);
        void GetStream([MarshalAs(UnmanagedType.LPWStr)] string objectId, ref PropKey key, uint mode, ref uint optimalBufferSize, [MarshalAs(UnmanagedType.Interface)] out IStream stream);
        void Delete([MarshalAs(UnmanagedType.LPWStr)] string objectId, IPortableDeviceKeyCollection keys);
        void Cancel();
        void CreateResource(IPortableDeviceValues attrs, [MarshalAs(UnmanagedType.Interface)] out IStream data, ref uint optimalBufferSize, [MarshalAs(UnmanagedType.LPWStr)] out string cookie);
    }

    [ComImport, Guid("6A96ED84-7C73-4480-9938-BF5AF477D426"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IPortableDeviceContent
    {
        void EnumObjects(uint flags, [MarshalAs(UnmanagedType.LPWStr)] string parentId, IPortableDeviceValues filter, out IEnumPortableDeviceObjectIDs enumIds);
        void Properties(out IPortableDeviceProperties props);
        void Transfer(out IPortableDeviceResources resources);
        void CreateObjectWithPropertiesOnly(IPortableDeviceValues values, [MarshalAs(UnmanagedType.LPWStr)] out string objectId);
        void CreateObjectWithPropertiesAndData(IPortableDeviceValues values, [MarshalAs(UnmanagedType.Interface)] out IStream data, ref uint optimalBufferSize, [MarshalAs(UnmanagedType.LPWStr)] out string cookie);
        [PreserveSig]
        int Delete(uint options, IPortableDevicePropVariantCollection objectIds, out IPortableDevicePropVariantCollection results);
        void GetObjectIDsFromPersistentUniqueIDs(IntPtr puids, out IntPtr objectIds);
        void Cancel();
        void Move(IntPtr objectIds, [MarshalAs(UnmanagedType.LPWStr)] string destFolder, out IntPtr results);
        void Copy(IntPtr objectIds, [MarshalAs(UnmanagedType.LPWStr)] string destFolder, out IntPtr results);
    }

    [ComImport, Guid("625E2DF8-6392-4CF0-9AD1-3CFA5F17775C"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IPortableDevice
    {
        void Open([MarshalAs(UnmanagedType.LPWStr)] string id, IPortableDeviceValues clientInfo);
        void SendCommand(uint flags, IPortableDeviceValues parameters, out IPortableDeviceValues results);
        void Content(out IPortableDeviceContent content);
        void Capabilities(out IntPtr capabilities);
        void Cancel();
        void Close();
        void Advise(uint flags, IntPtr callback, IPortableDeviceValues parameters, [MarshalAs(UnmanagedType.LPWStr)] out string cookie);
        void Unadvise([MarshalAs(UnmanagedType.LPWStr)] string cookie);
        void GetPnPDeviceID([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }
}
