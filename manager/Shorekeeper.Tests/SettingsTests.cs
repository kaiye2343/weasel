using Shorekeeper.Core;

static class SettingsTests
{
    public static void Run(string temp, Action<bool, string> check, Action<Action, string> reject)
    {
        string root = Path.Combine(temp, "generic"); Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "default.yaml"), "menu:\n  page_size: 5\nascii_composer:\n  switch_key:\n    Shift_L: inline_ascii\nschema_list:\n  - schema: plain\n  - schema: missing\n");
        File.WriteAllText(Path.Combine(root, "default.custom.yaml"), "patch:\n  menu:\n    page_size: 7\n  ascii_composer/switch_key:\n    Shift_L: commit_text\n    Shift_R: noop\n  unknown: keep\n");
        File.WriteAllText(Path.Combine(root, "plain.schema.yaml"), "schema:\n  schema_id: plain\n  name: 普通方案\n  dependencies: [dependency]\nmenu:\n  page_size: 6\n");
        File.WriteAllText(Path.Combine(root, "plain.custom.yaml"), "patch:\n  unrelated: stable\n");
        var service = new RimeSettings(root);
        var count = RimeSettings.Definitions.Single(d => d.Key == "menu/page_size");
        var shift = RimeSettings.Definitions.Single(d => d.Key.EndsWith("Shift_L"));
        check(service.Read(count, null).Value == "7" && service.Read(count, null).Source == "default.custom.yaml", "nested patch value and source");
        check(service.Read(shift, null).Value == "commit_text", "mixed flat and nested patch read");
        check(service.Read(count, "plain").Value == "6", "scheme overrides global default");
        string before = File.ReadAllText(Path.Combine(root, "default.custom.yaml"));
        var plan = service.Preview(null, [(count, "9"), (shift, "noop")]);
        check(File.ReadAllText(Path.Combine(root, "default.custom.yaml")) == before, "preview does not mutate configuration");
        string backup = plan.Save(root);
        string after = File.ReadAllText(Path.Combine(root, "default.custom.yaml"));
        check(after.Contains("unknown: keep") && after.Contains("Shift_R: noop") && service.Read(shift, null).Value == "noop", "targeted patch preserves siblings and unknown nodes");
        check(File.Exists(Path.Combine(backup, "changes.json")), "save creates reviewed change record");
        RimeSettings.Restore(root, backup); check(File.ReadAllText(Path.Combine(root, "default.custom.yaml")) == before, "configuration restore exact original bytes");
        var horizontal = RimeSettings.Definitions.Single(d => d.WeaselOnly);
        var newFilePlan = new RimeSettings(root).Preview(null, [(horizontal, "true")]);
        string newFileBackup = newFilePlan.Save(root);
        var restorePlan = RimeSettings.PreviewRestore(root, newFileBackup);
        check(restorePlan.Changes.Single().After == null && File.Exists(Path.Combine(root, "weasel.custom.yaml")), "restore previews removal of newly created file without deleting");
        restorePlan.Save(root); check(!File.Exists(Path.Combine(root, "weasel.custom.yaml")), "confirmed first-save restore returns file to absent state");
        service = new(root); service.Read(count, null);
        File.AppendAllText(Path.Combine(root, "default.custom.yaml"), "# external change\n");
        reject(() => service.Preview(null, [(count, "8")]), "reject changes since load");
        service = new(root); var raced = service.Preview("plain", [(count, "8")]);
        File.AppendAllText(Path.Combine(root, "plain.custom.yaml"), "# newer edit\n");
        reject(() => raced.Save(root), "reject changes since review");
        service = new(root); reject(() => service.Preview(null, [(count, "11")]), "candidate count validation");
        var model = RimeSettings.Definitions.Single(d => d.Kind == "model");
        check(!service.Read(model, "plain").Supported, "model attachment disabled without schema grammar");
        check(service.Schemas().Any(s => s.Id == "missing" && s.Enabled), "preserve unresolved enabled schemas");
        var schemaPlan = service.PreviewSchemas(["missing", "plain"]); schemaPlan.Save(root);
        check(new RimeSettings(root).Schemas().Where(s => s.Enabled).Select(s => s.Id).SequenceEqual(new[] { "missing", "plain" }), "schema enable order round trip");
        reject(() => service.PreviewSchemas([]), "cannot disable every schema");
        var bindings = RimeSettings.Definitions.Single(d => d.Key == "key_binder/bindings");
        reject(() => new RimeSettings(root).Preview(null, [(bindings, "[{accept: F1}]")]), "validate key binding action and context");
        var punctuation = RimeSettings.Definitions.Single(d => d.Key == "punctuator/half_shape");
        var punctuationPlan = new RimeSettings(root).Preview("plain", [(punctuation, "{'/': '/', '.': ['。', '.']}")]); punctuationPlan.Save(root);
        check(new RimeSettings(root).Read(punctuation, "plain").Value.Contains("'/'"), "punctuation slash key retained");
        string modelFile = Path.Combine(temp, "test-lts.gram"); File.WriteAllText(modelFile, "test-model"); service.ImportModel(modelFile);
        check(service.Models().Contains("test-lts"), "model import and scan");
        reject(() => service.ImportModel(modelFile), "model import never overwrites existing file");
        check(SettingsModules.All.Select(m => m.Id).Distinct().Count() == 11 && SettingsModules.All.Any(m => m.Id == "subscriptions"), "module registry includes dictionary subscriptions independently of skin variants");

        string rootA = Path.Combine(temp, "workspace-status-a"), rootB = Path.Combine(temp, "workspace-status-b");
        var status = new WorkspaceStatusTracker();
        check(status.GetInputState(rootA) == InputDeployState.Unchanged && status.FormatSaveState(rootA, false, false) == "已载入 · 未修改", "workspace status starts loaded and unmodified");
        reject(() => status.GetInputState("   "), "workspace status rejects blank root");
        status.MarkInputSaved(rootA);
        check(status.GetInputState(rootA) == InputDeployState.PendingDeploy && status.FormatSaveState(rootA, false, false) == "已保存待部署", "saved input awaits deploy");
        status.MarkDisplaySaved(true);
        check(status.GetInputState(rootA) == InputDeployState.PendingDeploy && status.FormatSaveState(rootA, false, false) == "已保存待部署 · 外观已应用", "applied display never clears pending input deploy");
        status.MarkDisplaySaved(false);
        check(status.GetInputState(rootA) == InputDeployState.PendingDeploy && status.FormatSaveState(rootA, false, false) == "已保存待部署 · 外观待刷新", "pending display refresh never clears pending input deploy");
        check(status.FormatSaveState(rootA, false, false).Contains("已保存待部署"), "pending deploy status remains visible alongside display state");
        check(status.FormatSaveState(rootA, true, false) == "尚未保存（另有已保存配置待部署）" && status.FormatSaveState(rootA, false, true) == "尚未保存（另有已保存配置待部署）", "unsaved edits still advertise the saved configuration awaiting deploy");

        var discard = new WorkspaceStatusTracker();
        discard.MarkInputSaved(rootA);
        check(discard.FormatSaveState(rootA, true, false) == "尚未保存（另有已保存配置待部署）" && discard.FormatSaveState(rootA, false, true) == "尚未保存（另有已保存配置待部署）", "unsaved input and display edits report pending deploy");
        check(discard.FormatSaveState(rootA, false, false) == "已保存待部署", "discarding unsaved edits restores saved state instead of unmodified");

        var switching = new WorkspaceStatusTracker();
        switching.MarkInputSaved(rootA);
        check(switching.GetInputState(rootA) == InputDeployState.PendingDeploy && switching.GetInputState(rootB) == InputDeployState.Unchanged && switching.FormatSaveState(rootB, false, false) == "已载入 · 未修改", "root states stay independent when switching workspaces");
        string rootAWithTrailingSlash = rootA + Path.DirectorySeparatorChar;
        check(switching.GetInputState(rootAWithTrailingSlash) == InputDeployState.PendingDeploy, "normalized trailing separator resolves the same root");
        check(switching.GetInputState(rootA.ToUpperInvariant()) == InputDeployState.PendingDeploy, "normalized casing resolves the same root");
        check(switching.FormatSaveState(rootAWithTrailingSlash, false, false) == "已保存待部署", "returning to a root preserves its pending deploy state");

        var deploy = new WorkspaceStatusTracker();
        deploy.MarkInputSaved(rootA); deploy.MarkInputDeployed(rootA);
        check(deploy.GetInputState(rootA) == InputDeployState.Deployed && deploy.FormatSaveState(rootA, false, false) == "已应用", "deployed input reports applied");
        deploy.MarkDisplaySaved(false);
        check(deploy.FormatSaveState(rootA, false, false) == "已部署 · 外观待刷新", "deployed input reports pending display refresh");
        deploy.MarkDisplaySaved(true);
        deploy.MarkInputSaved(rootA);
        check(deploy.GetInputState(rootA) == InputDeployState.PendingDeploy && deploy.FormatSaveState(rootA, false, false) == "已保存待部署 · 外观已应用", "saving again after deploy returns to pending deploy");

        string restoreRoot = Path.Combine(temp, "restore-status"); Directory.CreateDirectory(restoreRoot);
        File.WriteAllText(Path.Combine(restoreRoot, "installation.yaml"), "installation_id: test_device\n");
        string archivePath = Path.Combine(temp, "scene-restore.zip");
        using (var zip = System.IO.Compression.ZipFile.Open(archivePath, System.IO.Compression.ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("config/wanxiang_work.custom.yaml");
            using var writer = new StreamWriter(entry.Open());
            writer.Write("patch:\n  switches: []\n");
        }
        var restoreTracker = new WorkspaceStatusTracker();
        reject(() => RimeSnapshots.RestoreProfileAsync(restoreRoot, archivePath, new FakeRunner(op => { if (op == "deploy") throw new RimeOperationException("deploy", 1); }), () => restoreTracker.MarkInputSaved(restoreRoot), () => restoreTracker.MarkInputDeployed(restoreRoot)).GetAwaiter().GetResult(), "restore propagates deploy failure");
        check(restoreTracker.GetInputState(restoreRoot) == InputDeployState.PendingDeploy, "failed deploy during scene restore keeps pending deploy state");
        RimeSnapshots.RestoreProfileAsync(restoreRoot, archivePath, new FakeRunner(_ => { }), () => restoreTracker.MarkInputSaved(restoreRoot), () => restoreTracker.MarkInputDeployed(restoreRoot)).GetAwaiter().GetResult();
        check(restoreTracker.GetInputState(restoreRoot) == InputDeployState.Deployed, "successful deploy during scene restore marks input deployed");
    }

    private sealed class FakeRunner(Action<string> handler) : IRimeRunner
    {
        public Task RunAsync(string operation, CancellationToken cancellation = default) { handler(operation); return Task.CompletedTask; }
    }
}
