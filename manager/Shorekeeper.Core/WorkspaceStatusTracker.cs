namespace Shorekeeper.Core;

public enum InputDeployState { Unchanged, PendingDeploy, Deployed }

public enum DisplayApplyState { Unchanged, Applied, SavedPendingService }

/// <summary>
/// Pure in-memory status model for the manager window: tracks whether input
/// configuration has been saved but not deployed per profile root, and whether
/// display preferences have been applied to the running service yet.
/// It has no file or WPF dependency so the state transitions stay testable.
/// </summary>
public sealed class WorkspaceStatusTracker
{
    private readonly Dictionary<string, InputDeployState> _inputs = new(StringComparer.OrdinalIgnoreCase);

    public DisplayApplyState DisplayState { get; private set; }

    public InputDeployState GetInputState(string root) => _inputs.TryGetValue(NormalizeRoot(root), out var state) ? state : InputDeployState.Unchanged;

    public void MarkInputSaved(string root) => _inputs[NormalizeRoot(root)] = InputDeployState.PendingDeploy;

    public void MarkInputDeployed(string root) => _inputs[NormalizeRoot(root)] = InputDeployState.Deployed;

    // Display changes never touch the per-root input deploy state.
    public void MarkDisplaySaved(bool applied) => DisplayState = applied ? DisplayApplyState.Applied : DisplayApplyState.SavedPendingService;

    public string FormatSaveState(string currentRoot, bool hasUnsavedInputEdits, bool hasUnsavedDisplayEdits)
    {
        var input = GetInputState(currentRoot);
        bool hasUnsaved = hasUnsavedInputEdits || hasUnsavedDisplayEdits;
        if (hasUnsaved)
            return input == InputDeployState.PendingDeploy ? "尚未保存（另有已保存配置待部署）" : "尚未保存";
        if (input == InputDeployState.PendingDeploy)
        {
            if (DisplayState == DisplayApplyState.Applied) return "已保存待部署 · 外观已应用";
            if (DisplayState == DisplayApplyState.SavedPendingService) return "已保存待部署 · 外观待刷新";
            return "已保存待部署";
        }
        if (input == InputDeployState.Deployed)
            return DisplayState == DisplayApplyState.SavedPendingService ? "已部署 · 外观待刷新" : "已应用";
        if (DisplayState == DisplayApplyState.Applied) return "已应用";
        if (DisplayState == DisplayApplyState.SavedPendingService) return "外观已保存待刷新";
        return "已载入 · 未修改";
    }

    private static string NormalizeRoot(string root)
    {
        if (string.IsNullOrWhiteSpace(root)) throw new ArgumentException("配置根目录不能为空。", nameof(root));
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
    }
}
