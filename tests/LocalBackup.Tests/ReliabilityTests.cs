using System.Diagnostics;
using LocalBackup.Core;

namespace LocalBackup.Tests;

/// <summary>What happens when drives, connections, clocks or other PCs do not behave.</summary>
public sealed class ReliabilityTests : IDisposable
{
    private readonly World w = new();
    private BackupService S => w.Service;
    public void Dispose() => w.Dispose();

    [Fact]
    public async Task Wrongly_written_copy_is_noticed_and_written_again()
    {
        await w.Setup(); w.Write(w.Doc("a.txt"), "wichtig");
        var times = 0;
        w.Damage(() => ++times <= 2);
        Assert.Equal(Outcome.Ok, (await w.Run()).Outcome);
        Assert.Equal((3, "wichtig"), (times, w.Stored("Dokumente", "a.txt")));
    }

    [Fact]
    public async Task Drive_that_always_writes_wrong_data_is_reported_and_the_old_copy_stays()
    {
        w.Write(w.Doc("a.txt"), "alt"); await w.Setup();
        w.Pass(TimeSpan.FromHours(1)); w.Write(w.Doc("a.txt"), "neuer");
        w.Damage(() => true);
        var log = await w.Run();
        Assert.Equal((Outcome.Hint, SkipReason.Damaged), (log.Outcome, log.Items.Single().Reason));
        Assert.Equal("alt", w.Stored("Dokumente", "a.txt"));
        Assert.Equal(RunState.Hint, S.Config.LastState);
    }

    [Fact]
    public async Task Copy_that_went_bad_later_is_replaced_and_kept_aside()
    {
        w.Write(w.Doc("a.txt"), "eins"); w.Write(w.Doc("b.txt"), "zwei"); await w.Setup();
        World.Flip(w.Set.FilePath("Dokumente", "b.txt"));
        var bad = w.Stored("Dokumente", "b.txt");
        Assert.NotEqual("zwei", bad);
        var log = await w.Run();
        Assert.Equal((Outcome.Ok, 1, 0), (log.Outcome, log.Repaired, log.Changed));
        Assert.Equal(("eins", "zwei"), (w.Stored("Dokumente", "a.txt"), w.Stored("Dokumente", "b.txt")));
        Assert.Equal(bad, File.ReadAllText(w.Set.Deleted().Single().FullPath));
        Assert.Equal(Outcome.NoChanges, (await w.Run()).Outcome);
    }

    [Fact]
    public async Task The_check_goes_on_where_it_stopped()
    {
        for (var i = 0; i < 6; i++) w.Write(w.Doc($"{i}.txt"), "x" + i);
        await w.Setup();
        World.Flip(w.Set.FilePath("Dokumente", "1.txt"));
        LogEntry Run(string from, out string to)
        {
            var e = new BackupEngine(w.Pc, TimeSpan.FromMicroseconds(100), from);
            var l = e.Run(w.Set, S.TargetDrive, S.ActiveFolders, w.Clock.Current, null, default);
            to = e.CheckedTo;
            return l;
        }
        // So little time is only enough for one file or none, but it gets around.
        var at = ""; var repaired = 0;
        for (var i = 0; i < 200 && repaired == 0; i++) repaired += Run(at, out at).Repaired;
        Assert.Equal(1, repaired);
        Assert.Equal("x1", w.Stored("Dokumente", "1.txt"));
    }

    [Fact]
    public async Task Restored_file_is_checked_too()
    {
        w.Write(w.Doc("a.txt"), "eins"); await w.Setup(); File.Delete(w.Doc("a.txt"));
        var times = 0;
        w.Damage(() => ++times == 1);
        var r = await S.RestoreAsync(S.FilesOf(w.Set, "Dokumente"), ConflictMode.KeepExisting);
        Assert.Equal((true, 1, "eins"), (r.Complete, r.Restored, File.ReadAllText(w.Doc("a.txt"))));
        File.Delete(w.Doc("a.txt")); w.Damage(() => true);
        r = await S.RestoreAsync(S.FilesOf(w.Set, "Dokumente"), ConflictMode.KeepExisting);
        Assert.Equal((false, false), (r.Complete, File.Exists(w.Doc("a.txt"))));
        Assert.Empty(Directory.GetFiles(w.Doc("")));
    }

