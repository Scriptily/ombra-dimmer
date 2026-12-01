using System.Runtime.InteropServices;

namespace Ombra.Native;

[StructLayout(LayoutKind.Explicit, Size = 24)]
public struct VARIANT
{
    [FieldOffset(0)] public ushort vt;
    [FieldOffset(8)] public byte bVal;
    [FieldOffset(8)] public int lVal;
    [FieldOffset(8)] public long llVal;
    [FieldOffset(8)] public nint ptr;
}

/// <summary>
/// Just enough of WMI to read and set a laptop panel's brightness (root\WMI: WmiMonitorBrightness and
/// WmiMonitorBrightnessMethods), called through the COM vtables directly. System.Management isn't
/// available to a NativeAOT program, and this is four calls.
/// Every call is made from an MTA thread (the probe on the thread pool, then the display's own thread).
/// </summary>
public static unsafe partial class Wmi
{
    static readonly Guid CLSID_WbemLocator = new("4590f811-1d3a-11d0-891f-00aa004b2e24");
    static readonly Guid IID_IWbemLocator = new("dc12a687-737f-11cf-884d-00aa004b2e24");
    const ushort VT_I4 = 3, VT_BSTR = 8, VT_UI1 = 17, VT_I2 = 2, VT_UI2 = 18, VT_UI4 = 19, VT_I1 = 16, VT_NULL = 1;
    const int WBEM_FLAG_FORWARD_ONLY = 0x20, WBEM_FLAG_RETURN_IMMEDIATELY = 0x10, WBEM_INFINITE = -1;

