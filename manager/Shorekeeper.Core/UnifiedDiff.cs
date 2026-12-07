namespace Shorekeeper.Core;

public enum DiffLineKind
{
    HunkHeader,
    Context,
    Added,
    Removed,
    Notice
}

public sealed record DiffLine(DiffLineKind Kind, int? OldLine, int? NewLine, string Text);

public sealed record FileDiff(
    string Path,
    bool IsNewFile,
    bool IsDeletedFile,
    int AddedCount,
    int RemovedCount,
    IReadOnlyList<DiffLine> Lines);

public static class UnifiedDiff
{
    const int MaxLcsLines = 500;

    public static FileDiff Build(ConfigChange change, int contextLines = 3, int? maxContentLength = null)
        => Build(change.Path, change.Before, change.After, contextLines, maxContentLength);

    public static FileDiff Build(string path, string before, string? after, int contextLines = 3, int? maxContentLength = null)
    {
        bool isDeleted = after == null;
        bool isNew = !isDeleted && string.IsNullOrEmpty(before);

        bool beforeTruncated = false, afterTruncated = false;
        string oldText = before;
        string newText = after ?? "";

        if (maxContentLength is int limit && limit > 0)
        {
            if (oldText.Length > limit) { oldText = oldText[..limit]; beforeTruncated = true; }
            if (newText.Length > limit) { newText = newText[..limit]; afterTruncated = true; }
        }

        string[] oldLines = SplitLines(oldText);
        string[] newLines = SplitLines(newText);

        if (oldLines.Length > MaxLcsLines) { oldLines = oldLines[..MaxLcsLines]; beforeTruncated = true; }
        if (newLines.Length > MaxLcsLines) { newLines = newLines[..MaxLcsLines]; afterTruncated = true; }

        var rawOps = ComputeLineOps(oldLines, newLines);
        int added = rawOps.Count(o => o.Kind == DiffLineKind.Added);
        int removed = rawOps.Count(o => o.Kind == DiffLineKind.Removed);

        var output = BuildContextHunks(rawOps, Math.Max(0, contextLines));
        if (isDeleted && output.Count == 0)
        {
            output.Add(new(DiffLineKind.Notice, null, null, "将移除此文件（原文件会在执行前自动备份）。"));
        }
        if (beforeTruncated || afterTruncated)
        {
            output.Add(new(DiffLineKind.Notice, null, null,
                $"预览已截断（原内容 {before.Length:N0} 字符，新内容 {(after?.Length ?? 0):N0} 字符）；实际保存与备份使用完整内容。"));
        }
        return new(path, isNew, isDeleted, added, removed, output);
    }

    static string[] SplitLines(string text)
    {
        if (string.IsNullOrEmpty(text)) return [];
        string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        if (normalized.EndsWith('\n')) normalized = normalized[..^1];
        return normalized.Length == 0 ? [""] : normalized.Split('\n');
    }

    static List<DiffLine> ComputeLineOps(string[] oldLines, string[] newLines)
    {
        int n = oldLines.Length, m = newLines.Length;
        int prefix = 0;
        while (prefix < n && prefix < m && oldLines[prefix] == newLines[prefix]) prefix++;

        int suffix = 0;
        while (suffix < n - prefix && suffix < m - prefix && oldLines[n - 1 - suffix] == newLines[m - 1 - suffix]) suffix++;

        var ops = new List<DiffLine>(n + m);
        for (int i = 0; i < prefix; i++)
            ops.Add(new(DiffLineKind.Context, i + 1, i + 1, oldLines[i]));

        int midN = n - prefix - suffix;
        int midM = m - prefix - suffix;
        if (midN > 0 || midM > 0)
        {
            int[,] dp = new int[midN + 1, midM + 1];
            for (int i = midN - 1; i >= 0; i--)
                for (int j = midM - 1; j >= 0; j--)
                    dp[i, j] = oldLines[prefix + i] == newLines[prefix + j]
                        ? dp[i + 1, j + 1] + 1
                        : Math.Max(dp[i + 1, j], dp[i, j + 1]);

            int x = 0, y = 0;
            while (x < midN && y < midM)
            {
                if (oldLines[prefix + x] == newLines[prefix + y])
                {
                    ops.Add(new(DiffLineKind.Context, prefix + x + 1, prefix + y + 1, oldLines[prefix + x]));
                    x++; y++;
                }
                else if (dp[x + 1, y] >= dp[x, y + 1])
                {
                    ops.Add(new(DiffLineKind.Removed, prefix + x + 1, null, oldLines[prefix + x]));
                    x++;
                }
                else
                {
                    ops.Add(new(DiffLineKind.Added, null, prefix + y + 1, newLines[prefix + y]));
                    y++;
                }
            }
            while (x < midN) { ops.Add(new(DiffLineKind.Removed, prefix + x + 1, null, oldLines[prefix + x])); x++; }
            while (y < midM) { ops.Add(new(DiffLineKind.Added, null, prefix + y + 1, newLines[prefix + y])); y++; }
        }

        for (int i = 0; i < suffix; i++)
        {
            int oi = n - suffix + i;
            int ni = m - suffix + i;
            ops.Add(new(DiffLineKind.Context, oi + 1, ni + 1, oldLines[oi]));
        }
        return ops;
    }

    static List<DiffLine> BuildContextHunks(List<DiffLine> ops, int context)
    {
        if (ops.Count == 0) return [];
        bool[] keep = new bool[ops.Count];
        bool anyChange = false;
        for (int i = 0; i < ops.Count; i++)
        {
            if (ops[i].Kind is not (DiffLineKind.Added or DiffLineKind.Removed)) continue;
            anyChange = true;
            int from = Math.Max(0, i - context);
            int to = Math.Min(ops.Count - 1, i + context);
            for (int k = from; k <= to; k++) keep[k] = true;
        }
        if (!anyChange) return [];

        var result = new List<DiffLine>();
        int idx = 0;
        while (idx < ops.Count)
        {
            if (!keep[idx]) { idx++; continue; }
            int end = idx;
            while (end + 1 < ops.Count && keep[end + 1]) end++;

            int oldStart = 0, oldCount = 0, newStart = 0, newCount = 0;
            for (int k = idx; k <= end; k++)
            {
                if (ops[k].OldLine is int ol) { if (oldStart == 0) oldStart = ol; oldCount++; }
                if (ops[k].NewLine is int nl) { if (newStart == 0) newStart = nl; newCount++; }
            }
            result.Add(new(DiffLineKind.HunkHeader, null, null, $"@@ -{oldStart},{oldCount} +{newStart},{newCount} @@"));
            for (int k = idx; k <= end; k++) result.Add(ops[k]);
            idx = end + 1;
        }
        return result;
    }
}
