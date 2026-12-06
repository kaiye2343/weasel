using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace Shorekeeper.Core;

public static class SkinDiagnostics
{
    static readonly Regex LogName = new("^(render|presentation)-[0-9]+\\.log(\\.previous)?$", RegexOptions.CultureInvariant);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(nint handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern int GetPackageFamilyName(SafeProcessHandle process, ref uint count, StringBuilder? name);
    [DllImport("shell32.dll")]
    static extern int SHGetKnownFolderPath(in Guid folder, uint flags, nint token, out nint path);
    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool OpenProcessToken(SafeProcessHandle processHandle, uint desiredAccess, out nint tokenHandle);
    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool GetTokenInformation(nint tokenHandle, int tokenInformationClass, nint tokenInformation, int tokenInformationLength, out int returnLength);
    [DllImport("advapi32.dll")]
    static extern nint GetSidSubAuthorityCount(nint pSid);
    [DllImport("advapi32.dll")]
    static extern nint GetSidSubAuthority(nint pSid, uint nSubAuthority);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string fileName, uint desiredAccess, uint shareMode, nint securityAttributes, uint creationDisposition, uint flagsAndAttributes, nint templateFile);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetFinalPathNameByHandleW(SafeFileHandle hFile, StringBuilder filePath, uint cchFilePath, uint dwFlags);

