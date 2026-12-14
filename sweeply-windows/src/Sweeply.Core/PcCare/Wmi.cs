using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Sweeply.Core.PcCare;

/// <summary>
/// 읽기 전용 WMI 질의(이 컴퓨터만). <c>ExecQuery</c>로 고른 속성 값만 꺼낸다. 메서드 실행 · 인스턴스 쓰기 · 지우기 자리는
/// 자리 표시(_slotNN)라 부를 수 없다. 소스 생성 COM이라 NativeAOT에서 돈다.
/// </summary>
internal static class Wmi
{
    private static readonly Guid CLSID_WbemLocator = new("4590f811-1d3a-11d0-891f-00aa004b2e24");

    public sealed record Row(IReadOnlyDictionary<string, object?> Values)
    {
        public string? Str(string n) => Values.TryGetValue(n, out var v) ? v?.ToString() : null;
        public long? Long(string n) => Values.TryGetValue(n, out var v) && v is not null && long.TryParse(v.ToString(), out var l) ? l : null;
        public IReadOnlyList<long> Longs(string n) => Values.TryGetValue(n, out var v) && v is long[] a ? a : [];
    }

    /// <summary>질의 결과(속성 이름 → 값). 실패하면 <see cref="ComCallException"/>.</summary>
    public static List<Row> Query(string ns, string wql, params string[] properties) => ComSupport.RunMta(() =>
    {
        var locator = ComSupport.Wrap<IWbemLocator>(ComSupport.Create(CLSID_WbemLocator, typeof(IWbemLocator).GUID));
        ComSupport.Check(locator.ConnectServer(ns, null, null, null, 0, null, 0, out nint svcPtr), $"WMI 연결({ns})");
        ComSupport.SetImpersonate(svcPtr);
        var services = ComSupport.Wrap<IWbemServices>(svcPtr);
        const int WBEM_FLAG_RETURN_IMMEDIATELY = 0x10, WBEM_FLAG_FORWARD_ONLY = 0x20;
        ComSupport.Check(services.ExecQuery("WQL", wql, WBEM_FLAG_RETURN_IMMEDIATELY | WBEM_FLAG_FORWARD_ONLY, 0, out nint enumPtr), "WMI 질의");
        ComSupport.SetImpersonate(enumPtr);
        var e = ComSupport.Wrap<IEnumWbemClassObject>(enumPtr);
        var rows = new List<Row>();
        while (true)
        {
            int hr = e.Next(30_000, 1, out nint objPtr, out uint got);
            if (hr < 0) ComSupport.Check(hr, "WMI 결과 읽기");
            if (got == 0 || objPtr == 0) break;
            var obj = ComSupport.Wrap<IWbemClassObject>(objPtr);
            var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in properties) values[p] = Get(obj, p);
            rows.Add(new Row(values));
            if (rows.Count > 10_000) break;
        }
        return rows;
    });

    private static unsafe object? Get(IWbemClassObject obj, string name)
    {
        var v = default(RawVariant);
        if (obj.Get(name, 0, (nint)(&v), 0, 0) < 0) return null;
        try
        {
            return v.Vt switch
            {
                0 or 1 => null, // EMPTY · NULL
                2 => (long)(short)v.A,
                3 => (long)(int)v.A,
                11 => (short)v.A != 0,
                16 => (long)(sbyte)v.A,
                17 => (long)(byte)v.A,
                18 => (long)(ushort)v.A,
                19 => (long)(uint)v.A,
                20 or 21 => v.A,
                8 => Marshal.PtrToStringBSTR((nint)v.A),
                0x2003 or 0x2002 or 0x2011 or 0x2012 or 0x2013 => LongArray((nint)v.A, v.Vt & 0xFFF),
                _ => null,
            };
        }
        finally { _ = VariantClear((nint)(&v)); }
    }

    private static unsafe long[] LongArray(nint sa, int vt)
    {
        if (sa == 0 || SafeArrayGetLBound(sa, 1, out int lo) < 0 || SafeArrayGetUBound(sa, 1, out int hi) < 0 || hi < lo) return [];
        var list = new long[hi - lo + 1];
        for (int i = lo; i <= hi; i++)
        {
            long buf = 0;
            if (SafeArrayGetElement(sa, &i, &buf) < 0) continue;
            list[i - lo] = vt switch { 2 => (short)buf, 3 => (int)buf, 17 => (byte)buf, 18 => (ushort)buf, _ => (uint)buf };
        }
        return list;
    }

    [DllImport("oleaut32.dll")] private static extern int VariantClear(nint pvarg);
    [DllImport("oleaut32.dll")] private static extern int SafeArrayGetLBound(nint psa, uint nDim, out int plLbound);
    [DllImport("oleaut32.dll")] private static extern int SafeArrayGetUBound(nint psa, uint nDim, out int plUbound);
    [DllImport("oleaut32.dll")] private static extern unsafe int SafeArrayGetElement(nint psa, int* rgIndices, void* pv);
}

[GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16), Guid("dc12a687-737f-11cf-884d-00aa004b2e24")]
internal partial interface IWbemLocator
{
    [PreserveSig]
    int ConnectServer([MarshalAs(UnmanagedType.BStr)] string ns, [MarshalAs(UnmanagedType.BStr)] string? user,
        [MarshalAs(UnmanagedType.BStr)] string? password, [MarshalAs(UnmanagedType.BStr)] string? locale, int flags,
        [MarshalAs(UnmanagedType.BStr)] string? authority, nint ctx, out nint services);
}

[GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16), Guid("9556dc99-828c-11cf-a37e-00aa003240c7")]
internal partial interface IWbemServices
{
    [PreserveSig] int _slot03(); [PreserveSig] int _slot04(); [PreserveSig] int _slot05(); [PreserveSig] int _slot06();
    [PreserveSig] int _slot07(); [PreserveSig] int _slot08(); [PreserveSig] int _slot09(); [PreserveSig] int _slot10();
    [PreserveSig] int _slot11(); [PreserveSig] int _slot12(); [PreserveSig] int _slot13(); [PreserveSig] int _slot14();
    [PreserveSig] int _slot15(); [PreserveSig] int _slot16(); [PreserveSig] int _slot17(); [PreserveSig] int _slot18();
    [PreserveSig] int _slot19();
    [PreserveSig]
    int ExecQuery([MarshalAs(UnmanagedType.BStr)] string language, [MarshalAs(UnmanagedType.BStr)] string query, int flags, nint ctx, out nint enumerator);
}

[GeneratedComInterface, Guid("027947e1-d731-11ce-a357-000000000001")]
internal partial interface IEnumWbemClassObject
{
    [PreserveSig] int _slot03(); // Reset
    [PreserveSig] int Next(int timeout, uint count, out nint obj, out uint returned);
}

[GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16), Guid("dc12a681-737f-11cf-884d-00aa004b2e24")]
internal partial interface IWbemClassObject
{
    [PreserveSig] int _slot03(); // GetQualifierSet
    [PreserveSig] int Get(string name, int flags, nint value, nint type, nint flavor);
}