    [Fact]
    public async Task Clock_far_in_the_future_does_not_empty_the_deleted_files()
    {
        w.Write(w.Doc("a.txt"), "x"); await w.Setup();
        File.Delete(w.Doc("a.txt")); await w.Run();
        w.Pass(TimeSpan.FromDays(4000));
        Assert.Equal(0, (await w.Run()).Purged);
        Assert.Single(w.Set.Deleted());
        // If the date is right after all, the next run cleans up.
        Assert.Equal(1, (await w.Run()).Purged);
    }

    [Fact]
    public async Task Full_drive_still_makes_room_after_a_long_break()
    {
        w.Write(w.Doc("a.txt"), new string('x', 5000)); await w.Setup();
        File.Delete(w.Doc("a.txt")); await w.Run();
        w.Pass(TimeSpan.FromDays(60)); w.Write(w.Doc("b.txt"), "y"); w.Pc.Free = (50L << 20) - 2000;
        var log = await w.Run();
        Assert.Equal((Outcome.Ok, 1, 1), (log.Outcome, log.Purged, log.New));
    }

    [Fact]
    public async Task Backup_taken_over_by_another_pc_is_left_alone()
    {
        w.Write(w.Doc("a.txt"), "x"); await w.Setup();
        var set = w.Set;
        set.Info.Owner = Guid.NewGuid(); set.SaveInfo();
        w.Write(w.Doc("b.txt"), "y");
        Assert.Equal(Outcome.Gone, (await w.Run()).Outcome);
        Assert.False(File.Exists(set.FilePath("Dokumente", "b.txt")));
        await S.SwitchDriveAsync(S.EmptyDrive!.Root);
        Assert.NotEqual(set.Root, w.Set.Root);
        Assert.Equal("y", w.Stored("Dokumente", "b.txt"));
    }

    [Fact]
    public async Task Backup_from_before_the_owner_was_noted_goes_on()
    {
        w.Write(w.Doc("a.txt"), "x"); await w.Setup();
        w.Set.Info.Owner = null; w.Set.SaveInfo();
        Assert.Equal(Outcome.NoChanges, (await w.Run()).Outcome);
        Assert.Equal(S.Config.Install, BackupSet.FindAll(w.Pc.Drives()).Single().Info.Owner);
    }

    [Fact]
    public async Task Folders_that_a_nas_adds_by_itself_are_ignored()
    {
        w.Write(w.Doc(@"sub\a.txt"), "x"); await w.Setup();
        w.Write(Path.Combine(w.Set.FilesDir, "Dokumente", "sub", "@eaDir", "a.txt", "klein.jpg"), "vorschau");
        Assert.Equal(Outcome.NoChanges, (await w.Run()).Outcome);
        Assert.Empty(w.Set.Deleted());
    }

