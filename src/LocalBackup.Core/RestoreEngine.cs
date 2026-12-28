namespace LocalBackup.Core;

/// <summary>KeepNewer is for a new PC: files there stay, but if the backup has a newer version, it is put next to it.</summary>
public enum ConflictMode { KeepBoth, Replace, KeepExisting, KeepNewer }

/// <param name="Source">File inside the backup</param>
/// <param name="Target">Where it belongs on this PC</param>
/// <param name="Deleted">Set for files from the "deleted and older versions" area</param>
public sealed record RestoreItem(string Alias, string Rel, string Source, string Target, long Size, DateTime ModifiedUtc, DeletedFile? Deleted = null);

public sealed class RestoreResult
{
    public int Restored { get; set; }
    public int Identical { get; set; }
    public int Kept { get; set; }
    public bool DiskFull { get; set; }
    public bool Cancelled { get; set; }
    public bool BackupLost { get; set; }
    public List<LogItem> Items { get; } = [];
    public List<string> Failed { get; } = [];
    public bool Complete => Failed.Count == 0 && !DiskFull && !Cancelled && !BackupLost;
}

public static class RestoreEngine
{
    /// <summary>Effort for a file regardless of its size, see <see cref="BackupEngine"/>.</summary>
    private const double PerFile = 1 << 20;

    public static bool Conflicts(RestoreItem i) => File.Exists(i.Target) && !Same(i);

    private static bool Same(RestoreItem i)
    {
        var f = new FileInfo(i.Target);
        return f.Exists && f.Length == i.Size && FileCopy.Near(f.LastWriteTimeUtc, i.ModifiedUtc);
    }

    public static RestoreResult Restore(BackupSet set, IReadOnlyList<RestoreItem> items, ConflictMode mode, IProgress<RunProgress>? progress, CancellationToken ct)
    {
        var r = new RestoreResult();
        double total = items.Sum(i => (double)i.Size + PerFile), done = 0;
        for (var n = 0; n < items.Count; n++)
        {
            var i = items[n];
            void Report(double extra) => progress?.Report(new(false, Op.Recovered, Path.GetFileName(i.Rel), n + 1, items.Count, Math.Min(1, (done + extra) / total)));
            if (ct.IsCancellationRequested) { r.Cancelled = true; break; }
            Report(0);
            try { One(i, mode, r, Report, ct); }
            catch (OperationCanceledException) { r.Cancelled = true; break; }
            catch (TargetException e) when (e.DiskFull) { r.DiskFull = true; break; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { r.Failed.Add(i.Target); }
            if (r.Failed.Count > 0 && !set.IsAlive) { r.BackupLost = true; break; }
            done += i.Size + PerFile;
        }
        return r;
    }

    private static void One(RestoreItem i, ConflictMode mode, RestoreResult r, Action<double> report, CancellationToken ct)
    {
        var target = i.Target;
        if (File.Exists(target))
        {
            if (Same(i)) { r.Identical++; return; }
            if (mode == ConflictMode.KeepExisting) { r.Kept++; return; }
            if (mode == ConflictMode.KeepNewer)
            {
                if (i.ModifiedUtc <= File.GetLastWriteTimeUtc(target)) { r.Kept++; return; }
                // Already done before an interruption.
                if (Same(i with { Target = Named(target, 1) })) { r.Identical++; return; }
            }
            if (mode is ConflictMode.KeepBoth or ConflictMode.KeepNewer) target = FreeName(target);
        }
        FileCopy.Target(() => { Directory.CreateDirectory(Path.GetDirectoryName(target)!); return 0; });
        var temp = Path.Combine(Path.GetDirectoryName(target)!, FileCopy.TempPrefix + Guid.NewGuid().ToString("N"));
        double copied = 0;
        var result = CopyResult.Damaged;
        for (var attempt = 0; attempt < 3 && result == CopyResult.Damaged; attempt++) { copied = 0; result = FileCopy.ToTemp(i.Source, temp, ct, n => report(copied += n)); }
        if (result != CopyResult.Ok) { r.Failed.Add(i.Target); return; }
        try { File.Move(temp, target, mode == ConflictMode.Replace); }
        catch { FileCopy.TryDelete(temp); throw; }
        r.Restored++;
        r.Items.Add(new(Op.Recovered, i.Alias, i.Rel, i.Size));
        if (i.Deleted is { } d) FileCopy.TryDelete(d.FullPath);
    }

    public static string FreeName(string path)
    {
        for (var i = 1; ; i++) if (Named(path, i) is var p && !File.Exists(p) && !Directory.Exists(p)) return p;
    }

    private static string Named(string path, int i) => Path.Combine(Path.GetDirectoryName(path)!, $"{Path.GetFileNameWithoutExtension(path)} ({Words.T("wiederhergestellt")}{(i > 1 ? " " + i : "")}){Path.GetExtension(path)}");
}
