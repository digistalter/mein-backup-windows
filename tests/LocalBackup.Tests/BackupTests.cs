using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using LocalBackup.Core;

namespace LocalBackup.Tests;

public sealed class BackupTests : IDisposable
{
    private readonly World w = new();
    private BackupService S => w.Service;
    public void Dispose() => w.Dispose();

    [Fact]
    public async Task First_run_copies_everything_and_second_run_nothing()
    {
        var src = w.Write(w.Doc(@"sub\a.txt"), "eins");
        await w.Setup();
        Assert.Equal("eins", w.Stored("Dokumente", @"sub\a.txt"));
        Assert.Equal(File.GetLastWriteTimeUtc(src), File.GetLastWriteTimeUtc(w.Set.FilePath("Dokumente", @"sub\a.txt")), TimeSpan.FromSeconds(2));
        Assert.Contains(Notice.FirstDone, w.Notices);
        var log = await w.Run();
        Assert.Equal(Outcome.NoChanges, log.Outcome);
        Assert.Equal(1, log.Unchanged);
    }

    [Fact]
    public async Task Only_differences_are_transferred()
    {
        w.Write(w.Doc("same.txt"), "same"); w.Write(w.Doc("chg.txt"), "alt"); w.Write(w.Doc("del.txt"), "weg");
        await w.Setup();
        w.Pass(TimeSpan.FromHours(1));
        w.Write(w.Doc("chg.txt"), "neuer Inhalt"); w.Write(w.Doc("new.txt"), "neu"); File.Delete(w.Doc("del.txt"));
        var log = await w.Run();
        Assert.Equal((1, 1, 1, 1), (log.New, log.Changed, log.Deleted, log.Unchanged));
        Assert.Equal("neuer Inhalt", w.Stored("Dokumente", "chg.txt"));
        var gone = w.Set.Deleted();
        Assert.Equal("weg", File.ReadAllText(gone.Single(d => !d.OldVersion).FullPath));
        Assert.Equal("alt", File.ReadAllText(gone.Single(d => d.OldVersion).FullPath));
    }

    [Fact]
    public async Task Same_size_but_newer_date_counts_as_changed()
    {
        w.Write(w.Doc("a.txt"), "AAAA"); await w.Setup();
        w.Pass(TimeSpan.FromHours(1)); w.Write(w.Doc("a.txt"), "BBBB");
        await w.Run();
        Assert.Equal("BBBB", w.Stored("Dokumente", "a.txt"));
    }

    [Fact]
    public async Task Deleted_files_stay_30_days()
    {
        w.Write(w.Doc("a.txt"), "x"); await w.Setup();
        File.Delete(w.Doc("a.txt")); await w.Run();
        w.Pass(TimeSpan.FromDays(29.9)); await w.Run();
        Assert.Single(w.Set.Deleted());
        w.Pass(TimeSpan.FromDays(0.2));
        var log = await w.Run();
        Assert.Equal(1, log.Purged);
        Assert.Empty(w.Set.Deleted());
    }

    [Fact]
    public async Task Missing_folder_is_not_treated_as_deleted()
    {
        w.Write(w.Doc("a.txt"), "x"); await w.Setup();
        Directory.Move(w.Pc.KnownPath(KnownFolder.Documents), Path.Combine(w.Root, "weg"));
        var log = await w.Run();
        Assert.Equal(Outcome.Hint, log.Outcome);
        Assert.Equal(["Dokumente"], log.MissingFolders);
        Assert.Equal("x", w.Stored("Dokumente", "a.txt"));
    }

    [Fact]
    public async Task Unreadable_subfolder_is_not_treated_as_deleted()
    {
        w.Write(w.Doc(@"geheim\a.txt"), "x"); await w.Setup();
        var dir = new DirectoryInfo(w.Doc("geheim"));
        var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
        var acl = dir.GetAccessControl(); acl.AddAccessRule(rule); dir.SetAccessControl(acl);
        try
        {
            var log = await w.Run();
            Assert.Equal(0, log.Deleted);
            Assert.Equal(Outcome.Hint, log.Outcome);
            Assert.Equal("x", w.Stored("Dokumente", @"geheim\a.txt"));
        }
        finally { acl.RemoveAccessRule(rule); dir.SetAccessControl(acl); }
    }

