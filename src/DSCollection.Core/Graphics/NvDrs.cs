using System.Runtime.InteropServices;
using System.Text;

namespace DSCollection.Core.Graphics;

/// <summary>A driver setting as a profile reads it: <paramref name="UserSet"/> is false when the value comes from the
/// driver's own predefined profile or is inherited from the global profile (deleting the setting puts that back).</summary>
public sealed record DrsValue(uint Value, bool UserSet);

/// <summary>One NVDRS_SETTING as EnumSettings reads it. <paramref name="Type"/>: 0 dword, 1 binary, 2 string, 3 wstring;
/// <paramref name="Location"/>: 0 this profile, 1 global, 2 base, 3 driver default.</summary>
public sealed record DrsSettingInfo(uint Id, string Name, uint Type, uint Location, bool IsCurrentPredefined,
    bool IsPredefinedValid, string Predefined, string Current);

/// <summary>The driver profile operations <see cref="FrameGen"/> needs, by profile name. <see cref="NvDrs"/> is the real one.</summary>
public interface IDrsSession : IDisposable
{
    /// <summary>The profile that holds <paramref name="exe"/>, or null when no profile lists it.</summary>
    string? FindAppProfile(string exe);
    bool CreateAppProfile(string profile, string exe);
    bool DeleteProfile(string profile);
    DrsValue? Get(string profile, uint settingId);
    bool Set(string profile, uint settingId, uint value);
    /// <summary>Removes the profile's own value (the predefined or inherited one applies again). True when it is gone.</summary>
    bool Delete(string profile, uint settingId);
    bool Save();
}

/// <summary>
/// NVIDIA driver settings (DRS, the store NVIDIA App and Profile Inspector edit) through nvapi64.dll's nvapi_QueryInterface.
/// Fails soft: <see cref="Open"/> returns null without an NVIDIA driver, and every call returns false or null on an NVAPI
/// error. Structs are laid out by hand (NVDRS_PROFILE_V1, NVDRS_APPLICATION_V3, NVDRS_SETTING_V1 from nvapi.h).
/// </summary>
public sealed class NvDrs : IDrsSession
{
    const int UnicodeChars = 2048, UnicodeBytes = UnicodeChars * 2;
    const int ProfileSize = 4 + UnicodeBytes + 16, ApplicationSize = 8 + 4 * UnicodeBytes + 4;
    const int BinaryUnion = 4 + 4096, SettingSize = 4 + UnicodeBytes + 20 + 2 * BinaryUnion;
    const int SettingIdAt = 4 + UnicodeBytes, SettingTypeAt = SettingIdAt + 4, LocationAt = SettingIdAt + 8,
        IsPredefinedAt = SettingIdAt + 12, CurrentValueAt = SettingIdAt + 20 + BinaryUnion;
    const int Ok = 0;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr QueryInterfaceFn(uint id);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NoArgFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int OutHandleFn(out IntPtr h);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int HandleFn(IntPtr h);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int HandleHandleFn(IntPtr s, IntPtr p);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FindAppFn(IntPtr s, IntPtr name, out IntPtr profile, IntPtr app);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FindProfileFn(IntPtr s, IntPtr name, out IntPtr profile);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int CreateProfileFn(IntPtr s, IntPtr info, out IntPtr profile);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int CreateAppFn(IntPtr s, IntPtr profile, IntPtr app);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int ProfileInfoFn(IntPtr s, IntPtr profile, IntPtr info);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int GetSettingFn(IntPtr s, IntPtr profile, uint id, IntPtr setting);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int SetSettingFn(IntPtr s, IntPtr profile, IntPtr setting);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int DeleteSettingFn(IntPtr s, IntPtr profile, uint id);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int EnumGpusFn([Out] IntPtr[] handles, out int count);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int GpuNameFn(IntPtr gpu, IntPtr name);

    static QueryInterfaceFn? _query;
    static bool _initialized;
    static readonly object Gate = new();

    readonly IntPtr _session;
    readonly bool _live;
    bool _disposed;

    NvDrs(IntPtr session, bool live) => (_session, _live) = (session, live);

