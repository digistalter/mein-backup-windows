using System.IO;
using System.Windows.Input;
using LocalBackup.Core;
using static LocalBackup.App.L;

namespace LocalBackup.App;

/// <summary>A big button on a blue panel. White if it is the main one.</summary>
public sealed record StageButton(string Label, ICommand Command, bool Main = true);
public sealed record DayBar(string State, string Tip);

public sealed partial class MainViewModel
{
    private sealed record HeroState(Mood Mood, string Glyph, string Head, string Sub, StageButton Action);
    private const string Check = "\uE73E", Warn = "\uE7BA", Sync = "\uE895", Pause = "\uE769", Clock = "\uE823";
    private (long Current, long Deleted, long Other)? _sizes;
    private bool _measuring, _autostartOff;

    public ICommand RunNow => new Command(() => { Message = ""; return _s.RunAsync(Trigger.Manual); }, () => CanChange && _s.ActiveFolders.Count > 0 && _s.Target is not null);

    public async Task CheckAutostartAsync()
    {
        if (App.IsDemo) return;
        _autostartOff = !await Autostart.EnableAsync();
        Native.RestartAfterCrash(Autostart.Argument);
        RaiseAll();
    }

    /// <summary>The window became visible: drives and files may have changed meanwhile.</summary>
    public async void Opened()
    {
        if (!CanChange) return;
        if (InApp) await CheckAutostartAsync();
        await _s.RefreshAsync();
    }