    [Fact]
    public async Task Locked_file_is_skipped_and_retried()
    {
        w.Write(w.Doc("a.txt"), "alt"); await w.Setup();
        w.Pass(TimeSpan.FromHours(1)); w.Write(w.Doc("a.txt"), "neu!");
        using (new FileStream(w.Doc("a.txt"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var log = await w.Run();
            Assert.Equal(Outcome.Hint, log.Outcome);
            Assert.Equal(SkipReason.InUse, log.Items.Single().Reason);
            Assert.Equal("alt", w.Stored("Dokumente", "a.txt"));
        }
        Assert.Equal(Outcome.Ok, (await w.Run()).Outcome);
        Assert.Equal("neu!", w.Stored("Dokumente", "a.txt"));
    }

    [Fact]
    public async Task Too_little_space_changes_nothing()
    {
        w.Write(w.Doc("a.txt"), "x"); await w.Setup();
        w.Pc.Free = 1000; w.Write(w.Doc("b.txt"), "y"); File.Delete(w.Doc("a.txt"));
        var log = await w.Run();
        Assert.Equal(Outcome.Full, log.Outcome);
        Assert.Equal("x", w.Stored("Dokumente", "a.txt"));
        Assert.Null(w.Stored("Dokumente", "b.txt"));
        w.Pc.Free = 1L << 40;
        Assert.Equal(Outcome.Ok, (await w.Run()).Outcome);
    }

    [Fact]
    public async Task Cancelled_run_continues_where_it_stopped()
    {
        await w.Setup();
        for (var i = 0; i < 400; i++) w.Write(w.Doc($"f{i:000}.txt"), "inhalt " + i);
        S.ProgressChanged += () => { if (S.Progress is { Done: > 40 }) S.Cancel(); };
        var first = await w.Run();
        Assert.Equal(Outcome.Cancelled, first.Outcome);
        Assert.InRange(first.New, 1, 399);
        w.Start(); await S.RefreshAsync();
        var second = await w.Run();
        Assert.Equal(Outcome.Ok, second.Outcome);
        Assert.Equal(400, first.New + second.New);
        Assert.Equal(first.New, second.Unchanged);
        Assert.False(Directory.Exists(w.Set.TempDir));
    }

    [Fact]
    public async Task Pulled_drive_interrupts_and_plugging_in_resumes()
    {
        await w.Setup();
        for (var i = 0; i < 400; i++) w.Write(w.Doc($"f{i:000}.txt"), "inhalt " + i);
        string set = w.Set.Root, away = Path.Combine(w.Root, "abgezogen");
        var pulled = false;
        S.ProgressChanged += () =>
        {
            if (pulled || S.Progress is not { Done: > 30 }) return;
            for (var i = 0; i < 200 && !pulled; i++) try { Directory.Move(set, away); pulled = true; w.Pc.Plugged.Clear(); } catch (IOException) { }
        };
        var log = await w.Run();
        Assert.True(pulled);
        Assert.Equal(Outcome.Interrupted, log.Outcome);
        Assert.True(S.Config.Pending);
        await S.TickAsync();
        Assert.Equal(Outcome.Interrupted, S.Log[0].Outcome);
        if (Directory.Exists(set)) BackupSet.DeleteTree(set);
        Directory.Move(away, set); w.Pc.Plugged.Add("E");
        await S.TickAsync(drivesChanged: true);
        Assert.Equal((Outcome.Ok, Trigger.Resumed), (S.Log[0].Outcome, S.Log[0].Trigger));
        Assert.Equal(400, S.Log[0].New + S.Log[0].Unchanged);
    }

    [Fact]
    public async Task Missed_run_is_caught_up_when_the_drive_returns()
    {
        w.Write(w.Doc("a.txt"), "x"); await w.Setup();
        w.Pc.Plugged.Clear(); w.Write(w.Doc("b.txt"), "y");
        w.Pass(TimeSpan.FromHours(9)); await S.TickAsync(); await S.TickAsync();
        Assert.Equal((Outcome.Missing, 1), (S.Log[0].Outcome, S.Log[0].Runs));
        w.Pc.Plugged.Add("E"); await S.TickAsync(drivesChanged: true);
        Assert.Equal((Outcome.Ok, Trigger.CaughtUp), (S.Log[0].Outcome, S.Log[0].Trigger));
        Assert.Single(w.Notices, Notice.DriveMissing);
    }

    [Fact]
    public async Task Deleted_backup_is_not_mistaken_for_a_missing_drive()
    {
        using var w = new World();
        w.Write(w.Doc("a.txt"), "a");
        await w.Setup();
        Assert.Null(w.Service.EmptyDrive);
        string dir = Path.Combine(w.Pc.DrivePath("E"), "Backup"), bin = Path.Combine(w.Root, "bin");
        Directory.Move(dir, bin);
        Assert.Equal(Outcome.Gone, (await w.Run()).Outcome);
        Assert.NotNull(w.Service.EmptyDrive);
        Assert.False(Directory.Exists(dir));

        // Back from the recycle bin: found and continued without any help.
        w.Write(w.Doc("b.txt"), "b");
        Directory.Move(bin, dir);
        await w.Service.TickAsync();
        Assert.Null(w.Service.EmptyDrive);
        Assert.Equal("b", w.Stored("Dokumente", "b.txt"));

        // Gone for good: a new backup on the same drive.
        Directory.Delete(dir, true);
        await w.Run();
        await w.Service.SwitchDriveAsync(w.Service.EmptyDrive!.Root);
        Assert.Equal("a", w.Stored("Dokumente", "a.txt"));

        w.Pc.Plugged.Clear();
        Assert.Equal(Outcome.Missing, (await w.Run()).Outcome);
        Assert.Null(w.Service.EmptyDrive);
    }

    [Fact]
    public async Task Pc_was_off_at_the_planned_time()
    {
        w.Write(w.Doc("a.txt"), "x"); await w.Setup();
        w.Pass(TimeSpan.FromDays(3)); w.Write(w.Doc("b.txt"), "y");
        w.Start(); await S.TickAsync();
        Assert.Equal((Outcome.Ok, Trigger.CaughtUp), (S.Log[0].Outcome, S.Log[0].Trigger));
        Assert.True(S.Config.NextDue > w.Clock.Current);
    }

    [Fact]
    public async Task Wrong_clock_does_not_stop_the_daily_backup()
    {
        w.Write(w.Doc("a.txt"), "x"); await w.Setup();
        S.Config.NextDue = w.Clock.Current.AddYears(5);
        await S.TickAsync();
        Assert.InRange(S.Config.NextDue - w.Clock.Current, TimeSpan.Zero, TimeSpan.FromHours(25));
    }

    [Fact]
    public async Task Settings_that_cannot_be_written_do_not_stop_a_run()
    {
        w.Write(w.Doc("a.txt"), "x"); await w.Setup(); w.Write(w.Doc("b.txt"), "y");
        using (new FileStream(Path.Combine(w.Root, "data0", "config.json"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Equal(Outcome.Ok, (await w.Run()).Outcome);
    }

    [Fact]
    public async Task Crash_during_a_run_is_continued_at_start()
    {
        w.Write(w.Doc("a.txt"), "x"); await w.Setup();
        S.Config.RunActive = true; S.Save(); w.Write(w.Doc("b.txt"), "y");
        w.Start(); Assert.Equal(RunState.Interrupted, S.Config.LastState);
        await S.TickAsync();
        Assert.Equal((Outcome.Ok, Trigger.Resumed), (S.Log[0].Outcome, S.Log[0].Trigger));
    }

    [Fact]
    public async Task Changed_drive_letter_does_not_matter()
    {
        w.Write(w.Doc("a.txt"), "x"); await w.Setup();
        BackupSet.DeleteTree(w.Pc.DrivePath("F")); Directory.Move(w.Pc.DrivePath("E").TrimEnd('\\'), w.Pc.DrivePath("F").TrimEnd('\\')); w.Pc.Plugged = ["F"];
        Assert.Equal(Outcome.NoChanges, (await w.Run()).Outcome);
    }

    [Fact]
    public async Task Links_are_not_followed()
    {
        w.Write(Path.Combine(w.Root, "fremd", "x.txt"), "x"); w.Write(w.Doc("a.txt"), "a");
        using (var p = Process.Start(new ProcessStartInfo("cmd", $"/c mklink /J \"{w.Doc("link")}\" \"{Path.Combine(w.Root, "fremd")}\"") { CreateNoWindow = true })!) p.WaitForExit();
        Assert.True(Directory.Exists(w.Doc("link")));
        await w.Setup();
        Assert.Equal(1, S.Log[0].New);
        Directory.Delete(w.Doc("link"));
    }

    [Fact]
    public async Task File_and_folder_may_swap_names()
    {
        w.Write(w.Doc("x"), "datei"); w.Write(w.Doc(@"y\a.txt"), "ordner"); await w.Setup();
        File.Delete(w.Doc("x")); Directory.Delete(w.Doc("y"), true); w.Write(w.Doc(@"x\a.txt"), "1"); w.Write(w.Doc("y"), "2");
        Assert.Equal(Outcome.Ok, (await w.Run()).Outcome);
        Assert.Equal(("1", "2"), (w.Stored("Dokumente", @"x\a.txt"), w.Stored("Dokumente", "y")));
    }

    [Fact]
    public async Task Removed_folder_is_kept_30_days_and_can_be_restored()
    {
        w.Write(Path.Combine(w.Pc.KnownPath(KnownFolder.Pictures), "p.jpg"), "bild"); w.Write(w.Doc("a.txt"), "x"); await w.Setup();
        S.Deactivate(S.Config.Folders, S.Config.Folders.Single(f => f.Known == KnownFolder.Pictures));
        Assert.Equal(1, (await w.Run()).Deleted);
        File.Delete(Path.Combine(w.Pc.KnownPath(KnownFolder.Pictures), "p.jpg"));
        var r = await S.RestoreAsync([S.ItemOf(w.Set.Deleted().Single())!], ConflictMode.KeepBoth);
        Assert.Equal(1, r.Restored);
        Assert.Equal("bild", File.ReadAllText(Path.Combine(w.Pc.KnownPath(KnownFolder.Pictures), "p.jpg")));
        Assert.Empty(w.Set.Deleted());
    }

    [Theory]
    [InlineData(ConflictMode.KeepBoth, "jetzt", true)]
    [InlineData(ConflictMode.Replace, "alt", false)]
    [InlineData(ConflictMode.KeepExisting, "jetzt", false)]
    public async Task Restore_respects_existing_files(ConflictMode mode, string expected, bool copy)
    {
        w.Write(w.Doc("a.txt"), "alt"); await w.Setup();
        w.Pass(TimeSpan.FromHours(1)); w.Write(w.Doc("a.txt"), "jetzt");
        await S.RestoreAsync(S.FilesOf(w.Set, "Dokumente"), mode);
        Assert.Equal(expected, File.ReadAllText(w.Doc("a.txt")));
        Assert.Equal(copy, File.Exists(w.Doc("a (wiederhergestellt).txt")));
        Assert.Equal("alt", w.Stored("Dokumente", "a.txt"));
    }

    [Fact]
    public async Task New_pc_finds_the_backup_and_gets_everything_back()
    {
        var folders = new List<FolderRef>();
        S.AddFolder(folders, KnownFolder.Documents, null);
        var own = Path.Combine(w.Pc.UserProfile, "Projekte");
        w.Write(Path.Combine(own, "p.txt"), "projekt"); w.Write(w.Doc(@"sub\a.txt"), "eins");
        S.AddFolder(folders, null, own);
        await S.CompleteSetupAsync(w.Pc.DrivePath("E"), 7, folders);

        w.NewPc("neuer-name"); w.Pass(TimeSpan.FromDays(1));
        w.Write(w.Doc("schon-da.txt"), "neu hier");
        var set = Assert.Single(await S.FindForeignAsync());
        var map = S.MapFolders(set.Info);
        Assert.DoesNotContain(map, S.NeedsPlace);
        await S.AdoptAsync(set, map);
        await S.TickAsync();
        Assert.Empty(S.Log); // no backup before the files are back

        var r = await S.RecoverAsync();
        Assert.True(r.Complete); Assert.Equal(2, r.Restored);
        Assert.Equal("eins", File.ReadAllText(w.Doc(@"sub\a.txt")));
        Assert.Equal("projekt", File.ReadAllText(Path.Combine(w.Pc.UserProfile, "Projekte", "p.txt")));
        Assert.Equal((true, 7), (S.Config.SetupDone, S.Config.Hour));
        var log = await w.Run();
        Assert.Equal((1, 0, 0), (log.New, log.Changed, log.Deleted));
    }

    [Fact]
    public async Task Interrupted_recovery_continues_after_restart()
    {
        for (var i = 0; i < 300; i++) w.Write(w.Doc($"f{i}.txt"), "x" + i);
        await w.Setup(); w.NewPc("n");
        var set = (await S.FindForeignAsync()).Single();
        await S.AdoptAsync(set, S.MapFolders(set.Info));
        S.ProgressChanged += () => { if (S.Progress is { Done: > 30 }) S.Cancel(); };
        Assert.True((await S.RecoverAsync()).Cancelled);
        w.Start(); Assert.True(S.Config.Recovering); await S.RefreshAsync(); await S.TickAsync();
        Assert.Empty(S.Log);
        Assert.True((await S.RecoverAsync()).Complete);
        Assert.Equal(300, Directory.GetFiles(w.Pc.KnownPath(KnownFolder.Documents)).Length);
        Assert.Equal(Outcome.NoChanges, (await w.Run()).Outcome);
    }

    [Fact]
    public async Task Fresh_setup_leaves_the_old_backup_alone()
    {
        w.Write(w.Doc("a.txt"), "alt"); await w.Setup();
        var old = w.Set.Root;
        w.NewPc("n"); w.Write(w.Doc("b.txt"), "neu"); await w.Setup();
        Assert.NotEqual(old, w.Set.Root);
        Assert.Equal("alt", File.ReadAllText(Path.Combine(old, "Dateien", "Dokumente", "a.txt")));
        await S.FetchForeignAsync((await S.FindForeignAsync()).Single());
        Assert.Equal("alt", File.ReadAllText(w.Doc("a.txt")));
        Assert.True(File.Exists(Path.Combine(old, "Dateien", "Dokumente", "a.txt")));
    }

    [Fact]
    public async Task Switching_drives_and_back_reuses_each_backup()
    {
        w.Pc.Plugged = ["E", "F"]; w.Write(w.Doc("a.txt"), "x"); await w.Setup();
        await S.SwitchDriveAsync(w.Pc.DrivePath("F")); Assert.Equal(1, S.Log[0].New);
        await S.SwitchDriveAsync(w.Pc.DrivePath("E")); Assert.Equal(Outcome.NoChanges, S.Log[0].Outcome);
    }

    [Fact]
    public async Task Folder_names_follow_the_language_but_never_change_later()
    {
        w.Write(w.Doc("a.txt"), "x");
        Words.German = false;
        try { await w.Setup(); } finally { Words.German = true; }
        Assert.EndsWith("Files", w.Set.FilesDir);
        File.Delete(w.Doc("a.txt")); await w.Run();
        Assert.Single(w.Set.Deleted());
        Assert.True(Directory.Exists(Path.Combine(w.Set.Root, "Deleted")));
        Assert.False(Directory.Exists(Path.Combine(w.Set.Root, "Dateien")));
        // Backups from before this field existed have German names.
        var json = Path.Combine(w.Set.Root, BackupSet.InfoName);
        File.WriteAllLines(json, File.ReadAllLines(json).Where(l => !l.Contains("\"Names\"")));
        Assert.EndsWith("Dateien", BackupSet.FindAll(w.Pc.Drives()).Single().FilesDir);
    }

    [Fact]
    public async Task Damaged_description_falls_back_to_the_copy()
    {
        w.Write(w.Doc("a.txt"), "x"); await w.Setup(); await w.Run();
        File.WriteAllText(Path.Combine(w.Set.Root, BackupSet.InfoName), "{ kaputt");
        Assert.Equal(Outcome.NoChanges, (await w.Run()).Outcome);
    }

    [Theory]
    [InlineData("..", false)] [InlineData(@"..\x", false)] [InlineData("a/b", false)] [InlineData("", false)] [InlineData("C:", false)] [InlineData("Bilder", true)]
    public void Names_cannot_lead_out_of_the_backup(string alias, bool ok) => Assert.Equal(ok, BackupSet.IsValidAlias(alias));

    [Fact]
    public void Folder_rules()
    {
        var all = new List<FolderRef>();
        S.AddFolder(all, KnownFolder.Documents, null);
        BackupService.FolderBlock B(string p) => S.CheckFolder(p, all, w.Pc.DrivePath("E")).Block;
        Assert.Equal(BackupService.FolderBlock.AlreadyIncluded, B(w.Doc("sub")));
        Assert.Equal(BackupService.FolderBlock.OnBackupDrive, B(w.Pc.DrivePath("E") + "x"));
        Assert.Equal(BackupService.FolderBlock.WholeDrive, B(@"C:\"));
        Assert.Equal(BackupService.FolderBlock.System, B(@"C:\Windows\Temp"));
        Assert.Equal(BackupService.FolderBlock.None, B(w.Doc("") .TrimEnd('\\') + "2"));
        S.AddFolder(all, null, Path.Combine(w.Root, "a", "Fotos")); var two = S.AddFolder(all, null, Path.Combine(w.Root, "b", "Fotos"));
        Assert.Equal("Fotos (2)", two.Alias);
        S.AddFolder(all, null, Path.Combine(w.Root, "a"));
        Assert.Equal(["Dokumente", "Fotos (2)", "a"], all.Where(f => f.Active).Select(f => f.Alias));
    }

    [Fact]
    public void Daily_time_survives_clock_changes()
    {
        var berlin = TimeZoneInfo.FindSystemTimeZoneById("W. Europe Standard Time");
        var t = new DateTimeOffset(2027, 3, 26, 12, 0, 0, TimeSpan.FromHours(1));
        var hours = new List<int>();
        for (var i = 0; i < 4; i++) { t = Schedule.Next(2, t, berlin); hours.Add(TimeZoneInfo.ConvertTime(t, berlin).Hour); }
        Assert.Equal([2, 3, 2, 2], hours);
        t = new DateTimeOffset(2027, 10, 30, 12, 0, 0, TimeSpan.FromHours(2));
        var days = new List<int>();
        for (var i = 0; i < 3; i++) { t = Schedule.Next(2, t, berlin); days.Add(t.Day); }
        Assert.Equal([31, 1, 2], days);
    }

    [Theory]
    [InlineData(3600, true, true)] [InlineData(3600, false, false)] [InlineData(1, false, true)] [InlineData(60, true, false)]
    public void Time_comparison(int seconds, bool fat, bool same)
    {
        var t = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        Assert.Equal(same, FileCopy.Same(new(1, t, false), new(1, t.AddSeconds(seconds), false), fat));
    }


    [Fact]
    public async Task Restoring_into_a_vanished_folder_restores_all_of_it()
    {
        w.Write(w.Doc("a.txt"), "a"); w.Write(w.Doc("b.txt"), "b"); await w.Setup();
        Directory.Delete(w.Pc.KnownPath(KnownFolder.Documents), true);
        var one = S.FilesOf(w.Set, "Dokumente").Take(1).ToList();
        var (items, whole) = S.Complete(w.Set, one);
        Assert.Equal(["Dokumente"], whole); Assert.Equal(2, items.Count);
        await S.RestoreAsync(items, ConflictMode.KeepBoth);
        Assert.Equal(Outcome.NoChanges, (await w.Run()).Outcome);
    }
}