    /// <summary>A loaded DRS session, or null when there is no NVIDIA driver (or NVAPI refuses).</summary>
    public static NvDrs? Open()
    {
        if (!Initialize()) return null;
        var create = Fn<OutHandleFn>(0x0694D52E);
        var load = Fn<HandleFn>(0x375DBD6B);
        if (create == null || load == null || create(out var session) != Ok) return null;
        if (load(session) != Ok)
        {
            Fn<HandleFn>(0xDAD9CFF8)?.Invoke(session);
            return null;
        }
        return new NvDrs(session, true);
    }

    /// <summary>The names of the NVIDIA GPUs in the PC ("NVIDIA GeForce RTX 4070 Ti SUPER"); empty without a driver.</summary>
    public static IReadOnlyList<string> GpuNames()
    {
        if (!Initialize()) return [];
        var enumGpus = Fn<EnumGpusFn>(0xE5AC921F);
        var fullName = Fn<GpuNameFn>(0xCEEE8E9F);
        var handles = new IntPtr[64];
        if (enumGpus == null || fullName == null || enumGpus(handles, out int count) != Ok) return [];
        var names = new List<string>();
        var buf = Marshal.AllocHGlobal(64);
        try
        {
            for (int i = 0; i < count; i++)
                if (fullName(handles[i], buf) == Ok) names.Add(Marshal.PtrToStringAnsi(buf) ?? "");
        }
        finally { Marshal.FreeHGlobal(buf); }
        return names;
    }

