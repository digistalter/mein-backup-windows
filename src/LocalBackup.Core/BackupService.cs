namespace LocalBackup.Core;

public enum Notice { DriveMissing, Interrupted, Full, Hint, Error, FirstDone, Reminder, Back }

/// <summary>Decides when to back up and remembers how it went. Methods are called from one thread (the UI); file work runs in the background.</summary>
public sealed class BackupService
{
    private static readonly TimeSpan RetryAfterError = TimeSpan.FromMinutes(10), LookAgain = TimeSpan.FromMinutes(5);
    /// <summary>Without a daily backup the user is reminded after this time.</summary>
    public static readonly TimeSpan RemindAfter = TimeSpan.FromDays(14);
    private readonly string _configPath, _logPath;
    private readonly TimeProvider _clock;
    private CancellationTokenSource? _cancel;
    private bool _shutdown, _missingTold;
    private DateTimeOffset _notBefore, _lookAt;

    public BackupService(IPc pc, string dataDir, TimeProvider? clock = null)
    {
        Pc = pc;
        _clock = clock ?? TimeProvider.System;
        _configPath = Path.Combine(dataDir, "config.json");
        _logPath = Path.Combine(dataDir, "log.json");
        Config = SafeJson.Read(_configPath, Json.Default.AppConfig) ?? new();
        Log = SafeJson.Read(_logPath, Json.Default.ListLogEntry) ?? [];
        if (!Config.RunActive) return;
        // The PC was switched off or the app ended in the middle of a run.
        Config.RunActive = false; Config.Pending = true; Config.LastState = RunState.Interrupted;
        AddLog(new() { From = Now, At = Now, Outcome = Outcome.Interrupted, Trigger = Trigger.Scheduled, Drive = Config.DriveName });
        Save();
    }

    public IPc Pc { get; }
    public AppConfig Config { get; }
    public List<LogEntry> Log { get; }
    public DateTimeOffset Now => _clock.GetLocalNow();
    public BackupSet? Target { get; private set; }
    public IReadOnlyList<DriveEntry> Drives { get; private set; } = [];
    /// <summary>A drive is connected that has to be formatted first.</summary>
    public bool Unformatted { get; private set; }
    public DriveEntry? TargetDrive => Target is { } t ? Drives.FirstOrDefault(d => d.Root == t.DriveRoot) : null;
    /// <summary>The backup drive is connected, but the backup on it was deleted or moved.</summary>
    public DriveEntry? EmptyDrive => Target is null && Config.BackupId is not null ? Drives.FirstOrDefault(d => DisplayName(d) == Config.DriveName) : null;
    public bool Running { get; private set; }
    /// <summary>A restore or similar is using the backup.</summary>
    public bool Busy { get; private set; }
    public RunProgress? Progress { get; private set; }
    public IReadOnlyList<FolderRef> ActiveFolders => [.. Config.Folders.Where(f => f.Active)];

    /// <summary>Set if the backup lives in the network.</summary>
    public NetPlace? NetTarget => Config.Network.FirstOrDefault(n => n.Root.Equals(Config.TargetRoot, StringComparison.OrdinalIgnoreCase));
    /// <summary>When the folder that waits longest was saved, or null if one never was.</summary>
    public DateTimeOffset? LastSaved => ActiveFolders is { Count: > 0 } all && all.All(f => SavedAt(f) is not null) ? all.Min(f => SavedAt(f)) : null;

    public event Action? Changed;
    public event Action? ProgressChanged;
    public event Action<Notice, LogEntry>? Notified;

    public void Save() => TryWrite(() => SafeJson.Write(_configPath, Config, Json.Default.AppConfig));

