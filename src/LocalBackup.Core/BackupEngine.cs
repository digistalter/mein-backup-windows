namespace LocalBackup.Core;

/// <summary>
/// Brings a backup up to date. It compares folders afresh on every run and keeps no list of its own,
/// so an interrupted run simply continues: whatever was copied already is unchanged the next time.
/// </summary>
/// <param name="check">Time for comparing older copies with their originals.</param>
/// <param name="checkedTo">Where the last check stopped.</param>
public sealed class BackupEngine(IPc pc, TimeSpan check = default, string checkedTo = "")
{
    private const long Reserve = 50L << 20, Fat32Limit = (1L << 32) - 1;

    private sealed record Step(Op Op, string Alias, string Rel, long Size, string? Source = null);

    public string CheckedTo { get; private set; } = checkedTo;

    public LogEntry Run(BackupSet set, DriveEntry? drive, IReadOnlyList<FolderRef> folders, DateTimeOffset now, IProgress<RunProgress>? progress, CancellationToken ct)
    {
        var log = new LogEntry { From = now, At = now };
        try
        {
            progress?.Report(new(true, Op.New, "", 0, 0, 0));
            if (drive is null) throw new TargetException(new DirectoryNotFoundException());
            Tidy(set.TempDir);
            FileCopy.Target(() => Directory.CreateDirectory(set.TempDir));

            var (steps, same, expired) = Plan(set, folders, drive, now, log, ct);
            log.BytesNeeded = steps.Where(s => s.Op is Op.New or Op.Changed).Sum(s => s.Size);
            // A wrong clock must not throw away a month of deleted files at once. After a long break they stay for one more run, unless the space is needed.
            var trusted = set.Info.LastCompleted is { } last && now >= last && now - last < BackupSet.KeepDeleted;
            if (!trusted && (log.BytesNeeded == 0 || log.BytesNeeded + Reserve <= drive.Free)) expired.Clear();
            log.BytesFree = drive.Free + expired.Sum(b => b.Files.Sum(f => f.Size));
            if (log.BytesNeeded > 0 && log.BytesNeeded + Reserve > log.BytesFree) return End(log, Outcome.Full);

            Execute(set, steps, expired, now, log, progress, ct);
            Check(set, same, now, log, progress, ct);
            Tidy(set.TempDir);
            return End(log, log.MissingFolders.Count > 0 || log.Skipped > log.CloudOnly ? Outcome.Hint : log.New + log.Changed + log.Deleted + log.Purged + log.Repaired > 0 ? Outcome.Ok : Outcome.NoChanges);
        }
        catch (OperationCanceledException) { return End(log, Outcome.Cancelled); }
        catch (TakenOverException) { return End(log, Outcome.Gone); }
        catch (TargetException e) when (e.DiskFull && set.IsAlive) { return End(log, Outcome.Full); }
        catch (Exception e) when (!set.IsAlive) { log.Error = e.Message; return End(log, Outcome.Interrupted); }
        // Whatever it is: the user has to see that this run failed, and the next one has to happen.
        catch (Exception e) { log.Error = e is IOException or UnauthorizedAccessException ? e.Message : $"{e.GetType().Name}: {e.Message}"; return End(log, Outcome.Error); }
    }

    private sealed class TakenOverException : Exception;