    private HeroState Hero
    {
        get
        {
            var c = _s.Config;
            var next = Text.When(c.NextDue, _s.Now);
            HeroState Bad(string glyph, string head, string sub, StageButton action) => new(Mood.Bad, glyph, head, sub, action);
            StageButton Run(string label) => new(label, new Command(() => { Message = ""; return _s.RunAsync(Trigger.Manual); }, () => CanChange));
            StageButton Open(string label, Page p) => new(label, new Command(() => Go(p)));

            if (_s.Running) return new(Mood.Working, Sync, T("Wird gesichert"), RunText, new(T("Anhalten"), new Command(_s.Cancel)));
            if (_s.ActiveFolders.Count == 0) return Bad("\uE8B7", T("Kein Ordner ausgewählt"), "", Open(T("Ordner auswählen"), Page.Folders));
            if (_s.EmptyDrive is { } empty) return Bad(Warn, T("Backup nicht gefunden"), F($"Auf {DriveName} fehlt der Ordner „Backup“"), new(T("Neu sichern"), new Command(() => RenewAsync(empty), () => CanChange)));
            var far = _s.NetTarget;
            if (c.Manual && _s.Target is null && c.LastState != RunState.Interrupted)
                return new(Calm ? Mood.Away : Mood.Missing, Calm ? Check : Clock, _s.LastSaved is { } old ? Text.Ago(old, _s.Now) : T("Noch nicht gesichert"), far is null ? F($"{DriveName} ist nicht angeschlossen") : F($"{far.Name} ist nicht erreichbar"),
                    new(T("Jetzt sichern"), new Command(() => far is null ? AskAsync(T("Laufwerk anschließen"), F($"Schließe {DriveName} an, dann kannst du sichern."), T("Verstanden"), info: true)
                        : AskAsync(F($"{far.Name} nicht erreichbar"), T("Schalte das Gerät ein und verbinde dich mit deinem Heimnetz, dann kannst du sichern."), T("Verstanden"), info: true))));
            if (_s.Target is null && far is not null) return new(Mood.Missing, Warn, F($"{far.Name} nicht erreichbar"), c.Pending ? T("Unterwegs ist das normal, zu Hause geht es weiter") : F($"Spätestens {next}"), Open(T("Anderes Laufwerk"), Page.Drive));
            if (_s.Target is null) return new(Mood.Missing, "\uEDA2", T("Laufwerk anschließen"), c.Pending ? T("Die Sicherung geht dann von selbst weiter") : F($"Spätestens {next}"), Open(T("Anderes Laufwerk"), Page.Drive));
            switch (c.LastState)
            {
                case RunState.Full: return Bad(Warn, T("Laufwerk ist voll"), T("Dein bisheriges Backup ist unverändert"), Run(T("Erneut versuchen")));
                case RunState.Cancelled or RunState.Interrupted: return Bad(Pause, c.LastState == RunState.Interrupted ? T("Unterbrochen") : T("Angehalten"), c.Manual ? T("Noch nicht vollständig") : F($"Weiter {next}"), Run(T("Fortsetzen")));
                case RunState.Error: return Bad(Warn, T("Hat nicht geklappt"), c.Manual ? T("Dein bisheriges Backup ist unverändert") : T("Die App versucht es gleich noch einmal"), Run(T("Erneut versuchen")));
            }
            var unsaved = _s.ActiveFolders.Where(f => _s.SavedAt(f) is null && !c.MissingFolders.Contains(f.Alias)).Select(Name).ToList();
            if (unsaved.Count > 0) return Bad(Clock, unsaved.Count == _s.ActiveFolders.Count ? T("Noch nicht gesichert") : T("Noch nicht alles gesichert"), string.Join(", ", unsaved), Run(T("Jetzt sichern")));
            if (c.MissingFolders.Count > 0) return Bad(Warn, F($"{string.Join(", ", c.MissingFolders.Select(Name))} nicht gefunden"), T("Die Kopie im Backup bleibt erhalten"), Run(T("Erneut versuchen")));
            if (c.LastState == RunState.Hint) return Bad(Warn, c.SkippedCount == 1 ? T("1 Datei übersprungen") : F($"{Math.Max(c.SkippedCount, c.SkippedFiles.Count)} Dateien übersprungen"), SkippedText, Run(T("Erneut versuchen")));
            if (c.Manual && _s.LastSaved is { } last) return Calm ? new(Mood.Good, Check, Text.Ago(last, _s.Now), Text.Cap(Text.When(last, _s.Now)), Run(T("Jetzt sichern"))) : Bad(Clock, Text.Ago(last, _s.Now), T("Zeit für eine neue Sicherung"), Run(T("Jetzt sichern")));
            if (_autostartOff) return Bad(Warn, T("Autostart ist aus"), T("Nach einem Neustart wird nicht gesichert"),
                new(T("Einschalten"), new Command(() => { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:startupapps") { UseShellExecute = true }); })));
            return new(Mood.Good, Check, T("Alles gesichert"), Text.Cap(Text.When(_s.ActiveFolders.Min(f => _s.SavedAt(f)) ?? _s.Now, _s.Now)), Run(T("Jetzt sichern")));
        }
    }

    /// <summary>The user starts the backups and the last one is not long ago, so a missing drive is nothing to worry about.</summary>
    private bool Calm => _s.Config.Manual && _s.LastSaved is { } t && _s.Now - t < BackupService.RemindAfter;

    private string RunText => _s.Progress switch
    {
        { Checking: true } => T("Ältere Kopien werden geprüft"),
        null or { Comparing: true } => T("Suche nach Änderungen"), { Total: 0 } => T("Gleich fertig"),
        { } p => F($"{Number(p.Done)} von {Text.Files(p.Total)}{TimeLeft(p.Fraction)}")
    };

    private string SkippedText
    {
        get
        {
            if (_s.Config.SkippedCount > 1 || _s.Config.SkippedFiles is not [var file]) return T("Sie kommen beim nächsten Mal dran");
            var item = _s.Log.FirstOrDefault()?.Items.FirstOrDefault(i => i.Op == Op.Skipped && file == $"{i.Folder}\\{i.File}");
            return item is null ? Path.GetFileName(file) : $"{Path.GetFileName(file)}: {Text.Of(item.Reason)}";
        }
    }

    public Mood HeroMood => Hero.Mood;
    public string HeroGlyph => Hero.Glyph;
    public string HeroHead => Hero.Head;
    public string HeroSub => Hero.Sub;
    public StageButton HeroAction => Hero.Action;
    public double HeroFraction => _s.Running ? _s.Progress?.Fraction ?? 0 : 1;
    public string HeroPercent => Percent(HeroFraction);
    public bool Working => _s.Running;
    private static string Percent(double f) => Math.Floor(Math.Clamp(f, 0, 1) * 100).ToString("0", L.Culture) + " %";

    public ICommand GoHome => new Command(() => Go(Page.Home));
    public ICommand GoRestore => new Command(() => Go(Page.Restore));
    public ICommand GoFolders => new Command(() => Go(Page.Folders));
    public ICommand GoDrive => new Command(() => Go(Page.Drive));
    public ICommand GoLog => new Command(() => Go(Page.Log));
    public ICommand ChangeTime => new Command(() => AskAsync(T("Automatische Sicherung"), "", T("Fertig"), info: true, time: true));

    public string FoldersText => _s.ActiveFolders.Count == 1 ? T("1 Ordner") : F($"{_s.ActiveFolders.Count} Ordner");
    public string InFoldersText => _s.ActiveFolders.Count == 1 ? T("in 1 Ordner") : F($"in {_s.ActiveFolders.Count} Ordnern");
    public string TotalText => Need(Folders) is { } n ? Text.Size(n) : T("Wird gezählt");
    public string DriveName => _s.Config.DriveName;
    public bool DriveThere => _s.TargetDrive is not null;
    public string DriveText => _s.TargetDrive is { } d ? F($"{Text.Size(d.Free)} frei") : _s.EmptyDrive is not null ? T("Kein Backup") : _s.NetTarget is not null ? T("Nicht erreichbar") : T("Nicht angeschlossen");
    public string DriveSymbol => _s.NetTarget is not null ? "nas" : _s.TargetDrive?.Kind == DriveKind.UsbStick ? "stick" : "drive";
    public string DriveLabel => F($"Laufwerk: {DriveName}, {DriveText}");
    public Mood DriveMood => _s.EmptyDrive is not null ? Mood.Bad : !DriveThere ? Calm ? Mood.Away : Mood.Missing : _s.Running ? Mood.Working : Mood.Good;
    public string NextText => _s.Config.Manual ? T("Nur von Hand") : Text.Cap(Text.When(_s.Config.NextDue, _s.Now));
    public string NextLabel => _s.Config.Manual ? T("Automatische Sicherung ist aus") : T("Nächste Sicherung");

    /// <summary>One sheet of glass per folder. "Everything else" lies at the bottom.</summary>
    public IReadOnlyList<Layer> Layers => [.. Folders.Where(f => f.Active).OrderBy(f => f.Known == KnownFolder.Rest ? 0 : 1).ThenBy(f => f.Known is { } k ? Array.IndexOf(KnownFolder.All, k) : int.MaxValue).Select(f => new Layer(f.Alias, Look(f.Known).Glyph, Look(f.Known).Tint))];

    private DateTime _copyStart;
    private double _shownMinutes;

    /// <summary>An estimate once there is enough to go by. It only changes in whole steps, so it does not flicker.</summary>
    private string TimeLeft(double fraction)
    {
        var passed = DateTime.UtcNow - _copyStart;
        if (_copyStart == default || passed < TimeSpan.FromSeconds(6) || fraction < .02) return "";
        var minutes = passed.TotalMinutes * (1 - fraction) / fraction;
        if (_shownMinutes == 0 || Math.Abs(minutes - _shownMinutes) > .7) _shownMinutes = minutes;
        return _shownMinutes < 1 ? T(", noch unter 1 Minute") : _shownMinutes < 1.5 ? T(", noch etwa 1 Minute") : _shownMinutes < 90 ? F($", noch etwa {Math.Round(_shownMinutes)} Minuten") : F($", noch etwa {Math.Round(_shownMinutes / 60)} Stunden");
    }

    private void RaiseProgress()
    {
        if (_s.Progress is null or { Comparing: true }) { _copyStart = default; _shownMinutes = 0; }
        else if (_copyStart == default) _copyStart = DateTime.UtcNow;
        foreach (var p in new[] { nameof(HeroSub), nameof(HeroFraction), nameof(HeroPercent), nameof(RecoverText), nameof(RecoverFraction), nameof(RecoverPercent), nameof(RestoreHead), nameof(RestoreSub) }) Raise(p);
    }

    private async Task MeasureBackupAsync()
    {
        if (_measuring || _s.Running || _s.Target is not { } set) return;
        _measuring = true;
        try
        {
            _sizes = await Task.Run(() =>
            {
                static long Sum(string dir) => Scanner.Scan(dir).Files.Values.Sum(f => f.Size);
                long own = Sum(set.FilesDir), deleted = Sum(set.DeletedDir);
                return (own, deleted, BackupSet.FindAll(_s.Drives.Where(d => d.Root == set.DriveRoot)).Where(o => o.Root != set.Root).Sum(o => Sum(o.Root)));
            });
        }
        finally { _measuring = false; }
        Raise(nameof(Space));
    }

    public IReadOnlyList<SpaceItem> Space
    {
        get
        {
            if (_sizes is not { } z || _s.TargetDrive is not { Size: > 0 } d) return [];
            SpaceItem I(string label, long size, string color) => new(label, Text.Size(size), size == 0 ? 0 : Math.Max(.006, (double)size / d.Size), color);
            var list = new List<SpaceItem> { I(T("Andere Dateien"), Math.Max(0, d.Size - d.Free - z.Current - z.Deleted - z.Other), "#8CFFFFFF"), I(T("Backup"), z.Current, "#6FDCFF"), I(T("Gelöscht und ältere"), z.Deleted, "#FFB27A") };
            if (z.Other > 0) list.Add(I(T("Ältere Backups"), z.Other, "#5DF2B0"));
            return list;
        }
    }
}