    [Fact]
    public async Task Names_windows_cannot_open_are_reported()
    {
        await w.Setup();
        using (new FileStream(@"\\?\" + w.Doc("punkt."), FileMode.Create)) { }
        try
        {
            var log = await w.Run();
            Assert.Equal((Outcome.Hint, "punkt."), (log.Outcome, log.Items.Single().File));
        }
        finally { File.Delete(@"\\?\" + w.Doc("punkt.")); }
    }

    [Theory]
    [InlineData(1970, true)] [InlineData(1980, false)]
    public void Old_dates_do_not_look_changed_on_fat(int year, bool same) =>
        Assert.Equal(same, FileCopy.Same(new(1, new(year, 1, 1, 0, 0, 0, DateTimeKind.Utc), false), new(1, new(1980, 1, year == 1970 ? 2 : 5, 0, 0, 0, DateTimeKind.Utc), false), true));

    // ---- Coming back to a new PC

    private async Task<BackupSet> NewPcFinds()
    {
        w.NewPc("n");
        var set = (await S.FindForeignAsync()).Single();
        await S.AdoptAsync(set, S.MapFolders(set.Info));
        return set;
    }

    [Fact]
    public async Task Recovery_without_a_backup_is_never_complete()
    {
        w.Write(w.Doc("a.txt"), "x"); await w.Setup();
        var set = await NewPcFinds();
        var away = Path.Combine(w.Root, "weg");
        Directory.Move(set.FilesDir, away);
        Directory.CreateDirectory(Path.Combine(set.FilesDir, "Dokumente"));
        File.Move(Path.Combine(set.Root, "backup.json"), Path.Combine(w.Root, "b.json")); File.Delete(Path.Combine(set.Root, "backup.json.bak"));
        var r = await S.RecoverAsync();
        Assert.Equal((false, true, false), (r.Complete, S.Config.Recovering, S.Config.SetupDone));
        Assert.False(await S.FinishRecoveryAsync(r));

        File.Move(Path.Combine(w.Root, "b.json"), Path.Combine(set.Root, "backup.json")); Directory.Delete(set.FilesDir, true); Directory.Move(away, set.FilesDir);
        await S.RefreshAsync();
        Assert.True((await S.RecoverAsync()).Complete);
        Assert.Equal("x", File.ReadAllText(w.Doc("a.txt")));
    }

    [Fact]
    public async Task Files_that_could_not_come_back_are_not_taken_for_deleted()
    {
        w.Write(w.Doc("a.txt"), "eins"); w.Write(w.Doc("b.txt"), "zwei"); await w.Setup();
        var set = await NewPcFinds();
        RestoreResult r;
        using (new FileStream(set.FilePath("Dokumente", "b.txt"), FileMode.Open, FileAccess.Read, FileShare.None)) r = await S.RecoverAsync();
        Assert.False(r.Complete);
        Assert.True(await S.FinishRecoveryAsync(r));
        for (var i = 0; i < 3; i++) { w.Pass(TimeSpan.FromDays(20)); Assert.Equal(0, (await w.Run()).Deleted); }
        Assert.Equal("zwei", w.Stored("Dokumente", "b.txt"));
        // Brought back later and then deleted on purpose: now it counts.
        await S.RestoreAsync(S.FilesOf(w.Set, "Dokumente"), ConflictMode.KeepExisting);
        await w.Run(); File.Delete(w.Doc("b.txt"));
        Assert.Equal(1, (await w.Run()).Deleted);
    }

    [Fact]
    public async Task Newer_version_in_the_backup_is_put_next_to_an_older_file()
    {
        w.Write(w.Doc("a.txt"), "neu im Backup"); w.Write(w.Doc("b.txt"), "alt im Backup"); await w.Setup();
        await NewPcFinds();
        w.Pass(TimeSpan.FromDays(-9)); w.Write(w.Doc("a.txt"), "alt hier"); w.Pass(TimeSpan.FromDays(12)); w.Write(w.Doc("b.txt"), "neu hier");
        var r = await S.RecoverAsync();
        Assert.Equal((true, 1, 1), (r.Complete, r.Restored, r.Kept));
        Assert.Equal(("alt hier", "neu im Backup", "neu hier"), (File.ReadAllText(w.Doc("a.txt")), File.ReadAllText(w.Doc("a (wiederhergestellt).txt")), File.ReadAllText(w.Doc("b.txt"))));
        await S.FetchForeignAsync(w.Set);
        Assert.Equal(3, Directory.GetFiles(w.Doc("")).Length);
    }

    // ---- One bad thing must not stop everything else

    [Fact]
    public async Task Odd_files_are_reported_and_the_rest_is_saved()
    {
        await w.Setup();
        w.Write(w.Doc("gut.txt"), "x");
        using (new FileStream(@"\\?\" + w.Doc("nul"), FileMode.Create)) { }
        // The year 30000, as some broken tools write it.
        w.Write(w.Doc("zukunft.txt"), "y"); SetDate(w.Doc("zukunft.txt"), 0x7FFF35F4F06C58F0);
        try
        {
            var log = await w.Run();
            Assert.Equal((Outcome.Hint, 1, 2), (log.Outcome, log.New, log.Skipped));
            Assert.Equal("x", w.Stored("Dokumente", "gut.txt"));
        }
        finally { File.Delete(@"\\?\" + w.Doc("nul")); }
    }

    private static void SetDate(string path, long time)
    {
        using var f = File.OpenHandle(path, FileMode.Open, FileAccess.Write);
        Assert.True(SetFileTime(f, 0, 0, ref time));
    }
    [System.Runtime.InteropServices.DllImport("kernel32")] private static extern bool SetFileTime(Microsoft.Win32.SafeHandles.SafeFileHandle f, nint created, nint read, ref long written);

    [Fact]
    public async Task File_without_a_date_is_copied_only_once()
    {
        await w.Setup(); w.Write(w.Doc("a.txt"), "x"); SetDate(w.Doc("a.txt"), 1);
        Assert.Equal(1, (await w.Run()).New);
        Assert.Equal(Outcome.NoChanges, (await w.Run()).Outcome);
    }

    [Fact]
    public async Task Leftovers_that_cannot_be_deleted_do_not_stop_the_backup()
    {
        w.Write(w.Doc("a.txt"), "x"); await w.Setup(); File.Delete(w.Doc("a.txt")); await w.Run();
        w.Pass(TimeSpan.FromDays(20)); await w.Run(); w.Pass(TimeSpan.FromDays(11)); w.Write(w.Doc("b.txt"), "y");
        using (new FileStream(w.Set.Deleted().Single().FullPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var log = await w.Run();
            Assert.Equal((Outcome.Ok, 1, 0), (log.Outcome, log.New, log.Purged));
        }
        Assert.Equal(1, (await w.Run()).Purged);
    }

    [Fact]
    public async Task Originals_that_vanish_during_a_run_are_not_called_saved()
    {
        var folders = new List<FolderRef>(); var own = Path.Combine(w.Root, "stick", "Fotos");
        for (var i = 0; i < 60; i++) w.Write(Path.Combine(own, $"{i:00}.jpg"), "x" + i);
        S.AddFolder(folders, null, own);
        var gone = false;
        S.ProgressChanged += () => { if (!gone && S.Progress is { Done: > 5 }) try { Directory.Move(own, own + "-weg"); gone = true; } catch (IOException) { } };
        await S.CompleteSetupAsync(w.Pc.DrivePath("E"), 20, folders);
        Assert.True(gone);
        Assert.Equal((Outcome.Hint, "Fotos"), (S.Log[0].Outcome, Assert.Single(S.Log[0].MissingFolders)));
        Assert.Null(S.LastSaved);
        Directory.Move(own + "-weg", own);
        Assert.Equal(Outcome.Ok, (await w.Run()).Outcome);
        Assert.Equal(60, Directory.GetFiles(Path.Combine(w.Set.FilesDir, "Fotos")).Length);
    }

    [Fact]
    public void Skipped_files_are_listed_even_after_thousands_of_others()
    {
        var log = new LogEntry();
        for (var i = 0; i < 3000; i++) log.Add(new(Op.New, "a", "f" + i, 1));
        log.Add(new(Op.Skipped, "a", "wichtig.pst", 1, SkipReason.InUse));
        Assert.Equal((3000, 1, "wichtig.pst"), (log.New, log.Skipped, log.Items[^1].File));
    }

    [Fact]
    public async Task Bad_copy_that_cannot_be_replaced_is_reported_until_it_works()
    {
        w.Write(w.Doc("a.txt"), "eins"); w.Write(w.Doc("b.txt"), "zwei"); await w.Setup();
        World.Flip(w.Set.FilePath("Dokumente", "a.txt")); World.Flip(w.Set.FilePath("Dokumente", "b.txt"));
        w.Damage(() => !File.Exists(Path.Combine(w.Root, "heil")));
        Assert.Equal((Outcome.Hint, 2), ((await w.Run()).Outcome, S.Config.SkippedCount));
        Assert.Equal((Outcome.Hint, 2), ((await w.Run()).Outcome, S.Config.SkippedCount));
        w.Write(Path.Combine(w.Root, "heil"), "");
        await w.Run();
        Assert.Equal((0, "eins", "zwei"), (S.Config.SkippedCount, w.Stored("Dokumente", "a.txt"), w.Stored("Dokumente", "b.txt")));
    }

    [Fact]
    public async Task Takeover_during_a_run_is_respected()
    {
        w.Write(w.Doc("a.txt"), "x"); await w.Setup();
        var other = Guid.NewGuid();
        var done = false;
        S.ProgressChanged += () => { if (done) return; done = true; var mine = BackupSet.FindAll(w.Pc.Drives()).Single(); mine.Info.Owner = other; mine.SaveInfo(); };
        w.Write(w.Doc("b.txt"), "y");
        await S.RunAsync(Trigger.Manual);
        Assert.Equal(other, BackupSet.FindAll(w.Pc.Drives()).Single().Info.Owner);
        await S.SetProgramsAsync([new("X", null)]);
        Assert.Equal(other, BackupSet.FindAll(w.Pc.Drives()).Single().Info.Owner);
    }

    // ---- Only by hand

    [Fact]
    public async Task Without_the_daily_backup_nothing_runs_by_itself_but_there_is_a_reminder()
    {
        w.Write(w.Doc("a.txt"), "x"); await w.Setup();
        S.SetAutomatic(false);
        w.Write(w.Doc("b.txt"), "y");
        for (var day = 0; day < 13; day++) { w.Pass(TimeSpan.FromDays(1)); await S.TickAsync(); }
        Assert.Single(S.Log); Assert.DoesNotContain(Notice.Reminder, w.Notices);
        for (var day = 0; day < 9; day++) { w.Pass(TimeSpan.FromDays(1)); await S.TickAsync(); }
        Assert.Single(S.Log); Assert.Single(w.Notices, Notice.Reminder);
        w.Start(); await S.TickAsync(); Assert.True(S.Config.Manual); Assert.Single(S.Log);

        // Plugging the drive in only offers a backup.
        w.Pc.Plugged.Clear(); await S.TickAsync(drivesChanged: true);
        w.Pc.Plugged.Add("E"); await S.TickAsync(drivesChanged: true);
        Assert.Single(S.Log); Assert.Single(w.Notices, Notice.Back);
        Assert.Equal(1, (await w.Run()).New);
        Assert.False(S.Config.Reminded);
        S.SetAutomatic(true); w.Pass(TimeSpan.FromDays(1)); w.Write(w.Doc("c.txt"), "z"); await S.TickAsync();
        Assert.Equal((1, Trigger.CaughtUp), (S.Log[0].New, S.Log[0].Trigger));
    }

    [Fact]
    public async Task New_folder_does_not_silence_the_reminder()
    {
        w.Write(w.Doc("a.txt"), "x"); await w.Setup(KnownFolder.Documents); S.SetAutomatic(false);
        S.AddFolder(S.Config.Folders, KnownFolder.Pictures, null);
        for (var day = 0; day < 16; day++) { w.Pass(TimeSpan.FromDays(1)); await S.TickAsync(); }
        Assert.Single(w.Notices, Notice.Reminder);
    }

    [Fact]
    public async Task By_hand_survives_a_reinstallation()
    {
        w.Write(w.Doc("a.txt"), "x"); await w.Setup(); S.SetAutomatic(false); await w.Run();
        w.NewPc("n");
        var set = (await S.FindForeignAsync()).Single();
        await S.AdoptAsync(set, S.MapFolders(set.Info));
        Assert.True((await S.RecoverAsync()).Complete);
        Assert.True(S.Config.Manual);
        Assert.Equal(Outcome.NoChanges, (await w.Run()).Outcome);
    }

    // ---- In the network

    private const string Nas = @"\\localhost\";
    private string Unc(string path) => Nas + path[0] + "$" + path[2..];

    /// <summary>Uses the share Windows offers for its own disks. Where that is not allowed, the test has nothing to say.</summary>
    private bool Ready(out string root)
    {
        root = Unc(w.Pc.DrivePath("F"));
        return Directory.Exists(root);
    }

    [Fact]
    public async Task Backup_in_the_network_waits_while_away_and_continues_at_home()
    {
        if (!Ready(out var root)) return;
        w.Pc.Reachable.Add(root); w.Pc.Plugged.Clear();
        w.Write(w.Doc(@"sub\ä ö ü.txt"), "eins");
        await S.AddPlaceAsync(new(root, "NAS", "localhost"));
        var folders = new List<FolderRef>(); S.AddFolder(folders, KnownFolder.Documents, null);
        await S.CompleteSetupAsync(root, 20, folders);
        Assert.Equal((Outcome.Ok, "NAS"), (S.Log[0].Outcome, S.NetTarget?.Name));
        Assert.Equal("eins", w.Stored("Dokumente", @"sub\ä ö ü.txt"));
        Assert.Equal(@"Backup (\\NAS)", S.Config.DriveName);

        w.Pc.Reachable.Clear(); w.Write(w.Doc("b.txt"), "zwei");
        w.Pass(TimeSpan.FromDays(1)); await S.TickAsync();
        Assert.Equal(Outcome.Missing, S.Log[0].Outcome);
        await S.TickAsync(); w.Pass(TimeSpan.FromMinutes(6)); await S.TickAsync();
        Assert.Equal(1, S.Log[0].Runs);
        w.Pc.Reachable.Add(root);
        await S.TickAsync(); Assert.Equal(Outcome.Missing, S.Log[0].Outcome);
        // Nobody tells the app, it looks by itself.
        w.Pass(TimeSpan.FromMinutes(6)); await S.TickAsync();
        Assert.Equal((Outcome.Ok, 1), (S.Log[0].Outcome, S.Log[0].New));

        World.Flip(w.Set.FilePath("Dokumente", "b.txt"));
        Assert.Equal(1, (await w.Run()).Repaired);
        File.Delete(w.Doc("b.txt")); await w.Run();
        Assert.Equal(2, w.Set.Deleted().Count);
        Directory.Delete(w.Pc.KnownPath(KnownFolder.Documents), true);
        await S.RestoreAsync(S.FilesOf(w.Set, "Dokumente"), ConflictMode.KeepExisting);
        Assert.Equal("eins", File.ReadAllText(w.Doc(@"sub\ä ö ü.txt")));
    }

    [Fact]
    public async Task Several_pcs_share_one_place()
    {
        if (!Ready(out var root)) return;
        using var other = new World();
        foreach (var x in new[] { w, other })
        {
            x.Pc.Reachable.Add(root); x.Pc.Plugged.Clear();
            x.Write(x.Doc("a.txt"), x == w ? "meins" : "deins");
            await x.Service.AddPlaceAsync(new(root, "NAS", "localhost"));
            var folders = new List<FolderRef>(); x.Service.AddFolder(folders, KnownFolder.Documents, null);
            await x.Service.CompleteSetupAsync(root, 20, folders);
        }
        await w.Run(); await other.Run();
        Assert.NotEqual(w.Set.Root, other.Set.Root);
        Assert.Equal(("meins", "deins"), (w.Stored("Dokumente", "a.txt"), other.Stored("Dokumente", "a.txt")));
    }

    [Fact]
    public void Windows_reads_places_in_the_network()
    {
        if (!Ready(out var root)) return;
        var pc = new WindowsPc();
        var d = pc.Share(root)!;
        Assert.Equal(DriveKind.Network, d.Kind);
        Assert.True(d.Size > d.Free && d.Free > 0 && d.Format.Length > 0);
        Assert.Null(pc.Share(root + @"gibt es nicht\"));
        Assert.Equal(PlaceResult.Ok, WindowsNetwork.TryOut(root));
        Assert.Empty(Directory.GetFiles(root));
    }

    [Fact]
    public async Task This_pc_is_no_place_for_its_own_backup() => Assert.Equal(PlaceResult.ThisPc, await new WindowsNetwork(new WindowsPc()).TryOutAsync(@"\\localhost\x\"));

    [Fact]
    public async Task Unknown_device_answers_quickly()
    {
        var time = Stopwatch.StartNew();
        Assert.Null(new WindowsPc().Share(@"\\gibt-es-nicht-4711\x\"));
        Assert.Equal(LoginResult.Unreachable, await new WindowsNetwork(new WindowsPc()).LoginAsync("gibt-es-nicht-4711", "u", "p"));
        Assert.True(time.Elapsed < TimeSpan.FromSeconds(12));
    }
}