    /// <summary>Cleaning up may fail, for example because a file is open. That is no reason to stop backing up; the next run tries again.</summary>
    private static bool Tidy(string dir)
    {
        try { BackupSet.DeleteTree(dir); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private static LogEntry End(LogEntry log, Outcome outcome) { log.Outcome = outcome; return log; }

    private (List<Step> Steps, List<Step> Same, List<(string Dir, List<DeletedFile> Files)> Expired) Plan(BackupSet set, IReadOnlyList<FolderRef> folders, DriveEntry drive, DateTimeOffset now, LogEntry log, CancellationToken ct)
    {
        var fat = drive.Format.StartsWith("FAT", StringComparison.OrdinalIgnoreCase);
        var deletes = new List<Step>();
        var copies = new List<Step>();
        var same = new List<Step>();
        var waiting = set.Info.Waiting.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var f in folders)
        {
            var path = f.Resolve(pc);
            var source = f.ScanSource(pc, folders, ct);
            // A folder that cannot be found is never treated as "everything deleted".
            if (source.Missing || source.IsUncertain("")) { log.MissingFolders.Add(f.Alias); continue; }
            foreach (var u in source.Unreadable) log.Add(new(Op.Skipped, f.Alias, u, 0, SkipReason.Error));

            var stored = ScanStored(set, f.Alias, ct);
            foreach (var rel in source.Files.Keys) waiting.Remove(f.Alias + "\\" + rel);
            foreach (var (rel, m) in source.Files)
            {
                var known = stored.TryGetValue(rel, out var old);
                if (known && FileCopy.Same(m, old, fat)) { log.Unchanged++; if (!m.CloudOnly) same.Add(new(Op.Repaired, f.Alias, rel, m.Size, Path.Combine(path!, rel))); continue; }
                // Safe in the cloud already, so worth a line in the log but not a warning every day.
                if (m.CloudOnly) { log.CloudOnly++; log.Add(new(Op.Skipped, f.Alias, rel, m.Size, SkipReason.CloudOnly)); }
                // Windows cannot open such names in the usual way, so say it instead of losing the file silently.
                else if (rel.Split('\\').Any(n => n[^1] is '.' or ' ')) log.Add(new(Op.Skipped, f.Alias, rel, m.Size, SkipReason.Error));
                else if (fat && m.Size > Fat32Limit) log.Add(new(Op.Skipped, f.Alias, rel, m.Size, SkipReason.TooLarge));
                else copies.Add(new(known ? Op.Changed : Op.New, f.Alias, rel, m.Size, Path.Combine(path!, rel)));
            }
            foreach (var (rel, m) in stored)
                if (!source.Files.ContainsKey(rel) && !source.IsUncertain(rel) && !waiting.Contains(f.Alias + "\\" + rel)) deletes.Add(new(Op.Deleted, f.Alias, rel, m.Size));
        }
        if (waiting.Count != set.Info.Waiting.Count) set.Info.Waiting = [.. waiting];
        // Folders the user no longer wants: their copies are kept for 30 days like any deleted file.
        foreach (var alias in set.StoredAliases().Where(a => !folders.Any(f => f.Alias.Equals(a, StringComparison.OrdinalIgnoreCase))))
            foreach (var (rel, m) in ScanStored(set, alias, ct)) deletes.Add(new(Op.Deleted, alias, rel, m.Size));

        var expired = set.Batches().Where(b => now - b.At >= BackupSet.KeepDeleted).Select(b => (b.Dir, set.BatchFiles(b.Dir, b.At, ct).ToList())).ToList();
        return ([.. deletes, .. copies], same, expired);
    }

    private static Dictionary<string, FileMeta> ScanStored(BackupSet set, string alias, CancellationToken ct) => FileCopy.Target(() => set.Stored(alias, ct));

    private static void Execute(BackupSet set, List<Step> steps, List<(string Dir, List<DeletedFile> Files)> expired, DateTimeOffset now, LogEntry log, IProgress<RunProgress>? progress, CancellationToken ct)
    {
        foreach (var (dir, files) in expired)
        {
            ct.ThrowIfCancellationRequested();
            if (!Tidy(dir)) { if (!set.IsAlive) throw new TargetException(new DirectoryNotFoundException(dir)); continue; }
            foreach (var f in files) log.Add(new(Op.Purged, f.Alias, f.Rel, f.Size));
        }

        // Opening, checking and flushing a file takes about as long as copying one megabyte.
        const double pad = 1 << 20;
        double Weight(Step s) => pad + (s.Op == Op.Deleted ? 0 : s.Size);
        var total = steps.Sum(Weight);
        double done = 0;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < steps.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            Mine(set, watch);
            var s = steps[i];
            void Report(double extra) => progress?.Report(new(false, s.Op, Path.GetFileName(s.Rel), i + 1, steps.Count, Math.Min(1, (done + extra) / total)));
            Report(0);
            try
            {
                if (s.Op == Op.Deleted)
                {
                    set.SetAside(s.Alias, s.Rel, now, false);
                    BackupSet.RemoveEmpty(Path.GetDirectoryName(set.FilePath(s.Alias, s.Rel)), set.FilesDir);
                    log.Add(new(Op.Deleted, s.Alias, s.Rel, s.Size));
                }
                else Copy(set, s, now, log, Report, ct);
            }
            catch (TargetException e) when (!e.DiskFull && set.IsAlive)
            {
                // The drive is fine, just this one file is not (for example a name the drive cannot store).
                log.Add(new(Op.Skipped, s.Alias, s.Rel, s.Size, SkipReason.Error));
            }
            done += Weight(s);
        }
    }

    /// <summary>A run may take hours. If another PC takes the backup over meanwhile, this one stops.</summary>
    private static void Mine(BackupSet set, System.Diagnostics.Stopwatch watch)
    {
        if (watch.Elapsed < TimeSpan.FromSeconds(20)) return;
        if (set.IsTakenFrom(set.Info.Owner)) throw new TakenOverException();
        watch.Restart();
    }