    public static string RedactText(string text, string? rimeRoot = null, string? storageRoot = null)
    {
        if (string.IsNullOrEmpty(text)) return text;
        var pairs = new List<(string Raw, string Token)>();
        void AddRoot(string? raw, string token)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            string full = Path.GetFullPath(raw).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (full.Length < 4) return;
            pairs.Add((full, token));
            pairs.Add((full.Replace('\\', '/'), token));
            pairs.Add((full.Replace("\\", "\\\\"), token));
        }
        AddRoot(rimeRoot, "<RIME_USER_DIR>");
        AddRoot(storageRoot, "<SKIN_DATA_ROOT>");
        AddRoot(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "<LOCALAPPDATA>");
        AddRoot(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "<APPDATA>");
        AddRoot(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "<USER_PROFILE>");
        string result = text;
        foreach (var (raw, token) in pairs.OrderByDescending(p => p.Raw.Length))
            result = result.Replace(raw, token, StringComparison.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(Environment.UserName) && Environment.UserName.Length >= 2)
            result = result.Replace(Environment.UserName, "<USER>", StringComparison.OrdinalIgnoreCase);
        return result;
    }

    public static string RedactJson(string rawJson, string? rimeRoot = null, string? storageRoot = null)
    {
        if (string.IsNullOrEmpty(rawJson)) return rawJson;
        try
        {
            var rootNode = JsonNode.Parse(rawJson);
            if (rootNode == null) return RedactText(rawJson, rimeRoot, storageRoot);
            static JsonNode? Walk(JsonNode? node, string? rime, string? storage)
            {
                switch (node)
                {
                    case JsonObject obj:
                        var copyObj = new JsonObject();
                        foreach (var kv in obj)
                            copyObj[RedactText(kv.Key, rime, storage)] = Walk(kv.Value?.DeepClone(), rime, storage);
                        return copyObj;
                    case JsonArray arr:
                        var copyArr = new JsonArray();
                        foreach (var item in arr)
                            copyArr.Add(Walk(item?.DeepClone(), rime, storage));
                        return copyArr;
                    case JsonValue val when val.TryGetValue<string>(out var str):
                        return JsonValue.Create(RedactText(str, rime, storage));
                    default:
                        return node?.DeepClone();
                }
            }
            var redactedNode = Walk(rootNode, rimeRoot, storageRoot);
            return redactedNode?.ToJsonString(new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            }) ?? RedactText(rawJson, rimeRoot, storageRoot);
        }
        catch
        {
            return RedactText(rawJson, rimeRoot, storageRoot);
        }
    }

    public static string? ResolveFinalPath(string path)
    {
        if (!OperatingSystem.IsWindows() || (!Directory.Exists(path) && !File.Exists(path))) return null;
        try
        {
            // FILE_FLAG_BACKUP_SEMANTICS (0x02000000) allows opening directories for handle path query.
            using var handle = CreateFileW(path, 0, 7, 0, 3, 0x02000000, 0);
            if (handle.IsInvalid) return null;
            var sb = new StringBuilder(1024);
            uint len = GetFinalPathNameByHandleW(handle, sb, (uint)sb.Capacity, 0);
            if (len > sb.Capacity)
            {
                sb.EnsureCapacity((int)len + 1);
                len = GetFinalPathNameByHandleW(handle, sb, (uint)sb.Capacity, 0);
            }
            if (len == 0) return null;
            string resolved = sb.ToString();
            return resolved.StartsWith(@"\\?\", StringComparison.Ordinal) ? resolved[4..] : resolved;
        }
        catch { return null; }
    }

    public static (bool? IsElevated, string Integrity) QueryProcessSecurity(int pid)
    {
        if (!OperatingSystem.IsWindows()) return (null, "Unknown");
        try
        {
            using var process = OpenProcess(0x1000, false, pid);
            if (process.IsInvalid || !OpenProcessToken(process, 0x0008, out nint token) || token == 0)
                return (null, "Unavailable");
            try
            {
                bool? elevated = null;
                nint elevBuf = Marshal.AllocHGlobal(4);
                try
                {
                    if (GetTokenInformation(token, 20, elevBuf, 4, out _))
                        elevated = Marshal.ReadInt32(elevBuf) != 0;
                }
                finally { Marshal.FreeHGlobal(elevBuf); }

                string integrity = "Unknown";
                GetTokenInformation(token, 25, 0, 0, out int needed);
                if (needed is > 0 and < 4096)
                {
                    nint ilBuf = Marshal.AllocHGlobal(needed);
                    try
                    {
                        if (GetTokenInformation(token, 25, ilBuf, needed, out _))
                        {
                            nint sid = Marshal.ReadIntPtr(ilBuf);
                            if (sid != 0)
                            {
                                byte count = Marshal.ReadByte(GetSidSubAuthorityCount(sid));
                                if (count > 0)
                                {
                                    uint rid = (uint)Marshal.ReadInt32(GetSidSubAuthority(sid, (uint)(count - 1)));
                                    integrity = rid < 0x1000 ? "Untrusted"
                                        : rid < 0x2000 ? "Low"
                                        : rid < 0x3000 ? "Medium"
                                        : rid < 0x4000 ? "High"
                                        : "System";
                                }
                            }
                        }
                    }
                    finally { Marshal.FreeHGlobal(ilBuf); }
                }
                return (elevated, integrity);
            }
            finally { CloseHandle(token); }
        }
        catch { return (null, "Unavailable"); }
    }

    public static IReadOnlyList<string> PackageLogDirectories(string local, string family)
    {
        if (string.IsNullOrWhiteSpace(family) || family.IndexOfAny(['/', '\\', ':']) >= 0 || family is "." or "..") return [];
        string package = Path.Combine(local, "Packages", family);
        return [Path.Combine(package, "AC", "ShorekeeperWeasel", "render-logs"),
            Path.Combine(package, "LocalCache", "Local", "ShorekeeperWeasel", "render-logs"),
            Path.Combine(package, "LocalState", "ShorekeeperWeasel", "render-logs")];
    }

    public static void Collect(string storage, string destination, bool redactPaths = false)
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.Combine(storage, "render-logs") };
        var processes = new List<object>();
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (OperatingSystem.IsWindows())
        {
            Guid folder = new("F1B32785-6FBA-4FCF-9D55-7B8E7F157091");
            if (SHGetKnownFolderPath(in folder, 0x10000, 0, out nint path) >= 0)
                try { local = Marshal.PtrToStringUni(path) ?? local; } finally { Marshal.FreeCoTaskMem(path); }
        }
        var ids = new HashSet<int>();
        foreach (string name in new[] { "WeaselServer", "SearchHost", "StartMenuExperienceHost", "TextInputHost", "ShellExperienceHost" })
            foreach (var process in Process.GetProcessesByName(name))
                using (process) ids.Add(process.Id);
        string desktopLogs = Path.Combine(storage, "render-logs");
        if (Directory.Exists(desktopLogs))
            foreach (string file in Directory.EnumerateFiles(desktopLogs).Take(128))
                if (LogName.IsMatch(Path.GetFileName(file)) && int.TryParse(Path.GetFileName(file).Split('-')[1].Split('.')[0], out int pid)) ids.Add(pid);
        foreach (int pid in ids.Take(64))
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                string? family = null;
                int packageResult = 0;
                if (OperatingSystem.IsWindows())
                {
                    using var handle = OpenProcess(0x1000, false, pid);
                    if (handle.IsInvalid) packageResult = Marshal.GetLastWin32Error();
                    else
                    {
                        uint length = 0;
                        packageResult = GetPackageFamilyName(handle, ref length, null);
                        if (packageResult == 122 && length is > 0 and < 4096)
                        {
                            var value = new StringBuilder((int)length);
                            packageResult = GetPackageFamilyName(handle, ref length, value);
                            if (packageResult == 0) family = value.ToString();
                        }
                    }
                }
                if (family != null) foreach (string root in PackageLogDirectories(local, family)) roots.Add(root);
                var (isElevated, integrity) = QueryProcessSecurity(pid);
                processes.Add(new { Pid = pid, Name = process.ProcessName, Started = process.StartTime, Package = family, PackageResult = packageResult, IsElevated = isElevated, Integrity = integrity });
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            { processes.Add(new { Pid = pid, Access = "unavailable" }); }
        }
        SkinJson.WriteAtomic(Path.Combine(destination, "skin-hosts.json"), processes);
        CopyRenderLogs(roots, Path.Combine(destination, "skin-render-logs"), redactPaths, storage);
    }

    public static void CopyRenderLogs(IEnumerable<string> roots, string destination, bool redactPaths = false, string? storageRoot = null)
    {
        Directory.CreateDirectory(destination);
        var records = new List<object>();
        int count = 0;
        foreach (string root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string reportedSource = redactPaths ? RedactText(root, null, storageRoot) : root;
            try
            {
                if (!Directory.Exists(root)) continue;
                foreach (var file in new DirectoryInfo(root).EnumerateFiles().Where(f => LogName.IsMatch(f.Name))
                    .OrderByDescending(f => f.LastWriteTimeUtc).Take(12))
                {
                    if (count >= 64) break;
                    if (file.Length > 512 * 1024 || (file.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    string name = $"{count++:D2}-{file.Name}";
                    using var input = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var memory = new MemoryStream();
                    byte[] buffer = new byte[8192]; int remaining = 512 * 1024, read;
                    while (remaining > 0 && (read = input.Read(buffer, 0, Math.Min(remaining, buffer.Length))) > 0)
                    { memory.Write(buffer, 0, read); remaining -= read; }
                    string destPath = Path.Combine(destination, name);
                    if (redactPaths)
                    {
                        string content = Encoding.UTF8.GetString(memory.ToArray());
                        File.WriteAllText(destPath, RedactText(content, null, storageRoot), new UTF8Encoding(false));
                    }
                    else
                    {
                        File.WriteAllBytes(destPath, memory.ToArray());
                    }
                    records.Add(new { Source = reportedSource, File = file.Name, Copy = name });
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { records.Add(new { Source = reportedSource, Access = "unavailable" }); }
        }
        SkinJson.WriteAtomic(Path.Combine(destination, "sources.json"), records);
    }
}