    static bool Initialize()
    {
        lock (Gate)
        {
            if (_initialized) return true;
            if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess) return false;
            if (!NativeLibrary.TryLoad("nvapi64.dll", out var lib) || !NativeLibrary.TryGetExport(lib, "nvapi_QueryInterface", out var q))
                return false;
            _query = Marshal.GetDelegateForFunctionPointer<QueryInterfaceFn>(q);
            var init = Fn<NoArgFn>(0x0150E828);
            _initialized = init != null && init() == Ok;
            return _initialized;
        }
    }

    static T? Fn<T>(uint id) where T : Delegate
    {
        var p = _query?.Invoke(id) ?? IntPtr.Zero;
        return p == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer<T>(p);
    }

    static uint Version(int size, int ver) => (uint)size | ((uint)ver << 16);

    /// <summary>A zeroed native buffer, freed on dispose.</summary>
    sealed class Buffer : IDisposable
    {
        public readonly IntPtr Ptr;
        public Buffer(int size)
        {
            Ptr = Marshal.AllocHGlobal(size);
            Marshal.Copy(new byte[size], 0, Ptr, size);
        }
        public void Dispose() => Marshal.FreeHGlobal(Ptr);
        public void U32(int at, uint v) => Marshal.WriteInt32(Ptr, at, (int)v);
        public uint U32(int at) => (uint)Marshal.ReadInt32(Ptr, at);
        public void Text(int at, string s)
        {
            var bytes = Encoding.Unicode.GetBytes(s.Length >= UnicodeChars ? s[..(UnicodeChars - 1)] : s);
            Marshal.Copy(bytes, 0, Ptr + at, bytes.Length);
        }
    }

    static Buffer UnicodeString(string s)
    {
        var b = new Buffer(UnicodeBytes);
        b.Text(0, s);
        return b;
    }

    IntPtr ProfileHandle(string profile)
    {
        var find = Fn<FindProfileFn>(0x7E4A9A0B);
        using var name = UnicodeString(profile);
        return find != null && find(_session, name.Ptr, out var h) == Ok ? h : IntPtr.Zero;
    }

    public string? FindAppProfile(string exe)
    {
        var find = Fn<FindAppFn>(0xEEE566B2);
        if (find == null) return null;
        using var name = UnicodeString(exe);
        using var app = new Buffer(ApplicationSize);
        app.U32(0, Version(ApplicationSize, 3));
        if (find(_session, name.Ptr, out var profile, app.Ptr) != Ok) return null;
        using var info = new Buffer(ProfileSize);
        info.U32(0, Version(ProfileSize, 1));
        var getInfo = Fn<ProfileInfoFn>(0x61CD6FD6); // NvAPI_DRS_GetProfileInfo
        return getInfo != null && getInfo(_session, profile, info.Ptr) == Ok ? Marshal.PtrToStringUni(info.Ptr + 4) : null;
    }

    public bool CreateAppProfile(string profile, string exe)
    {
        var createProfile = Fn<CreateProfileFn>(0xCC176068);
        var createApp = Fn<CreateAppFn>(0x4347A9DE);
        if (createProfile == null || createApp == null) return false;
        using var info = new Buffer(ProfileSize);
        info.U32(0, Version(ProfileSize, 1));
        info.Text(4, profile);
        if (createProfile(_session, info.Ptr, out var h) != Ok) return false;
        using var app = new Buffer(ApplicationSize);
        app.U32(0, Version(ApplicationSize, 3));
        app.Text(8, exe);
        return createApp(_session, h, app.Ptr) == Ok;
    }

    public bool DeleteProfile(string profile)
    {
        var h = ProfileHandle(profile);
        var delete = Fn<HandleHandleFn>(0x17093206);
        return h != IntPtr.Zero && delete != null && delete(_session, h) == Ok;
    }

    public DrsValue? Get(string profile, uint settingId)
    {
        var h = ProfileHandle(profile);
        var get = Fn<GetSettingFn>(0x73BF8338);
        if (h == IntPtr.Zero || get == null) return null;
        using var s = new Buffer(SettingSize);
        s.U32(0, Version(SettingSize, 1));
        if (get(_session, h, settingId, s.Ptr) != Ok)
            // Some ids (Smooth Motion 0x5F543 on driver 617) are hidden from GetSetting but stored like any other: read the
            // saved database instead. It shows what was last saved, not this session's unsaved changes.
            return _live && DrsDatabase.ReadCurrent() is { } db && DrsDatabase.Find(db, profile, settingId) is { } r ? new DrsValue(r.Value, r.UserSet) : null;
        // settingLocation 0 = this profile; isCurrentPredefined = the driver's own value for this profile.
        bool userSet = s.U32(LocationAt) == 0 && s.U32(IsPredefinedAt) == 0;
        return new DrsValue(s.U32(CurrentValueAt), userSet);
    }

    public bool Set(string profile, uint settingId, uint value)
    {
        var h = ProfileHandle(profile);
        var set = Fn<SetSettingFn>(0x577DD202);
        if (h == IntPtr.Zero || set == null) return false;
        using var s = new Buffer(SettingSize);
        s.U32(0, Version(SettingSize, 1));
        s.U32(SettingIdAt, settingId);
        s.U32(SettingTypeAt, 0); // NVDRS_DWORD_TYPE
        s.U32(CurrentValueAt, value);
        return Check(set(_session, h, s.Ptr));
    }

    public bool Delete(string profile, uint settingId)
    {
        var h = ProfileHandle(profile);
        var delete = Fn<DeleteSettingFn>(0xE4A26362);
        if (h == IntPtr.Zero || delete == null) return false;
        return Check(delete(_session, h, settingId)) || Get(profile, settingId) is not { UserSet: true };
    }

    public bool Save() => Fn<HandleFn>(0xFCBC7E14) is { } save && Check(save(_session));

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int EnumSettingsFn(IntPtr s, IntPtr profile, uint start, ref uint count, IntPtr settings);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int EnumIdsFn([Out] uint[] ids, ref uint count);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NameFromIdFn(uint id, IntPtr name);

    /// <summary>Every setting the profile reads (its own, predefined or inherited), as NvAPI_DRS_EnumSettings lists them;
    /// null when the profile is missing or NVAPI refuses. Read-only.</summary>
    public IReadOnlyList<DrsSettingInfo>? EnumSettings(string profile) => EnumSettings(ProfileHandle(profile));

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int EnumProfilesFn(IntPtr s, uint index, out IntPtr profile);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int LoadFileFn(IntPtr s, IntPtr fileName);

    /// <summary>A session over a saved DRS database file (nvdrsdb0.bin) instead of the live store; null when NVAPI refuses it.</summary>
    public static NvDrs? OpenFile(string path)
    {
        if (!Initialize()) return null;
        var create = Fn<OutHandleFn>(0x0694D52E);
        var load = Fn<LoadFileFn>(0xD3EDE889); // NvAPI_DRS_LoadSettingsFromFile
        if (create == null || load == null || create(out var session) != Ok) return null;
        using var name = UnicodeString(path);
        if (load(session, name.Ptr) != Ok)
        {
            Fn<HandleFn>(0xDAD9CFF8)?.Invoke(session);
            return null;
        }
        return new NvDrs(session, false);
    }

    /// <summary>Every profile in the store with the settings it reads (NvAPI_DRS_EnumProfiles + EnumSettings). Read-only.</summary>
    public IEnumerable<(string Profile, IReadOnlyList<DrsSettingInfo> Settings)> EnumAllProfiles()
    {
        var enumProfiles = Fn<EnumProfilesFn>(0xBC371EE0);
        var getInfo = Fn<ProfileInfoFn>(0x61CD6FD6);
        if (enumProfiles == null || getInfo == null) yield break;
        for (uint i = 0; enumProfiles(_session, i, out var h) == Ok; i++)
        {
            using var info = new Buffer(ProfileSize);
            info.U32(0, Version(ProfileSize, 1));
            string name = getInfo(_session, h, info.Ptr) == Ok ? Marshal.PtrToStringUni(info.Ptr + 4) ?? "" : $"#{i}";
            yield return (name, EnumSettings(h) ?? []);
        }
    }

    IReadOnlyList<DrsSettingInfo>? EnumSettings(IntPtr h)
    {
        var enumSettings = Fn<EnumSettingsFn>(0xAE3039DA);
        if (h == IntPtr.Zero || enumSettings == null) return null;
        const uint Batch = 64;
        var list = new List<DrsSettingInfo>();
        using var buf = new Buffer(SettingSize * (int)Batch);
        for (uint start = 0; ; start += Batch)
        {
            Marshal.Copy(new byte[SettingSize * (int)Batch], 0, buf.Ptr, SettingSize * (int)Batch);
            for (int i = 0; i < Batch; i++) buf.U32(i * SettingSize, Version(SettingSize, 1));
            uint count = Batch;
            int status = enumSettings(_session, h, start, ref count, buf.Ptr);
            if (status == -7 /* NVAPI_END_ENUMERATION */) break;
            if (status != Ok) { LastError = status; return list.Count == 0 ? null : list; }
            for (int i = 0; i < count; i++) list.Add(ReadSetting(buf.Ptr + i * SettingSize));
            if (count < Batch) break;
        }
        return list;
    }

    static DrsSettingInfo ReadSetting(IntPtr p)
    {
        uint U(int at) => (uint)Marshal.ReadInt32(p, at);
        uint type = U(SettingTypeAt);
        string Value(int at) => type switch
        {
            0 => $"0x{U(at):X8}",
            1 => $"binary[{U(at)}] {Convert.ToHexString(Bytes(p + at + 4, (int)Math.Min(U(at), 64u)))}",
            2 => $"\"{Marshal.PtrToStringAnsi(p + at)}\"",
            _ => $"\"{Marshal.PtrToStringUni(p + at)}\"",
        };
        return new DrsSettingInfo(U(SettingIdAt), Marshal.PtrToStringUni(p + 4) ?? "", type, U(LocationAt),
            U(IsPredefinedAt) != 0, U(IsPredefinedAt + 4) != 0, Value(SettingIdAt + 20), Value(CurrentValueAt));
    }

    static byte[] Bytes(IntPtr p, int n)
    {
        var b = new byte[n];
        Marshal.Copy(p, b, 0, n);
        return b;
    }

    /// <summary>Every setting id this driver knows (NvAPI_DRS_EnumAvailableSettingIds); empty without a driver.</summary>
    public static IReadOnlyList<uint> AvailableSettingIds()
    {
        if (!Initialize()) return [];
        var enumIds = Fn<EnumIdsFn>(0xF020614A);
        if (enumIds == null) return [];
        var ids = new uint[16384];
        uint count = (uint)ids.Length;
        return enumIds(ids, ref count) == Ok ? ids[..(int)Math.Min(count, (uint)ids.Length)] : [];
    }

    /// <summary>The driver's name for a setting id (NvAPI_DRS_GetSettingNameFromId), or null when it has none.</summary>
    public static string? SettingName(uint id)
    {
        if (!Initialize()) return null;
        var name = Fn<NameFromIdFn>(0xD61CBE6E);
        if (name == null) return null;
        using var buf = new Buffer(UnicodeBytes);
        return name(id, buf.Ptr) == Ok ? Marshal.PtrToStringUni(buf.Ptr) : null;
    }

    /// <summary>The NVAPI status of the last failed Set, Delete or Save (0 when none failed), e.g. -137 NVAPI_INVALID_USER_PRIVILEGE.</summary>
    public int LastError { get; private set; }

    bool Check(int status)
    {
        if (status != Ok) LastError = status;
        return status == Ok;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Fn<HandleFn>(0xDAD9CFF8)?.Invoke(_session);
    }
}