    [LibraryImport("ole32.dll")] private static partial int CoInitializeEx(nint reserved, uint coinit);
    [LibraryImport("ole32.dll")] private static partial int CoCreateInstance(in Guid clsid, nint outer, uint ctx, in Guid iid, out nint ppv);
    [LibraryImport("ole32.dll")] private static partial int CoSetProxyBlanket(nint proxy, uint authn, uint authz, nint principal, uint level, uint imp, nint auth, uint caps);
    [LibraryImport("oleaut32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial nint SysAllocString(string s);
    [LibraryImport("oleaut32.dll")] private static partial void SysFreeString(nint b);
    [LibraryImport("oleaut32.dll")] private static partial int VariantClear(VARIANT* v);

    static void Check(int hr, string what) { if (hr < 0) throw new COMException(what + " failed", hr); }
    static nint Vt(nint obj, int slot) => (*(nint**)obj)[slot];
    public static void Release(nint obj) { if (obj != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)Vt(obj, 2))(obj); }

    /// <summary>A connection to root\WMI, for the calling (MTA) thread.</summary>
    public static nint Connect()
    {
        CoInitializeEx(0, 0 /*COINIT_MULTITHREADED*/);   // S_FALSE when already: fine
        Check(CoCreateInstance(CLSID_WbemLocator, 0, 1 /*CLSCTX_INPROC_SERVER*/, IID_IWbemLocator, out nint loc), "WbemLocator");
        try
        {
            nint ns = SysAllocString("ROOT\\WMI");
            try
            {
                nint svc;
                // IWbemLocator::ConnectServer
                int hr = ((delegate* unmanaged[Stdcall]<nint, nint, nint, nint, nint, int, nint, nint, nint*, int>)Vt(loc, 3))(loc, ns, 0, 0, 0, 0, 0, 0, &svc);
                Check(hr, "ConnectServer");
                // RPC_C_AUTHN_WINNT, RPC_C_AUTHZ_NONE, RPC_C_AUTHN_LEVEL_CALL, RPC_C_IMP_LEVEL_IMPERSONATE
                CoSetProxyBlanket(svc, 10, 0, 0, 3, 3, 0, 0);
                return svc;
            }
            finally { SysFreeString(ns); }
        }
        finally { Release(loc); }
    }

    /// <summary>Runs a WQL query; the caller releases each object.</summary>
    public static List<nint> Query(nint svc, string wql)
    {
        var list = new List<nint>();
        nint lang = SysAllocString("WQL"), q = SysAllocString(wql), en = 0;
        try
        {
            // IWbemServices::ExecQuery
            int hr = ((delegate* unmanaged[Stdcall]<nint, nint, nint, int, nint, nint*, int>)Vt(svc, 20))(svc, lang, q, WBEM_FLAG_FORWARD_ONLY | WBEM_FLAG_RETURN_IMMEDIATELY, 0, &en);
            Check(hr, "ExecQuery");
            while (true)
            {
                nint obj; uint got;
                // IEnumWbemClassObject::Next
                hr = ((delegate* unmanaged[Stdcall]<nint, int, uint, nint*, uint*, int>)Vt(en, 4))(en, 5000, 1, &obj, &got);
                if (hr < 0 || got == 0) break;
                list.Add(obj);
            }
        }
        finally { SysFreeString(lang); SysFreeString(q); Release(en); }
        return list;
    }

    /// <summary>A property as a string or a number (whatever it is); null when missing.</summary>
    public static object Get(nint obj, string name)
    {
        var v = new VARIANT();
        fixed (char* n = name)
        {
            // IWbemClassObject::Get
            int hr = ((delegate* unmanaged[Stdcall]<nint, char*, int, VARIANT*, int*, int*, int>)Vt(obj, 4))(obj, n, 0, &v, null, null);
            if (hr < 0) return null;
        }
        try
        {
            return v.vt switch
            {
                VT_BSTR => v.ptr == 0 ? null : Marshal.PtrToStringBSTR(v.ptr),
                VT_UI1 => (int)v.bVal,
                VT_I1 => (int)(sbyte)v.bVal,
                VT_I2 => (int)(short)v.lVal,
                VT_UI2 => v.lVal & 0xFFFF,
                VT_I4 or VT_UI4 => v.lVal,
                _ => null,
            };
        }
        finally { VariantClear(&v); }
    }

    /// <summary>Calls a method on an instance (by its __PATH) with integer arguments.</summary>
    public static void Call(nint svc, string className, string path, string method, params (string name, int value, bool asByte)[] args)
    {
        nint cls = 0, inSig = 0, inst = 0;
        nint bClass = SysAllocString(className), bPath = SysAllocString(path), bMethod = SysAllocString(method);
        try
        {
            // IWbemServices::GetObject
            int hr = ((delegate* unmanaged[Stdcall]<nint, nint, int, nint, nint*, nint*, int>)Vt(svc, 6))(svc, bClass, 0, 0, &cls, null);
            Check(hr, "GetObject " + className);
            fixed (char* m = method)
            {
                // IWbemClassObject::GetMethod
                hr = ((delegate* unmanaged[Stdcall]<nint, char*, int, nint*, nint*, int>)Vt(cls, 19))(cls, m, 0, &inSig, null);
                Check(hr, "GetMethod " + method);
            }
            // IWbemClassObject::SpawnInstance
            hr = ((delegate* unmanaged[Stdcall]<nint, int, nint*, int>)Vt(inSig, 15))(inSig, 0, &inst);
            Check(hr, "SpawnInstance");
            foreach (var (name, value, asByte) in args)
            {
                var v = new VARIANT { vt = asByte ? VT_UI1 : VT_I4 };
                if (asByte) v.bVal = (byte)value; else v.lVal = value;
                fixed (char* n = name)
                {
                    // IWbemClassObject::Put
                    hr = ((delegate* unmanaged[Stdcall]<nint, char*, int, VARIANT*, int, int>)Vt(inst, 5))(inst, n, 0, &v, 0);
                    if (hr < 0 && asByte)
                    {
                        // some providers want the number as a plain integer
                        v = new VARIANT { vt = VT_I4, lVal = value };
                        hr = ((delegate* unmanaged[Stdcall]<nint, char*, int, VARIANT*, int, int>)Vt(inst, 5))(inst, n, 0, &v, 0);
                    }
                    Check(hr, "Put " + name);
                }
            }
            // IWbemServices::ExecMethod
            hr = ((delegate* unmanaged[Stdcall]<nint, nint, nint, int, nint, nint, nint*, nint*, int>)Vt(svc, 24))(svc, bPath, bMethod, 0, 0, inst, null, null);
            Check(hr, "ExecMethod " + method);
        }
        finally
        {
            SysFreeString(bClass); SysFreeString(bPath); SysFreeString(bMethod);
            Release(inst); Release(inSig); Release(cls);
        }
    }
}
