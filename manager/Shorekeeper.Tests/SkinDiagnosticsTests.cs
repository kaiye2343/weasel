using System.Text;
using System.Text.Json;
using Shorekeeper.Core;

static class SkinDiagnosticsTests
{
    public static void Run(string temp, Action<bool, string> check)
    {
        string first = Path.Combine(temp, "desktop-logs"), second = Path.Combine(temp, "container-logs"), target = Path.Combine(temp, "copied-logs");
        Directory.CreateDirectory(first); Directory.CreateDirectory(second);
        File.WriteAllText(Path.Combine(first, "render-123.log"), "desktop");
        File.WriteAllText(Path.Combine(second, "render-123.log"), "container");
        File.WriteAllText(Path.Combine(second, "presentation-123.log.previous"), "previous");
        File.WriteAllText(Path.Combine(second, "render-secret.log"), "not a renderer log");
        File.WriteAllBytes(Path.Combine(second, "render-124.log"), new byte[512 * 1024 + 1]);
        SkinDiagnostics.CopyRenderLogs([first, second, first], target);
        var logs = Directory.GetFiles(target, "*.log*");
        check(logs.Length == 3, "diagnostics collect desktop and container logs without filename collisions");
        check(logs.Select(File.ReadAllText).ToHashSet().SetEquals(["desktop", "container", "previous"]), "diagnostics retain rotations and reject unknown or oversized logs");
        var roots = SkinDiagnostics.PackageLogDirectories(temp, "Example.Search_123");
        check(roots.Count == 3 && roots[0].Contains(Path.Combine("Packages", "Example.Search_123", "AC")), "diagnostics resolve package paths without hardcoded search package");
        check(SkinDiagnostics.PackageLogDirectories(temp, "../escape").Count == 0, "diagnostics reject unsafe package identifiers");

        // PR 13: locked active log tail capture, path redaction, build-health inspection, and C1c sample inclusion
        string diagRoot = Path.Combine(temp, "diag-rime-root");
        string diagStorage = Path.Combine(temp, "diag-skin-storage");
        string diagTempLogs = Path.Combine(temp, "diag-temp-logs");
        Directory.CreateDirectory(Path.Combine(diagRoot, "build"));
        Directory.CreateDirectory(Path.Combine(diagStorage, "render-logs"));
        Directory.CreateDirectory(diagTempLogs);

        File.WriteAllText(Path.Combine(diagRoot, "default.yaml"), "schema_list:\n  - schema: wanxiang\n  - schema: missing_schema\n");
        File.WriteAllText(Path.Combine(diagRoot, "wanxiang.schema.yaml"), "schema:\n  schema_id: wanxiang\n  name: 万象\n");
        File.WriteAllText(Path.Combine(diagRoot, "installation.yaml"), $"installation_id: test_box\nsync_dir: '{diagRoot}\\sync'\n");
        File.WriteAllText(Path.Combine(diagRoot, "build", "default.yaml"), "schema_list:\n  - schema: wanxiang\n");
        File.WriteAllText(Path.Combine(diagRoot, "build", "wanxiang.schema.yaml"), "schema:\n  schema_id: wanxiang\n");
        File.WriteAllBytes(Path.Combine(diagRoot, "build", "wanxiang.prism.bin"), [1, 2, 3, 4]);
        File.SetLastWriteTimeUtc(Path.Combine(diagRoot, "build", "default.yaml"), DateTime.UtcNow.AddMinutes(-10));
        File.WriteAllText(Path.Combine(diagRoot, "default.custom.yaml"), "patch:\n  menu/page_size: 6\n  schema_list:\n    - schema: wanxiang\n    - schema: missing_schema\n");

        File.WriteAllText(Path.Combine(diagStorage, "runtime.json"),
            JsonSerializer.Serialize(new { schemaVersion = 1, pid = 99999999, capturedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), userDataDirectory = diagRoot }));
        File.WriteAllText(Path.Combine(diagStorage, "performance-sample.json"),
            "{\"schemaVersion\":1,\"scenarioId\":\"c1c.bounded.server\",\"stages\":{},\"counters\":{\"frame_submit\":12}}");
        File.WriteAllText(Path.Combine(diagStorage, "render-logs", "render-42.log"), $"loaded from {diagStorage}\\cache\\abc.png\n");

        // Hold an active log file open with FileAccess.Write and FileShare.Read (simulating glog / active server log)
        // and exceed 2 MiB to verify tail-bounded shared read.
        string activeLogPath = Path.Combine(diagTempLogs, "rime.weasel.INFO.log");
        using var activeWriter = new FileStream(activeLogPath, FileMode.Create, FileAccess.Write, FileShare.Read);
        byte[] prefix = new byte[2 * 1024 * 1024 + 256];
        Array.Fill(prefix, (byte)'A');
        activeWriter.Write(prefix);
        byte[] tailLine = Encoding.UTF8.GetBytes($"\nACTIVE_TAIL root={diagRoot}\n");
        activeWriter.Write(tailLine);
        activeWriter.Flush();

        string collected = RimeSnapshots.CollectDiagnostics(diagRoot, diagStorage, runtimeCaptured: true, redactPaths: true, tempLogsOverride: diagTempLogs);
        string copiedActiveLog = Path.Combine(collected, "rime.weasel.INFO.log");
        check(File.Exists(copiedActiveLog), "CollectDiagnostics captures active write-locked Rime log via FileShare.ReadWrite");
        string copiedLogText = File.ReadAllText(copiedActiveLog, Encoding.UTF8);
        check(copiedLogText.Contains("ACTIVE_TAIL root=<RIME_USER_DIR>") && !copiedLogText.Contains(diagRoot, StringComparison.OrdinalIgnoreCase),
            "active log tail is bounded to 2MiB and scrubs Rime user directory path");

        string copiedRuntime = File.ReadAllText(Path.Combine(collected, "runtime.json"), Encoding.UTF8);
        check(copiedRuntime.Contains("<RIME_USER_DIR>") && !copiedRuntime.Contains(diagRoot, StringComparison.OrdinalIgnoreCase),
            "redacted runtime.json scrubs userDataDirectory");

        using var statusDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(collected, "capture-status.json"), Encoding.UTF8));
        check(statusDoc.RootElement.GetProperty("runtimeCaptured").GetBoolean() &&
              !statusDoc.RootElement.GetProperty("runtimeVerified").GetBoolean() &&
              statusDoc.RootElement.GetProperty("performanceSampleIncluded").GetBoolean() &&
              statusDoc.RootElement.GetProperty("redacted").GetBoolean(),
            "capture-status distinguishes unverified fake pid from live server and records C1c performance sample");
        check(File.Exists(Path.Combine(collected, "performance-sample.json")), "C1c bounded performance sample is exported into diagnostics bundle");

        using var healthDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(collected, "build-health.json"), Encoding.UTF8));
        check(healthDoc.RootElement.GetProperty("defaultBuildExists").GetBoolean() &&
              !healthDoc.RootElement.GetProperty("weaselBuildExists").GetBoolean() &&
              healthDoc.RootElement.GetProperty("staleDeployDetected").GetBoolean(),
            "build-health detects missing weasel.yaml and stale custom.yaml newer than build/default.yaml");
        var missingSchemas = healthDoc.RootElement.GetProperty("missingSchemas").EnumerateArray().Select(e => e.GetString()).ToList();
        check(missingSchemas.Contains("missing_schema") && !missingSchemas.Contains("wanxiang"),
            "build-health pinpoints enabled schemas missing compiled build artifacts");
    }
}