    private static void Copy(BackupSet set, Step s, DateTimeOffset now, LogEntry log, Action<double> report, CancellationToken ct)
    {
        var temp = Path.Combine(set.TempDir, FileCopy.TempPrefix + Guid.NewGuid().ToString("N"));
        double copied = 0;
        var result = CopyResult.Changed;
        // Programs save in several steps; a moment later the file is usually quiet.
        for (var attempt = 0; attempt < 3 && result is (CopyResult.Changed or CopyResult.Damaged); attempt++)
        {
            if (attempt > 0) { copied = 0; ct.WaitHandle.WaitOne(300); }
            result = FileCopy.ToTemp(s.Source!, temp, ct, n => report(copied += n));
        }
        if (result != CopyResult.Ok)
        {
            if (result == CopyResult.SourceError && !File.Exists(s.Source))
            {
                // The drive or connection with the originals is gone, so this folder is not up to date.
                if (!Directory.Exists(s.Source![..^(s.Rel.Length + 1)])) { if (!log.MissingFolders.Contains(s.Alias)) log.MissingFolders.Add(s.Alias); return; }
                // Deleted between comparing and copying: nothing to report, the next run sorts it out.
                if (!Listed(s.Source)) return;
            }
            log.Add(new(Op.Skipped, s.Alias, s.Rel, s.Size, result switch { CopyResult.InUse => SkipReason.InUse, CopyResult.Changed => SkipReason.ChangedWhileReading, CopyResult.Damaged => SkipReason.Damaged, _ => SkipReason.Error }));
            return;
        }
        var final = set.FilePath(s.Alias, s.Rel);
        string? aside = null;
        try
        {
            FileCopy.Target(() => { Directory.CreateDirectory(Path.GetDirectoryName(final)!); return 0; });
            if (File.Exists(final)) aside = set.SetAside(s.Alias, s.Rel, now, true);
            FileCopy.Target(() => { File.Move(temp, final); return 0; });
        }
        catch
        {
            FileCopy.TryDelete(temp);
            if (aside is not null && !File.Exists(final)) try { File.Move(aside, final); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
        log.Add(new(s.Op, s.Alias, s.Rel, s.Size));
    }

    /// <summary>Windows denies the existence of some files it lists, for example one called "nul".</summary>
    private static bool Listed(string path)
    {
        try { return Directory.EnumerateFiles(Path.GetDirectoryName(path)!).Any(f => Path.GetFileName(f.AsSpan()).Equals(Path.GetFileName(path.AsSpan()), StringComparison.OrdinalIgnoreCase)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>
    /// Compares some of the older copies with their originals, a few every day, until it starts over.
    /// Drives can lose data without a word; as long as the original is there, the copy can be made anew.
    /// </summary>
    private void Check(BackupSet set, List<Step> same, DateTimeOffset now, LogEntry log, IProgress<RunProgress>? progress, CancellationToken ct)
    {
        if (check <= TimeSpan.Zero || same.Count == 0) return;
        static string Key(Step s) => s.Alias + "\\" + s.Rel;
        same.Sort((a, b) => string.CompareOrdinal(Key(a), Key(b)));
        var first = Math.Max(0, same.FindIndex(s => string.CompareOrdinal(Key(s), CheckedTo) > 0));
        var time = System.Diagnostics.Stopwatch.StartNew();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        progress?.Report(new(false, Op.Repaired, "", 0, 0, 1, true));
        try
        {
            for (var i = 0; i < same.Count && time.Elapsed < check; i++)
            {
                var s = same[(first + i) % same.Count];
                // One huge file should not turn a few minutes into hours.
                Mine(set, watch);
                if (s.Size <= check.TotalSeconds * (200L << 20) && !Matches(set, s, ct)) Repair(set, s, now, log, ct);
                CheckedTo = Key(s);
            }
        }
        // Everything is backed up already, so stopping here does no harm.
        catch (OperationCanceledException) { }
    }

    private static void Repair(BackupSet set, Step s, DateTimeOffset now, LogEntry log, CancellationToken ct)
    {
        var (repaired, skipped) = (log.Repaired, log.Skipped);
        try { Copy(set, s, now, log, _ => { }, ct); }
        catch (TargetException) when (set.IsAlive) { }
        if (log.Repaired > repaired) return;
        if (log.Skipped == skipped) log.Add(new(Op.Skipped, s.Alias, s.Rel, s.Size, SkipReason.Damaged));
        // With another date the copy counts as outdated, so every run tries again until it works.
        try { File.SetLastWriteTimeUtc(set.FilePath(s.Alias, s.Rel), FileCopy.Storable(default)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static bool Matches(BackupSet set, Step s, CancellationToken ct)
    {
        byte[] original;
        try
        {
            var before = File.GetLastWriteTimeUtc(s.Source!);
            original = FileCopy.HashOf(s.Source!, false, ct);
            // Being worked on right now: the next run takes care of it.
            if (File.GetLastWriteTimeUtc(s.Source!) != before || new FileInfo(s.Source!).Length != s.Size) return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
        try { return FileCopy.HashOf(set.FilePath(s.Alias, s.Rel), true, ct).AsSpan().SequenceEqual(original); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (!set.IsAlive) throw new TargetException(e);
            // Checksum error, device error, damaged file: these copies are lost. Anything else says nothing about the content.
            return (e.HResult & 0xFFFF) is not (23 or 483 or 1117 or 1392);
        }
    }
}
