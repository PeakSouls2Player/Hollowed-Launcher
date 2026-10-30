using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace DSCollection.Core.Launch;

/// <summary>
/// Loads a DLL into a running 64-bit process with LoadLibraryW on a remote thread. kernel32 is
/// mapped at the same address in every process of a session, so our own LoadLibraryW address
/// is valid in the game. The launcher must itself run as a 64-bit process.
/// </summary>
[SupportedOSPlatform("windows")]
public static class DllInjector
{
    public static void Inject(Process process, string dllPath, TimeSpan timeout)
    {
        if (!Environment.Is64BitProcess)
            throw new PlatformNotSupportedException("The launcher must run as a 64-bit process to inject into the games.");
        dllPath = Path.GetFullPath(dllPath);
        if (!File.Exists(dllPath)) throw new FileNotFoundException("Boot DLL not found.", dllPath);

        const uint access = 0x0002 | 0x0008 | 0x0010 | 0x0020 | 0x0400; // CREATE_THREAD | VM_OPERATION | VM_READ | VM_WRITE | QUERY_INFORMATION
        var handle = OpenProcess(access, false, (uint)process.Id);
        if (handle == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), $"OpenProcess({process.Id})");
        nint remote = 0;
        try
        {
            var bytes = Encoding.Unicode.GetBytes(dllPath + "\0");
            remote = VirtualAllocEx(handle, 0, (nuint)bytes.Length, 0x3000 /* COMMIT|RESERVE */, 0x04 /* READWRITE */);
            if (remote == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "VirtualAllocEx");
            if (!WriteProcessMemory(handle, remote, bytes, (nuint)bytes.Length, out _))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "WriteProcessMemory");

            var loadLibrary = GetProcAddress(GetModuleHandleW("kernel32.dll"), "LoadLibraryW");
            if (loadLibrary == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "GetProcAddress(LoadLibraryW)");
            var thread = CreateRemoteThread(handle, 0, 0, loadLibrary, remote, 0, out _);
            if (thread == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateRemoteThread");
            try
            {
                if (WaitForSingleObject(thread, (uint)timeout.TotalMilliseconds) != 0)
                    throw new TimeoutException("The game did not finish loading the boot DLL in time.");
                // The thread's exit code is the low 32 bits of the module handle: 0 means LoadLibrary failed.
                if (GetExitCodeThread(thread, out var exit) && exit == 0)
                    throw new InvalidOperationException($"LoadLibraryW failed inside the game for {dllPath}.");
            }
            finally
            {
                CloseHandle(thread);
            }
        }
        finally
        {
            if (remote != 0) VirtualFreeEx(handle, remote, 0, 0x8000 /* RELEASE */);
            CloseHandle(handle);
        }
    }

    /// <summary>
    /// Runs an export of a DLL already loaded into <paramref name="process"/> (by <see cref="Inject"/>) on a remote thread,
    /// outside the loader lock, and returns the thread's exit code. The export must be <c>DWORD WINAPI f(LPVOID)</c>; it gets 0.
    /// </summary>
    public static uint CallExport(Process process, string dllPath, string export, TimeSpan timeout)
    {
        dllPath = Path.GetFullPath(dllPath);
        uint rva = ExportRva(dllPath, export) ?? throw new InvalidOperationException($"{Path.GetFileName(dllPath)} has no export {export}.");
        nint module = RemoteModule(process, dllPath) ?? throw new InvalidOperationException($"{Path.GetFileName(dllPath)} is not loaded in pid {process.Id}.");

        const uint access = 0x0002 | 0x0008 | 0x0010 | 0x0020 | 0x0400;
        var handle = OpenProcess(access, false, (uint)process.Id);
        if (handle == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), $"OpenProcess({process.Id})");
        try
        {
            var thread = CreateRemoteThread(handle, 0, 0, module + (nint)rva, 0, 0, out _);
            if (thread == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateRemoteThread");
            try
            {
                if (WaitForSingleObject(thread, (uint)timeout.TotalMilliseconds) != 0)
                    throw new TimeoutException($"{export} did not return in time.");
                if (!GetExitCodeThread(thread, out var exit)) throw new Win32Exception(Marshal.GetLastWin32Error(), "GetExitCodeThread");
                return exit;
            }
            finally { CloseHandle(thread); }
        }
        finally { CloseHandle(handle); }
    }

    /// <summary>Whether the DLL file exports <paramref name="export"/> (read from the file, nothing is loaded).</summary>
    public static bool HasExport(string dllPath, string export)
    {
        try { return ExportRva(dllPath, export) != null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or BadImageFormatException or InvalidOperationException) { return false; }
    }

    /// <summary>The export's RVA from the PE file's export directory; null when it has none of that name.</summary>
    internal static uint? ExportRva(string dllPath, string export)
    {
        using var stream = File.OpenRead(dllPath);
        using var pe = new System.Reflection.PortableExecutable.PEReader(stream);
        var dir = pe.PEHeaders.PEHeader?.ExportTableDirectory ?? default;
        if (dir.Size == 0) return null;
        var image = pe.GetEntireImage().GetContent().ToArray();
        int Offset(int rva)
        {
            foreach (var s in pe.PEHeaders.SectionHeaders)
                if (rva >= s.VirtualAddress && rva < s.VirtualAddress + Math.Max(s.VirtualSize, s.SizeOfRawData))
                    return rva - s.VirtualAddress + s.PointerToRawData;
            throw new BadImageFormatException($"RVA 0x{rva:x} is in no section.");
        }
        uint U32(int off) => BitConverter.ToUInt32(image.AsSpan(off, 4));
        int ed = Offset(dir.RelativeVirtualAddress);
        uint names = U32(ed + 24), functions = U32(ed + 28), nameRvas = U32(ed + 32), ordinals = U32(ed + 36);
        for (int i = 0; i < names; i++)
        {
            int nameOff = Offset((int)U32(Offset((int)nameRvas) + i * 4));
            int end = Array.IndexOf(image, (byte)0, nameOff);
            if (end < 0 || Encoding.ASCII.GetString(image, nameOff, end - nameOff) != export) continue;
            ushort ordinal = BitConverter.ToUInt16(image.AsSpan(Offset((int)ordinals) + i * 2, 2));
            return U32(Offset((int)functions) + ordinal * 4);
        }
        return null;
    }

    static nint? RemoteModule(Process process, string dllPath)
    {
        process.Refresh();
        foreach (ProcessModule m in process.Modules)
        {
            using (m)
                if (string.Equals(m.FileName, dllPath, StringComparison.OrdinalIgnoreCase)) return m.BaseAddress;
        }
        return null;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint VirtualAllocEx(nint process, nint address, nuint size, uint type, uint protect);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool VirtualFreeEx(nint process, nint address, nuint size, uint type);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WriteProcessMemory(nint process, nint address, byte[] buffer, nuint size, out nuint written);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandleW(string name);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Ansi)]
    private static extern nint GetProcAddress(nint module, string name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint CreateRemoteThread(nint process, nint attributes, nuint stackSize, nint start, nint parameter, uint flags, out uint threadId);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(nint handle, uint milliseconds);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeThread(nint thread, out uint exitCode);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);
}
