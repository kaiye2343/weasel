using System.Runtime.InteropServices;
using System.Text;

// Same official C ABI used by the earlier isolated CandidateProbe and rime_learning_test.
// Pinned to the project's x64 librime 1.13.1; never attaches to the installed service.
internal static class NativeRime
{
    [StructLayout(LayoutKind.Sequential)] internal struct Traits
    {
        public int size;
        public IntPtr shared, user, name, code, version, app, modules;
        public int minlog;
        public IntPtr logs, prebuilt, staging;
    }
    [StructLayout(LayoutKind.Sequential)] internal struct Composition { public int length, cursor, start, end; public IntPtr preedit; }
    [StructLayout(LayoutKind.Sequential)] internal struct Menu { public int pageSize, pageNo, last, highlight, count; public IntPtr candidates, keys; }
    [StructLayout(LayoutKind.Sequential)] internal struct Candidate { public IntPtr text, comment, reserved; }
    [StructLayout(LayoutKind.Sequential)] internal struct Context { public int size; public Composition composition; public Menu menu; public IntPtr preview, labels; }
    // rime_api_1.13.1.h on x64: int data_size at 0, then 98 function pointers from offset 8;
    // get_shared_data_dir_s is index 90 (offset 728) and get_user_data_dir_s index 91 (offset 736).
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int MultiByteToWideChar(uint codePage, uint flags, byte[] bytes, int byteLen, [Out] char[]? wide, int wideLen);
    [DllImport("baseline_rime", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr rime_get_api();
    [DllImport("baseline_rime", CallingConvention = CallingConvention.Cdecl)] internal static extern void RimeSetup(ref Traits traits);
    [DllImport("baseline_rime", CallingConvention = CallingConvention.Cdecl)] internal static extern void RimeInitialize(ref Traits traits);
    [DllImport("baseline_rime", CallingConvention = CallingConvention.Cdecl)] internal static extern void RimeFinalize();
    [DllImport("baseline_rime", CallingConvention = CallingConvention.Cdecl)] internal static extern int RimeStartMaintenance(int full);
    [DllImport("baseline_rime", CallingConvention = CallingConvention.Cdecl)] internal static extern void RimeJoinMaintenanceThread();
    [DllImport("baseline_rime", CallingConvention = CallingConvention.Cdecl)] internal static extern UIntPtr RimeCreateSession();
    [DllImport("baseline_rime", CallingConvention = CallingConvention.Cdecl)] internal static extern int RimeSelectSchema(UIntPtr session, [MarshalAs(UnmanagedType.LPUTF8Str)] string schema);
    [DllImport("baseline_rime", CallingConvention = CallingConvention.Cdecl)] internal static extern void RimeSetOption(UIntPtr session, [MarshalAs(UnmanagedType.LPUTF8Str)] string option, int value);
    [DllImport("baseline_rime", CallingConvention = CallingConvention.Cdecl)] internal static extern int RimeProcessKey(UIntPtr session, int key, int mask);
    [DllImport("baseline_rime", CallingConvention = CallingConvention.Cdecl)] internal static extern int RimeGetContext(UIntPtr session, ref Context context);
    [DllImport("baseline_rime", CallingConvention = CallingConvention.Cdecl)] internal static extern int RimeFreeContext(ref Context context);
    [DllImport("baseline_rime", CallingConvention = CallingConvention.Cdecl)] internal static extern void RimeClearComposition(UIntPtr session);
    [DllImport("baseline_rime", CallingConvention = CallingConvention.Cdecl)] internal static extern int RimeDestroySession(UIntPtr session);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void GetUserDataDirDelegate(IntPtr buffer, nuint size);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr GetVersionDelegate();

    internal static string ReadVersion()
    {
        IntPtr api = rime_get_api();
        if (api == IntPtr.Zero) throw new InvalidOperationException("rime_get_api returned a null RimeApi pointer");
        int dataSize = Marshal.ReadInt32(api);
        if (4 + dataSize < 592) throw new InvalidOperationException($"RimeApi data_size {dataSize} cannot cover get_version at offset 584");
        IntPtr entry = Marshal.ReadIntPtr(api, 584);
        if (entry == IntPtr.Zero) throw new InvalidOperationException("RimeApi.get_version is missing at offset 584");
        return Marshal.PtrToStringUTF8(Marshal.GetDelegateForFunctionPointer<GetVersionDelegate>(entry)()) ?? "";
    }

    // setup runs once per process; its traits strings must outlive every session, exactly like
    // tests/rime_learning_test.cpp, so they are never freed.
    private static readonly List<IntPtr> s_setupAllocations = [];
    private static bool s_setupDone;

    internal static void VerifyAbiContracts()
    {
        void Expect(nint actual, int expected, string field)
        {
            if (actual != expected) throw new InvalidOperationException($"{field} is {actual}, expected {expected} for rime_api_1.13.1 on x64");
        }
        Expect(Marshal.SizeOf<Traits>(), 96, "RimeTraits size");
        Expect(Marshal.OffsetOf<Traits>(nameof(Traits.shared)), 8, "RimeTraits.shared_data_dir offset");
        Expect(Marshal.OffsetOf<Traits>(nameof(Traits.minlog)), 64, "RimeTraits.min_log_level offset");
        Expect(Marshal.OffsetOf<Traits>(nameof(Traits.logs)), 72, "RimeTraits.log_dir offset");
        Expect(Marshal.OffsetOf<Traits>(nameof(Traits.staging)), 88, "RimeTraits.staging_dir offset");
        Expect(Marshal.SizeOf<Composition>(), 24, "RimeComposition size");
        Expect(Marshal.SizeOf<Menu>(), 40, "RimeMenu size");
        Expect(Marshal.SizeOf<Candidate>(), 24, "RimeCandidate size");
        Expect(Marshal.SizeOf<Context>(), 88, "RimeContext size");
    }

    internal static string ReadUserDataDir()
    {
        IntPtr api = rime_get_api();
        if (api == IntPtr.Zero) throw new InvalidOperationException("rime_get_api returned a null RimeApi pointer");
        int dataSize = Marshal.ReadInt32(api);
        if (4 + dataSize < 744) throw new InvalidOperationException($"RimeApi data_size {dataSize} cannot cover get_user_data_dir_s at offset 736");
        IntPtr entry = Marshal.ReadIntPtr(api, 736);
        if (entry == IntPtr.Zero) throw new InvalidOperationException("RimeApi.get_user_data_dir_s is missing at offset 736");
        IntPtr buffer = Marshal.AllocHGlobal(4096);
        try
        {
            Marshal.Copy(new byte[4096], 0, buffer, 4096); // stays NUL-terminated even if the callee writes nothing
            Marshal.GetDelegateForFunctionPointer<GetUserDataDirDelegate>(entry)(buffer, 4096);
            int length = 0;
            while (length < 4096 && Marshal.ReadByte(buffer, length) != 0) length++;
            if (length == 0) return "";
            byte[] raw = new byte[length];
            Marshal.Copy(buffer, raw, 0, length);
            // librime 1.13.1 accepts UTF-8 in RimeTraits (u8path), whereas get_user_data_dir_s()
            // serializes std::filesystem::path::string() using CP_ACP on Windows. Try strict UTF-8
            // first (covers UTF-8 activeCodePage / ASCII), then strict CP_ACP without best-fit loss.
            try { return new UTF8Encoding(false, true).GetString(raw); }
            catch (DecoderFallbackException)
            {
                const uint MB_ERR_INVALID_CHARS = 0x00000008;
                int chars = MultiByteToWideChar(0, MB_ERR_INVALID_CHARS, raw, raw.Length, null, 0);
                if (chars <= 0) throw new InvalidOperationException("Failed to decode get_user_data_dir_s path with CP_ACP");
                char[] wide = new char[chars];
                if (MultiByteToWideChar(0, MB_ERR_INVALID_CHARS, raw, raw.Length, wide, chars) != chars)
                    throw new InvalidOperationException("Incomplete CP_ACP decode of get_user_data_dir_s path");
                return new string(wide, 0, chars);
            }
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    internal static string NormalizePath(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Replace('/', '\\')));

    private static void VerifyUserDataRoot(string expected, string actual)
    {
        int bytes = Encoding.UTF8.GetByteCount(actual);
        if (actual.Length == 0) throw new InvalidOperationException($"Rime user root isolation failed: get_user_data_dir_s returned an empty path ({bytes} UTF-8 bytes)");
        string want = NormalizePath(expected), got = NormalizePath(actual);
        if (got.Equals(want, StringComparison.OrdinalIgnoreCase)) return;
        string difference = got.Equals(want, StringComparison.Ordinal) ? "differs only by case" : "differs after normalization";
        throw new InvalidOperationException($"Rime user root isolation failed: get_user_data_dir_s returned {bytes} UTF-8 bytes and {difference}; the trial user directory was not honored");
    }

    private static void SetupOnce(string logDir)
    {
        if (s_setupDone) return;
        IntPtr Utf8(string text)
        {
            byte[] data = Encoding.UTF8.GetBytes(text + "\0"); IntPtr pointer = Marshal.AllocHGlobal(data.Length);
            s_setupAllocations.Add(pointer); Marshal.Copy(data, 0, pointer, data.Length); return pointer;
        }
        try
        {
            var traits = new Traits { size = Marshal.SizeOf<Traits>() - sizeof(int), app = Utf8("rime.synthetic_baseline"), minlog = 2, logs = Utf8(Path.GetFullPath(logDir)) };
            RimeSetup(ref traits);
        }
        catch
        {
            foreach (IntPtr pointer in s_setupAllocations) Marshal.FreeHGlobal(pointer);
            s_setupAllocations.Clear();
            throw;
        }
        s_setupDone = true;
    }

    internal static IDisposable Open(string shared, string user, bool setup = false)
    {
        if (setup) SetupOnce(user);
        var scope = new RimeScope();
        IntPtr Utf8(string text)
        {
            byte[] data = Encoding.UTF8.GetBytes(text + "\0"); IntPtr pointer = Marshal.AllocHGlobal(data.Length);
            scope.Allocations.Add(pointer); Marshal.Copy(data, 0, pointer, data.Length); return pointer;
        }
        try
        {
            var traits = new Traits { size = Marshal.SizeOf<Traits>() - sizeof(int), shared = Utf8(Path.GetFullPath(shared)), user = Utf8(Path.GetFullPath(user)), name = Utf8("Synthetic baseline"), code = Utf8("baseline"), version = Utf8("1"), app = Utf8("rime.synthetic_baseline"), minlog = 2, logs = Utf8(Path.GetFullPath(user)), prebuilt = Utf8(Path.GetFullPath(Path.Combine(shared, "build"))), staging = Utf8(Path.GetFullPath(Path.Combine(user, "build"))) };
            RimeInitialize(ref traits); scope.Initialized = true;
            VerifyUserDataRoot(user, ReadUserDataDir());
            return scope;
        }
        catch { scope.Dispose(); throw; }
    }
    sealed class RimeScope : IDisposable
    {
        internal readonly List<IntPtr> Allocations = [];
        internal bool Initialized;
        public void Dispose()
        {
            if (Initialized) { Initialized = false; RimeFinalize(); }
            foreach (var pointer in Allocations) Marshal.FreeHGlobal(pointer);
            Allocations.Clear();
        }
    }
}
