using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using YamlDotNet.RepresentationModel;

namespace Shorekeeper.Core;
public interface IRimeRunner { Task RunAsync(string operation, CancellationToken cancellation = default); }
public sealed class RimeOperationException(string operation, int exitCode) : IOException($"小狼毫操作未完成：{operation}，退出码{exitCode}。")
{
    public int ExitCode { get; } = exitCode;
}
public sealed class RimeProcess(string directory, TimeSpan? defaultTimeout = null) : IRimeRunner
{
    readonly TimeSpan timeout = defaultTimeout ?? TimeSpan.FromSeconds(60);
    public async Task RunAsync(string operation, CancellationToken cancellation = default)
    {
        if (operation is not ("sync" or "deploy" or "skin-reload" or "diagnostics" or "performance-start" or "performance-finish"))
            throw new ArgumentException("Unknown Rime operation");
        bool isServerOp = operation is "skin-reload" or "diagnostics" or "performance-start" or "performance-finish";
        string exe = Path.Combine(Path.GetFullPath(directory), isServerOp ? "WeaselServer.exe" : "WeaselDeployer.exe");
        if (!File.Exists(exe)) throw new FileNotFoundException("未找到小狼毫组件。", exe);
        var start = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = directory };
        start.ArgumentList.Add("/" + operation);
        using var process = Process.Start(start) ?? throw new IOException("无法启动小狼毫工具。");
        using var timeoutCts = new CancellationTokenSource(timeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellation, timeoutCts.Token);
        try { await process.WaitForExitAsync(linkedCts.Token); }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            if (timeoutCts.IsCancellationRequested && !cancellation.IsCancellationRequested)
                throw new IOException($"小狼毫操作超时（>{timeout.TotalSeconds:0}秒）：{operation}。");
            throw new IOException("等待已取消；请确认官方工具是否仍在运行，再重试。");
        }
        if (process.ExitCode != 0) throw new RimeOperationException(operation, process.ExitCode);
    }
}
public sealed record DiagnosticsBuildHealth(
    bool DefaultBuildExists,
    bool WeaselBuildExists,
    bool StaleDeployDetected,
    IReadOnlyList<string> EnabledSchemas,
    IReadOnlyList<string> MissingSchemas,
    IReadOnlyList<string> MissingPrisms,
    string? InspectionError);