    /// <summary>A full system disk must not stop the backup; the settings stay in memory and are written the next time.</summary>
    private static void TryWrite(Action write)
    {
        try { write(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
    private void Raise() => Changed?.Invoke();

    // ---- Drives

    public async Task RefreshAsync()
    {
        var id = Config.BackupId;
        List<NetPlace> places = [.. Config.Network];
        var (drives, target, raw) = await Task.Run(() =>
        {
            var d = AllDrives(places);
            return (d, id is null ? null : BackupSet.FindAll(d).FirstOrDefault(s => s.Info.Id == id && IsMine(s)), Pc.HasUnformatted());
        });
        Unformatted = raw;
        // Meanwhile another backup was chosen; its own search is under way.
        if (Config.BackupId != id) return;
        if (Running && Target is not null) { Drives = drives; Raise(); return; }
        Drives = drives; Target = target;
        if (TargetDrive is { } t) (Config.DriveName, Config.TargetRoot) = (DisplayName(t), t.Root);
        Raise();
    }

    private IReadOnlyList<DriveEntry> AllDrives(IReadOnlyList<NetPlace> places)
    {
        // Devices that are off take a while to answer, so ask all at once.
        var far = places.Select(p => Task.Run(() => Pc.Share(p.Root) is { } d ? d with { Letter = @"\\" + p.Name } : null)).ToArray();
        return [.. Pc.Drives(), .. far.Select(t => t.Result).OfType<DriveEntry>()];
    }

    /// <summary>False once another PC took the backup over. While that is happening here, the note may still name the old one.</summary>
    private bool IsMine(BackupSet s) => s.Info.Owner is not { } o || o == Config.Install || Config.Recovering;

    /// <summary>Remembers a place in the network, so it is looked for from now on.</summary>
    public async Task AddPlaceAsync(NetPlace place)
    {
        Config.Network.RemoveAll(n => n.Root.Equals(place.Root, StringComparison.OrdinalIgnoreCase));
        Config.Network.Add(place);
        Save();
        await RefreshAsync();
    }

    public static string DisplayName(DriveEntry d) => $"{(d.Label.Length > 0 ? d.Label : d.Kind switch { DriveKind.UsbStick => Words.T("USB-Stick"), DriveKind.External => Words.T("Externe Festplatte"), _ => Words.T("Festplatte") })} ({d.Letter})";

    public enum DriveBlock { None, HoldsSource, SameDisk }

    /// <summary>A backup on the same physical disk would be lost together with the originals.</summary>
    public (DriveBlock Block, string? Folder) CheckDrive(DriveEntry d, IEnumerable<FolderRef> folders)
    {
        var windowsDisk = Pc.DiskOf(Environment.SystemDirectory);
        foreach (var f in folders)
        {
            if (f.Resolve(Pc) is not { } p) continue;
            if (PathOf.IsInside(p, d.Root)) return (DriveBlock.HoldsSource, f.Alias);
            if (d.Disk is { } disk && Pc.DiskOf(p) == disk) return (DriveBlock.SameDisk, f.Alias);
        }
        return d.Disk is { } x && x == windowsDisk ? (DriveBlock.SameDisk, null) : (DriveBlock.None, null);
    }

    // ---- Folders

    public enum FolderBlock { None, AlreadyIncluded, OnBackupDrive, WholeDrive, System }

    public (FolderBlock Block, string? By) CheckFolder(string path, IEnumerable<FolderRef> folders, string? targetRoot)
    {
        path = PathOf.Normalize(path);
        if (path.Length <= 3) return (FolderBlock.WholeDrive, null);
        foreach (var special in new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData })
            if (Environment.GetFolderPath(special) is { Length: > 0 } s && PathOf.IsInside(path, s)) return (FolderBlock.System, null);
        if (targetRoot is not null && PathOf.IsInside(path, targetRoot)) return (FolderBlock.OnBackupDrive, null);
        foreach (var f in folders)
            if (f.Resolve(Pc) is { } p && (f.Known == KnownFolder.Rest ? PathOf.RestCovers(path, p) : PathOf.IsInside(path, p))) return (FolderBlock.AlreadyIncluded, f.Alias);
        return (FolderBlock.None, null);
    }

    /// <summary>Adds a folder to <paramref name="all"/>. Own folders inside it are dropped, they are covered now.</summary>
    public FolderRef AddFolder(List<FolderRef> all, string? known, string? path)
    {
        if (path is not null) path = PathOf.Normalize(path);
        var target = known is null ? path! : Pc.KnownPath(known);
        if (known is null or KnownFolder.Rest)
            foreach (var inner in all.Where(f => f.Active && f.Known is null && f.Path is not null && (known is null ? PathOf.IsInside(f.Path, target) : PathOf.RestCovers(f.Path, target))).ToList()) Deactivate(all, inner);
        var back = all.FirstOrDefault(f => !f.Active && f.Known == known && (known is not null || string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase)));
        if (back is not null) { back.Active = true; return back; }
        var name = known is not null ? KnownFolder.DefaultAlias(known) : Path.GetFileName(path!);
        var alias = name;
        for (var i = 2; all.Any(f => f.Alias.Equals(alias, StringComparison.OrdinalIgnoreCase)); i++) alias = $"{name} ({i})";
        var added = new FolderRef { Alias = alias, Known = known, Path = path };
        all.Add(added);
        return added;
    }

    public void Deactivate(List<FolderRef> all, FolderRef f)
    {
        // Remembered once something was saved, so deleted files can still be restored to their place.
        if (Config.SetupDone) f.Active = false; else all.Remove(f);
        Config.MissingFolders.Remove(f.Alias);
        Config.SkippedCount -= Config.SkippedFiles.RemoveAll(s => s.StartsWith(f.Alias + "\\", StringComparison.OrdinalIgnoreCase));
    }

    public DateTimeOffset? SavedAt(FolderRef f) => Config.Saved.TryGetValue(SavedKey(f.Alias), out var t) ? t : null;
    private string SavedKey(string alias) => $"{Config.BackupId}|{alias}";

    public void SetHour(int hour)
    {
        Config.Hour = hour; Config.NextDue = Schedule.Next(hour, Now, _clock.LocalTimeZone);
        Save(); Raise();
    }

    /// <summary>Switches the daily backup on or off. Off means the user starts every one.</summary>
    public void SetAutomatic(bool on)
    {
        Config.Manual = !on; Config.Reminded = false;
        if (on) Config.NextDue = Schedule.Next(Config.Hour, Now, _clock.LocalTimeZone);
        else if (Config.LastState != RunState.Interrupted) Config.Pending = false;
        Save(); Raise();
    }

    // ---- Setup

    public async Task CompleteSetupAsync(string driveRoot, int hour, List<FolderRef> folders, bool manual = false)
    {
        Config.Folders = folders; Config.Hour = hour; Config.Manual = manual;
        await UseDriveAsync(driveRoot);
        Config.SetupDone = true; Config.NextDue = Schedule.Next(hour, Now, _clock.LocalTimeZone);
        Save(); Raise();
        await RunAsync(Trigger.First);
    }

    public async Task SwitchDriveAsync(string driveRoot)
    {
        if (Running || Busy) return;
        await UseDriveAsync(driveRoot);
        Save(); Raise();
        await RunAsync(Trigger.Manual);
    }

    private async Task UseDriveAsync(string driveRoot)
    {
        var own = Config.OwnIds.ToHashSet();
        List<NetPlace> places = [.. Config.Network];
        var set = await Task.Run(() =>
        {
            var drive = AllDrives(places).FirstOrDefault(d => d.Root == driveRoot) ?? throw new DirectoryNotFoundException(driveRoot);
            return BackupSet.FindAll([drive]).FirstOrDefault(s => own.Contains(s.Info.Id) && IsMine(s)) ?? BackupSet.Create(driveRoot, NewInfo());
        });
        Select(set);
        Config.LastState = RunState.None; Config.Pending = false; Config.SkippedCount = 0; Config.SkippedFiles.Clear(); Config.MissingFolders.Clear(); _missingTold = false;
        await RefreshAsync();
    }

    private void Select(BackupSet set)
    {
        Config.BackupId = set.Info.Id;
        if (!Config.OwnIds.Contains(set.Info.Id)) Config.OwnIds.Add(set.Info.Id);
    }

    private BackupInfo NewInfo() => new() { Names = Words.German ? "de" : "en", Pc = Pc.Name, UserProfile = Pc.UserProfile, Hour = Config.Hour, Manual = Config.Manual, Owner = Config.Install, Folders = [.. Config.Folders.Select(f => f.Clone())], Programs = AllPrograms() };

    // ---- Programs

    /// <summary>The list for the backup. Programs still missing after a reinstallation stay on it, or the first backup would forget them.</summary>
    private List<ProgramEntry> AllPrograms() => [.. Config.Programs, .. MissingPrograms];
    public IReadOnlyList<ProgramEntry> MissingPrograms => [.. Config.WantedPrograms.Where(w => !Config.Programs.Any(w.SameAs))];

    public async Task SetProgramsAsync(List<ProgramEntry> installed)
    {
        Config.Programs = installed;
        if (MissingPrograms.Count == 0) Config.WantedPrograms = [];
        Save();
        await StoreProgramsAsync();
    }

    public async Task ForgetMissingProgramsAsync() { Config.WantedPrograms = []; Save(); await StoreProgramsAsync(); }

    private async Task StoreProgramsAsync()
    {
        var list = AllPrograms();
        // Otherwise the next run takes the list along.
        if (Config.SetupDone && !Running && !Busy && Target is { } set && !set.Info.Programs.SequenceEqual(list))
        {
            Busy = true;
            try { await Task.Run(() => TryWrite(() => { if (set.IsTakenFrom(Config.Install)) return; set.Info.Programs = list; set.SaveInfo(); })); }
            finally { Busy = false; }
        }
        Raise();
    }

    // ---- Running

    /// <summary>Called regularly and whenever drives come or go.</summary>
    public async Task TickAsync(bool drivesChanged = false)
    {
        if (!Config.SetupDone || Running || Busy || _shutdown) { if (drivesChanged) await RefreshAsync(); return; }
        var trigger = Config.LastState == RunState.Interrupted ? Trigger.Resumed : Trigger.CaughtUp;
        var due = false;
        // The clock was wrong for a while: without this, the next backup could be years away.
        if (Config.NextDue - Now > TimeSpan.FromHours(26)) { Config.NextDue = Schedule.Next(Config.Hour, Now, _clock.LocalTimeZone); Save(); }
        if (Now >= Config.NextDue)
        {
            if (Now - Config.NextDue < TimeSpan.FromMinutes(10)) trigger = Trigger.Scheduled;
            Config.NextDue = Schedule.Next(Config.Hour, Now, _clock.LocalTimeZone);
            if (Config.Manual) Remind(); else Config.Pending = due = true;
            Save();
        }
        if (drivesChanged)
        {
            var gone = Target is null;
            _notBefore = default;
            await RefreshAsync();
            if (gone && Target is not null && Config.Manual && !Config.Pending && LastSaved is { } t && t.LocalDateTime.Date < Now.LocalDateTime.Date) Notified?.Invoke(Notice.Back, new() { At = t });
        }
        // Windows does not tell when a device in the network is back.
        else if (NetTarget is not null && Target is null && Now >= _lookAt) { _lookAt = Now + LookAgain; await RefreshAsync(); if (Target is not null) _missingTold = false; }
        // Somebody took the backup out of the recycle bin.
        else if (EmptyDrive is { } e && await Task.Run(() => BackupSet.FindAll([e]).Any(s => s.Info.Id == Config.BackupId))) await RefreshAsync();
        if (!Config.Pending || Now < _notBefore) return;
        // A drive that is known to be missing is only looked for again when one is plugged in.
        if (!due && Target is null && !drivesChanged && _missingTold) return;
        await RunAsync(trigger);
    }

    private void Remind()
    {
        // A folder that was never saved must not silence the reminder.
        if (Config.Reminded || (LastSaved ?? ActiveFolders.Min(f => SavedAt(f)) ?? Log.LastOrDefault()?.From) is not { } t || Now - t < RemindAfter) return;
        Config.Reminded = true;
        Notified?.Invoke(Notice.Reminder, new() { At = t });
    }

    public async Task RunAsync(Trigger trigger)
    {
        if (Running || Busy || _shutdown || !Config.SetupDone || ActiveFolders.Count == 0) return;
        Running = true; Progress = new(true, Op.New, "", 0, 0, 0); Target = null;
        if (trigger != Trigger.First && (Config.LastState is RunState.Interrupted or RunState.Cancelled)) trigger = Trigger.Resumed;
        LogEntry log;
        try
        {
            await RefreshAsync();
            if (Target is not { } set)
            {
                Running = false; Config.Pending = !Config.Manual || Config.LastState == RunState.Interrupted; _lookAt = Now + LookAgain;
                log = AddLog(new() { From = Now, At = Now, Outcome = EmptyDrive is null ? Outcome.Missing : Outcome.Gone, Trigger = trigger, Drive = Config.DriveName });
                Save();
                if (!_missingTold) Notified?.Invoke(Notice.DriveMissing, log);
                _missingTold = true;
                return;
            }
            Config.RunActive = true; Save();
            _cancel = new CancellationTokenSource();
            var ct = _cancel.Token;
            var folders = ActiveFolders.Select(f => f.Clone()).ToList();
            var info = NewInfo();
            var drive = TargetDrive;
            var now = Now;
            // Checking older copies takes a few minutes, which nobody notices when it happens by itself.
            var key = Config.BackupId + "|";
            var engine = new BackupEngine(Pc, trigger is Trigger.Scheduled or Trigger.CaughtUp ? TimeSpan.FromMinutes(5) : TimeSpan.FromSeconds(10), Config.Checked.StartsWith(key, StringComparison.Ordinal) ? Config.Checked[key.Length..] : "");
            var progress = new Progress<RunProgress>(p => { if (Running) { Progress = p; ProgressChanged?.Invoke(); } });
            log = await Task.Run(() =>
            {
                try
                {
                    set.Info.Folders = info.Folders; set.Info.Hour = info.Hour; set.Info.Manual = info.Manual; set.Info.Owner = info.Owner; set.Info.Pc = info.Pc; set.Info.UserProfile = info.UserProfile; set.Info.Programs = info.Programs;
                    set.SaveInfo();
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    return new LogEntry { Outcome = set.IsAlive ? Outcome.Error : Outcome.Interrupted, Error = e.Message };
                }
                var l = engine.Run(set, drive, folders, now, progress, ct);
                if (l.Outcome is Outcome.Ok or Outcome.NoChanges or Outcome.Hint)
                {
                    if (set.IsTakenFrom(info.Owner)) { l.Outcome = Outcome.Gone; return l; }
                    try { set.Info.LastCompleted = now; set.SaveInfo(); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { l.Outcome = Outcome.Interrupted; l.Error = e.Message; }
                }
                return l;
            });
            // Windows is shutting down: leave RunActive set, the next start continues.
            if (_shutdown && log.Outcome == Outcome.Cancelled) return;
            Config.Checked = key + engine.CheckedTo;
            log.From = log.At = Now; log.Trigger = trigger; log.Drive = Config.DriveName;
            Finish(log, folders, trigger);
        }
        finally { Running = false; Progress = null; _cancel?.Dispose(); _cancel = null; await RefreshAsync(); }
    }

    private void Finish(LogEntry log, List<FolderRef> folders, Trigger trigger)
    {
        Config.RunActive = false;
        var before = Config.LastState;
        var hints = string.Join('|', Config.SkippedFiles.Concat(Config.MissingFolders));
        switch (log.Outcome)
        {
            case Outcome.Ok or Outcome.NoChanges or Outcome.Hint:
                foreach (var f in folders.Where(f => !log.MissingFolders.Contains(f.Alias))) Config.Saved[SavedKey(f.Alias)] = Now;
                Config.SkippedFiles = [.. log.Items.Where(i => i.Op == Op.Skipped && i.Reason != SkipReason.CloudOnly).Take(50).Select(i => $"{i.Folder}\\{i.File}")];
                Config.SkippedCount = log.Skipped - log.CloudOnly;
                Config.MissingFolders = [.. log.MissingFolders];
                Config.LastState = log.Outcome == Outcome.Hint ? RunState.Hint : RunState.Ok;
                Config.Pending = false; _missingTold = false; Config.Reminded = false;
                break;
            case Outcome.Full: Config.LastState = RunState.Full; Config.Pending = false; break;
            case Outcome.Cancelled: Config.LastState = RunState.Cancelled; Config.Pending = false; break;
            case Outcome.Interrupted: Config.LastState = RunState.Interrupted; Config.Pending = true; _missingTold = true; _lookAt = Now + LookAgain; break;
            default: Config.LastState = RunState.Error; Config.Pending = !Config.Manual; _notBefore = Now + RetryAfterError; break;
        }
        log = AddLog(log);
        Save();
        if (log.Outcome == Outcome.Hint && hints != string.Join('|', Config.SkippedFiles.Concat(Config.MissingFolders))) Notified?.Invoke(Notice.Hint, log);
        else if (log.Outcome == Outcome.Full && before != RunState.Full) Notified?.Invoke(Notice.Full, log);
        else if (log.Outcome == Outcome.Interrupted) Notified?.Invoke(Notice.Interrupted, log);
        else if (log.Outcome == Outcome.Error && before != RunState.Error) Notified?.Invoke(Notice.Error, log);
        else if (trigger == Trigger.First && (log.Outcome is Outcome.Ok or Outcome.NoChanges)) Notified?.Invoke(Notice.FirstDone, log);
    }

    public void Cancel() => _cancel?.Cancel();

    /// <summary>The app ends now. A running backup stops cleanly and continues at the next start.</summary>
    public void Shutdown() { _shutdown = true; _cancel?.Cancel(); }

    private LogEntry AddLog(LogEntry e)
    {
        // A month without changes should not bury the interesting entries.
        if (Log.FirstOrDefault() is { } last && (e.Outcome is Outcome.NoChanges or Outcome.Missing or Outcome.Gone or Outcome.Full) && last.Outcome == e.Outcome && last.Trigger == e.Trigger && last.Drive == e.Drive)
        {
            last.At = e.At; last.Runs++; last.Unchanged = e.Unchanged; last.BytesNeeded = e.BytesNeeded; last.BytesFree = e.BytesFree;
            e = last;
        }
        else Log.Insert(0, e);
        if (Log.Count > 100) Log.RemoveRange(100, Log.Count - 100);
        TryWrite(() => SafeJson.Write(_logPath, Log, Json.Default.ListLogEntry));
        return e;
    }

    // ---- Existing backups and restoring

    public Task<List<BackupSet>> FindForeignAsync()
    {
        var own = Config.OwnIds.ToHashSet();
        List<NetPlace> places = [.. Config.Network];
        return Task.Run(() => BackupSet.FindAll(AllDrives(places)).Where(s => !own.Contains(s.Info.Id) && s.HasFiles).OrderByDescending(s => s.Info.LastCompleted ?? DateTimeOffset.MinValue).ToList());
    }

    /// <summary>Folders of a found backup, with their places on this PC.</summary>
    public List<FolderRef> MapFolders(BackupInfo info) => [.. info.Folders.Select(f =>
    {
        var c = f.Clone();
        if (c.Known is not null && !KnownFolder.All.Contains(c.Known)) c.Known = null;
        if (c.Known is null && c.Path is { } p && info.UserProfile.Length > 3 && PathOf.IsInside(p, info.UserProfile))
            c.Path = Pc.UserProfile + PathOf.Normalize(p)[PathOf.Normalize(info.UserProfile).Length..];
        return c;
    })];

    /// <summary>True if the folder's drive does not exist here, so the user has to pick a new place.</summary>
    public bool NeedsPlace(FolderRef f) => f.Active && f.Known is null && (f.Path is not { Length: > 3 } p || !Path.IsPathFullyQualified(p) || !Directory.Exists(Path.GetPathRoot(p)));

    /// <summary>Continues a found backup on this PC. Until <see cref="RecoverAsync"/> is through, nothing is backed up: empty folders must not look like deleted files.</summary>
    public async Task AdoptAsync(BackupSet set, List<FolderRef> folders)
    {
        Select(set);
        Config.Folders = folders; Config.Hour = Math.Clamp(set.Info.Hour, 0, 23); Config.Manual = set.Info.Manual; Config.Recovering = true;
        Config.WantedPrograms = [.. set.Info.Programs];
        Save();
        // From now on the PC it came from leaves it alone. FinishRecoveryAsync makes sure of it.
        await Task.Run(() => TryWrite(() => { set.Info.Owner = Config.Install; set.SaveInfo(); }));
        await RefreshAsync();
    }

    public async Task<RestoreResult> RecoverAsync()
    {
        var result = await WorkAsync(set => FilesOf(set, null), ConflictMode.KeepNewer);
        if (result.Complete && !await FinishRecoveryAsync(result)) result.BackupLost = true;
        return result;
    }

    /// <summary>
    /// Ends the recovery, also if some files could not be brought back and the user wants to go on. Those stay in the backup for good.
    /// False if the backup cannot be reached, because then nobody would know which ones they are.
    /// </summary>
    public async Task<bool> FinishRecoveryAsync(RestoreResult? result)
    {
        if (Target is null) await RefreshAsync();
        if (Target is not { } set || Running || Busy) return false;
        Busy = true; Raise();
        try
        {
            var noted = await Task.Run(() =>
            {
                try
                {
                    set.Info.Waiting = result is { Complete: true } ? [] : [.. FilesOf(set, null).Where(i => !File.Exists(i.Target)).Select(i => i.Alias + "\\" + i.Rel)];
                    set.Info.Owner = Config.Install;
                    set.SaveInfo();
                    return true;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
            });
            if (!noted) return false;
        }
        finally { Busy = false; }
        Config.Recovering = false; Config.SetupDone = true; Config.Pending = false;
        Config.NextDue = Schedule.Next(Config.Hour, Now, _clock.LocalTimeZone);
        var done = Target?.Info.LastCompleted;
        foreach (var f in ActiveFolders) if (done is { } t) Config.Saved[SavedKey(f.Alias)] = t;
        Config.LastState = done is null ? RunState.Interrupted : RunState.Ok;
        var e = new LogEntry { From = Now, At = Now, Outcome = Outcome.Recovered, Trigger = Trigger.Setup, Drive = Config.DriveName };
        foreach (var i in result?.Items ?? []) e.Add(i);
        AddLog(e);
        Save(); Raise();
        return true;
    }

    public List<RestoreItem> FilesOf(BackupSet set, string? alias)
    {
        var map = set.Info.Id == Config.BackupId ? Config.Folders : MapFolders(set.Info);
        var list = new List<RestoreItem>();
        foreach (var f in map.Where(f => alias is null ? f.Active : f.Alias == alias))
        {
            if (f.Resolve(Pc) is not { } root) continue;
            var dir = Path.Combine(set.FilesDir, f.Alias);
            foreach (var (rel, m) in set.Stored(f.Alias)) list.Add(new(f.Alias, rel, Path.Combine(dir, rel), Path.Combine(root, rel), m.Size, m.ModifiedUtc));
        }
        return list;
    }

    public RestoreItem? ItemOf(DeletedFile d) =>
        Config.Folders.FirstOrDefault(f => f.Alias.Equals(d.Alias, StringComparison.OrdinalIgnoreCase))?.Resolve(Pc) is { } root
            ? new(d.Alias, d.Rel, d.FullPath, Path.Combine(root, d.Rel), d.Size, d.ModifiedUtc, d) : null;

    /// <summary>
    /// If a folder no longer exists, bringing back only some of its files would make the rest look deleted.
    /// Then the whole folder is restored. Returns the names of such folders.
    /// </summary>
    public (List<RestoreItem> Items, List<string> Whole) Complete(BackupSet set, IReadOnlyList<RestoreItem> items)
    {
        var whole = items.Select(i => i.Alias).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(a => ActiveFolders.FirstOrDefault(f => f.Alias.Equals(a, StringComparison.OrdinalIgnoreCase))?.Resolve(Pc) is { } p && !Directory.Exists(p)).ToList();
        var all = items.ToList();
        var have = items.Select(i => i.Target).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var a in whole) all.AddRange(FilesOf(set, a).Where(i => !have.Contains(i.Target)));
        return (all, whole);
    }

    public Task<RestoreResult> RestoreAsync(IReadOnlyList<RestoreItem> items, ConflictMode mode) => WorkAsync(_ => items, mode);

    /// <summary>Brings files of another backup on the drive to this PC without touching that backup.</summary>
    public Task<RestoreResult> FetchForeignAsync(BackupSet foreign) => WorkAsync(_ => FilesOf(foreign, null), ConflictMode.KeepNewer);

    private async Task<RestoreResult> WorkAsync(Func<BackupSet, IReadOnlyList<RestoreItem>> items, ConflictMode mode)
    {
        if (Running || Busy || Target is not { } set) return new() { BackupLost = Target is null, Cancelled = Target is not null };
        Busy = true;
        _cancel = new CancellationTokenSource();
        var ct = _cancel.Token;
        var progress = new Progress<RunProgress>(p => { if (Busy) { Progress = p; ProgressChanged?.Invoke(); } });
        Raise();
        try
        {
            return await Task.Run(() =>
            {
                try { return RestoreEngine.Restore(set, items(set), mode, progress, ct); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { var r = new RestoreResult { BackupLost = !set.IsAlive }; r.Failed.Add(e.Message); return r; }
            });
        }
        finally { Busy = false; Progress = null; _cancel.Dispose(); _cancel = null; await RefreshAsync(); }
    }

    public async Task<bool> DeleteAsync(string dirInBackup)
    {
        if (Running || Busy) return false;
        Busy = true; Raise();
        try
        {
            return await Task.Run(() =>
            {
                // The container may hold folders of the user, so only ever delete a backup or a part of one.
                if (!BackupSet.IsPartOfBackup(dirInBackup)) return false;
                try { BackupSet.DeleteTree(dirInBackup); return true; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
            });
        }
        finally { Busy = false; await RefreshAsync(); }
    }
}