public static class RimeSnapshots
{
    public static void RequireDefaultSyncDirectory(string root)
    {
        var yaml = new YamlStream(); using var reader = File.OpenText(Path.Combine(root, "installation.yaml")); yaml.Load(reader);
        var map = (YamlMappingNode)yaml.Documents[0].RootNode;
        if (map.Children.TryGetValue("sync_dir", out var value) && value is YamlScalarNode scalar && !string.IsNullOrWhiteSpace(scalar.Value) &&
            !Path.GetFullPath(scalar.Value, root).TrimEnd(Path.DirectorySeparatorChar).Equals(Path.Combine(Path.GetFullPath(root), "sync"), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("当前工具尚不支持自定义 sync_dir；请使用默认用户目录下的 sync 文件夹，避免读取错误快照。");
    }
    public static string InstallationId(string root)
    {
        var yaml = new YamlStream(); using var reader = File.OpenText(Path.Combine(root, "installation.yaml")); yaml.Load(reader);
        var map = (YamlMappingNode)yaml.Documents[0].RootNode;
        string id = ((YamlScalarNode)map.Children["installation_id"]).Value ?? "";
        if (!SkinStore.IsId(id)) throw new InvalidDataException("installation_id格式不受支持。"); return id;
    }
    public static string BackupAll(string root)
    {
        RequireDefaultSyncDirectory(root);
        string backup = Path.Combine(root, "backups", "shorekeeper-sync", DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fffffff"));
        Directory.CreateDirectory(backup);
        string sync = Path.Combine(root, "sync");
        if (Directory.Exists(sync)) foreach (string file in Directory.EnumerateFiles(sync, "*.userdb.txt", SearchOption.AllDirectories))
        {
            string dest = Path.Combine(backup, Path.GetRelativePath(sync, file)); Directory.CreateDirectory(Path.GetDirectoryName(dest)!); File.Copy(file, dest);
        }
        return backup;
    }
    public static async Task BackupProfileAsync(string root, string id, string destination, IRimeRunner runner)
    {
        RimeProfiles.ValidateId(id); if (File.Exists(destination)) throw new IOException("备份目标已存在。");
        RequireDefaultSyncDirectory(root);
        await runner.RunAsync("sync");
        using var zip = ZipFile.Open(destination, ZipArchiveMode.Create);
        foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.TopDirectoryOnly))
            if (Path.GetFileName(file) is var name && (name.StartsWith("wanxiang_" + id + ".") || name == id + ".dict.yaml" || name.StartsWith("shortcuts_" + id + "."))) zip.CreateEntryFromFile(file, "config/" + name);
        foreach (string file in Directory.EnumerateFiles(Path.Combine(root, "sync"), "*.userdb.txt", SearchOption.AllDirectories))
        {
            string name = Path.GetFileName(file);
            if (new[] { "wanxiang_", "en_", "zc_", "context_reorder_", "sequence_", "stats_" }.Any(prefix => name == prefix + id + ".userdb.txt"))
                zip.CreateEntryFromFile(file, "sync/" + Path.GetRelativePath(Path.Combine(root, "sync"), file).Replace('\\', '/'));
        }
    }
    public static async Task RestoreProfileAsync(string root, string archive, IRimeRunner runner, Action? onConfigWritten = null, Action? onDeployed = null)
    {
        if (new FileInfo(archive).Length > SkinStore.MaxArchiveBytes) throw new InvalidDataException("备份压缩包过大。");
        BackupAll(root); var config = new RimeProfiles(root);
        using var zip = ZipFile.OpenRead(archive);
        if (zip.Entries.Count > 256) throw new InvalidDataException("备份文件过多。");
        var staged = new List<(string Target, string Text)>(); long bytes = 0;
        foreach (var entry in zip.Entries)
        {
            bytes += entry.Length; if (bytes > SkinStore.MaxExpandedBytes) throw new InvalidDataException("备份过大。");
            string rel = entry.FullName;
            if (rel.StartsWith("config/")) rel = rel[7..];
            else if (!rel.StartsWith("sync/") || !rel.EndsWith(".userdb.txt")) throw new InvalidDataException("备份路径无效。");
            if (!rel.StartsWith("sync/") && (!RegexName(Path.GetFileName(rel)) || rel.Contains('/'))) throw new InvalidDataException("配置备份无效。");
            string target = SkinStore.ResolveAsset(root, rel);
            using var reader = new StreamReader(entry.Open()); staged.Add((target, await reader.ReadToEndAsync()));
        }
        config.WriteBatchBackedUp(staged.ToDictionary(f => f.Target, f => f.Text, StringComparer.OrdinalIgnoreCase));
        onConfigWritten?.Invoke();
        await runner.RunAsync("deploy");
        onDeployed?.Invoke();
        await runner.RunAsync("sync");
    }
    static bool RegexName(string name) => System.Text.RegularExpressions.Regex.IsMatch(name, "^((wanxiang|shortcuts)_[a-z0-9_]+\\.(schema|custom)\\.yaml|[a-z0-9_]+\\.dict\\.yaml|shortcuts_[a-z0-9_]+\\.txt)$");

    public static DiagnosticsBuildHealth InspectBuildHealth(string root)
    {
        string fullRoot = Path.GetFullPath(root);
        string buildDir = Path.Combine(fullRoot, "build");
        string defaultBuild = Path.Combine(buildDir, "default.yaml");
        string weaselBuild = Path.Combine(buildDir, "weasel.yaml");
        bool defaultExists = File.Exists(defaultBuild);
        bool weaselExists = File.Exists(weaselBuild);
        bool stale = !defaultExists;
        if (defaultExists && Directory.Exists(fullRoot))
        {
            DateTime buildTime = File.GetLastWriteTimeUtc(defaultBuild).AddSeconds(1);
            foreach (string file in Directory.EnumerateFiles(fullRoot, "*.yaml", SearchOption.TopDirectoryOnly))
            {
                string name = Path.GetFileName(file);
                if (name is "user.yaml" or "installation.yaml") continue;
                if ((name.EndsWith(".custom.yaml", StringComparison.OrdinalIgnoreCase) ||
                     name.EndsWith(".schema.yaml", StringComparison.OrdinalIgnoreCase)) &&
                    File.GetLastWriteTimeUtc(file) > buildTime)
                {
                    stale = true;
                    break;
                }
            }
        }
        var enabled = new List<string>();
        var missingSchemas = new List<string>();
        var missingPrisms = new List<string>();
        string? error = null;
        try
        {
            foreach (var schema in new RimeSettings(fullRoot).Schemas().Where(s => s.Enabled))
            {
                enabled.Add(schema.Id);
                string builtSchema = Path.Combine(buildDir, schema.Id + ".schema.yaml");
                if (!File.Exists(builtSchema)) missingSchemas.Add(schema.Id);
                string prism = Path.Combine(buildDir, schema.Id + ".prism.bin");
                if (!File.Exists(prism)) missingPrisms.Add(schema.Id);
            }
        }
        catch (Exception ex) { error = ex.Message; }
        return new(defaultExists, weaselExists, stale, enabled, missingSchemas, missingPrisms, error);
    }

    public static string CollectDiagnostics(string root, string storage, bool runtimeCaptured = false, bool redactPaths = false, string? tempLogsOverride = null)
    {
        string fullRoot = Path.GetFullPath(root);
        string fullStorage = Path.GetFullPath(storage);
        string directory = Path.Combine(fullStorage, "diagnostics", DateTime.Now.ToString("yyyyMMdd-HHmmss-fffffff"));
        Directory.CreateDirectory(directory);
        string MaybeRedact(string? value) => value == null ? "" : redactPaths ? SkinDiagnostics.RedactText(value, fullRoot, fullStorage) : value;

        var liveServerPids = new HashSet<int>();
        var metadata = new List<object>();
        foreach (var process in Process.GetProcessesByName("WeaselServer"))
        {
            using (process)
            {
                liveServerPids.Add(process.Id);
                try
                {
                    var (isElevated, integrity) = SkinDiagnostics.QueryProcessSecurity(process.Id);
                    string? exePath = process.MainModule?.FileName;
                    metadata.Add(new
                    {
                        process.Id,
                        process.StartTime,
                        Executable = exePath == null ? null : MaybeRedact(exePath),
                        Version = process.MainModule?.FileVersionInfo.FileVersion,
                        IsElevated = isElevated,
                        Integrity = integrity
                    });
                }
                catch
                {
                    var (isElevated, integrity) = SkinDiagnostics.QueryProcessSecurity(process.Id);
                    metadata.Add(new { process.Id, Access = "unavailable", IsElevated = isElevated, Integrity = integrity });
                }
            }
        }
        SkinJson.WriteAtomic(Path.Combine(directory, "processes.json"), metadata);

        string? rootFinal = SkinDiagnostics.ResolveFinalPath(fullRoot);
        string? storageFinal = SkinDiagnostics.ResolveFinalPath(fullStorage);
        SkinJson.WriteAtomic(Path.Combine(directory, "paths.json"), new
        {
            RimeRootLogical = MaybeRedact(fullRoot),
            RimeRootPhysical = rootFinal == null ? null : MaybeRedact(rootFinal),
            StorageRootLogical = MaybeRedact(fullStorage),
            StorageRootPhysical = storageFinal == null ? null : MaybeRedact(storageFinal)
        });

        bool runtimeVerified = false;
        string runtime = Path.Combine(fullStorage, "runtime.json");
        if (runtimeCaptured && File.Exists(runtime))
        {
            try
            {
                string rawRuntime = File.ReadAllText(runtime, Encoding.UTF8);
                using var doc = JsonDocument.Parse(rawRuntime);
                int pid = doc.RootElement.TryGetProperty("pid", out var pidProp) && pidProp.TryGetInt32(out int p) ? p : 0;
                long capturedMs = doc.RootElement.TryGetProperty("capturedAtUnixMs", out var tsProp) && tsProp.TryGetInt64(out long ts) ? ts : 0;
                long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                runtimeVerified = pid > 0 && liveServerPids.Contains(pid) && Math.Abs(nowMs - capturedMs) <= 120_000;
                string outRuntime = redactPaths ? SkinDiagnostics.RedactJson(rawRuntime, fullRoot, fullStorage) : rawRuntime;
                File.WriteAllText(Path.Combine(directory, "runtime.json"), outRuntime, new UTF8Encoding(false));
            }
            catch
            {
                if (redactPaths)
                    File.WriteAllText(Path.Combine(directory, "runtime.json"), MaybeRedact(File.ReadAllText(runtime, Encoding.UTF8)), new UTF8Encoding(false));
                else
                    File.Copy(runtime, Path.Combine(directory, "runtime.json"), true);
            }
        }

        bool perfIncluded = false;
        string perfSample = Path.Combine(fullStorage, "performance-sample.json");
        if (File.Exists(perfSample))
        {
            string rawPerf = File.ReadAllText(perfSample, Encoding.UTF8);
            string outPerf = redactPaths ? SkinDiagnostics.RedactJson(rawPerf, fullRoot, fullStorage) : rawPerf;
            File.WriteAllText(Path.Combine(directory, "performance-sample.json"), outPerf, new UTF8Encoding(false));
            perfIncluded = true;
        }

        var buildHealth = InspectBuildHealth(fullRoot);
        SkinJson.WriteAtomic(Path.Combine(directory, "build-health.json"), buildHealth);
        SkinJson.WriteAtomic(Path.Combine(directory, "capture-status.json"), new
        {
            RuntimeCaptured = runtimeCaptured,
            RuntimeVerified = runtimeVerified,
            PerformanceSampleIncluded = perfIncluded,
            Redacted = redactPaths,
            CapturedAtUtc = DateTime.UtcNow
        });

        var hashes = new Dictionary<string, string>();
        foreach (string rel in new[] { "installation.yaml", "user.yaml", "default.custom.yaml", "weasel.custom.yaml", "build/default.yaml", "build/weasel.yaml" })
        {
            string file = Path.Combine(fullRoot, rel); if (!File.Exists(file)) continue;
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            byte[] rawBytes = ms.ToArray();
            hashes[rel] = Convert.ToHexString(SHA256.HashData(rawBytes));
            string copyDest = Path.Combine(directory, rel.Replace('/', '_'));
            if (redactPaths)
                File.WriteAllText(copyDest, MaybeRedact(Encoding.UTF8.GetString(rawBytes)), new UTF8Encoding(false));
            else
                File.WriteAllBytes(copyDest, rawBytes);
        }

        string logs = tempLogsOverride ?? Path.Combine(Path.GetTempPath(), "rime.weasel");
        const int maxLogTailBytes = 2 * 1024 * 1024;
        if (Directory.Exists(logs))
        {
            foreach (var file in new DirectoryInfo(logs).EnumerateFiles()
                .Where(f => (f.Attributes & FileAttributes.ReparsePoint) == 0)
                .OrderByDescending(f => f.LastWriteTimeUtc).Take(20))
            {
                try
                {
                    using var input = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    long len = input.Length;
                    if (len > maxLogTailBytes) input.Seek(len - maxLogTailBytes, SeekOrigin.Begin);
                    using var ms = new MemoryStream();
                    byte[] buf = new byte[8192]; int remaining = maxLogTailBytes, read;
                    while (remaining > 0 && (read = input.Read(buf, 0, Math.Min(remaining, buf.Length))) > 0)
                    { ms.Write(buf, 0, read); remaining -= read; }
                    string destFile = Path.Combine(directory, file.Name);
                    if (redactPaths)
                        File.WriteAllText(destFile, MaybeRedact(Encoding.UTF8.GetString(ms.ToArray())), new UTF8Encoding(false));
                    else
                        File.WriteAllBytes(destFile, ms.ToArray());
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        SkinJson.WriteAtomic(Path.Combine(directory, "config-hashes.json"), hashes);
        SkinDiagnostics.Collect(fullStorage, directory, redactPaths);
        return directory;
    }
}
