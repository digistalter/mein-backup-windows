using System.IO;
using System.Windows.Input;
using LocalBackup.Core;
using static LocalBackup.App.L;

namespace LocalBackup.App;

public enum Page { Home, Restore, Log, Folders, Drive }

public sealed record SpaceItem(string Label, string Size, double Share, string Color);
public sealed record FolderTile(string Name, string Info, string Glyph, string Color, string Tint, bool On, bool Warn, string? Path, ICommand Toggle, bool Rest = false);
public sealed record AddTile(ICommand Add);
/// <summary>Tone: "", warn or link.</summary>
public sealed record DriveCard(string Kind, string Name, string Note, string Tone, bool On, bool Enabled, ICommand Pick, string Symbol, bool IsNew = false);
public sealed record ForeignItem(string When, string Info, string Symbol, bool On, ICommand Pick, ICommand Fetch, ICommand Delete);
public sealed record HourItem(int Hour, string Label) { public override string ToString() => Label; }
public sealed class Choice : Observable
{
    public required string Label { get; init; }
    public string Note { get; init; } = "";
    public object? Value { get; init; }
    private bool _on;
    public bool On { get => _on; set => Set(ref _on, value); }
}
public sealed class DialogModel
{
    public required string Title { get; init; }
    public string Text { get; init; } = "";
    public required string Ok { get; init; }
    public List<Choice> Choices { get; init; } = [];
    public ICommand? Accept { get; set; }
    public ICommand? Cancel { get; set; }
    /// <summary>Whether the main button can be used yet.</summary>
    public Func<DialogModel, bool>? Ready { get; init; }
    /// <summary>Something is lost for good: red button, and Enter does not trigger it.</summary>
    public bool Danger { get; init; }
    /// <summary>Only a message, so there is nothing to cancel.</summary>
    public bool Info { get; init; }
    /// <summary>Shows the time of the daily backup.</summary>
    public bool Time { get; init; }
    /// <summary>Asks for a user and a password.</summary>
    public bool Login { get; init; }
    public string User { get; set; } = "";
    public string Password { get; set; } = "";
    public string Error { get; init; } = "";
    /// <summary>Asks for the address of a device.</summary>
    public bool ByAddress { get; init; }
    public string Address { get; set; } = "";
    public static string AddressHint => T("\\\\Gerät\\Ordner");
}

/// <summary>State behind the main window. This file holds setup, folders and drives; the pages are in the other parts.</summary>
public sealed partial class MainViewModel : Observable
{
    private readonly BackupService _s;
    private readonly IPrograms _programs;
    private Page _page;
    private string _message = "";
    private DialogModel? _dialog;
    private readonly Dictionary<string, (int Count, long Size)?> _stats = new(StringComparer.OrdinalIgnoreCase);

    public MainViewModel(BackupService service, IPrograms programs, INetwork net)
    {
        _s = service; _programs = programs; _net = net;
        _s.Changed += OnServiceChanged;
        _s.ProgressChanged += RaiseProgress;
        _setupFolders = _s.Config.Folders.Count > 0 ? _s.Config.Folders : [];
        if (_setupFolders.Count == 0) foreach (var k in KnownFolder.All) _s.AddFolder(_setupFolders, k, null);
        Theme.Changed += RaiseAll;
    }

    public async Task StartAsync()
    {
        await _s.RefreshAsync();
        _ = RefreshProgramsAsync();
        if (_s.Config.Recovering) { _ = RecoverAsync(); return; }
        if (InSetup) await FindForeignAsync();
        MeasureFolders();
    }

    private void OnServiceChanged() { CommandManager.InvalidateRequerySuggested(); InvalidateFiles(); RaiseAll(); }

    public async Task DrivesChangedAsync()
    {
        _drivesShown = true;
        foreach (var gone in _seenDrives.Keys.Where(r => _s.Drives.All(d => d.Root != r) && _devices.All(d => d.Name != r)).ToList()) _seenDrives.Remove(gone);
        await _s.TickAsync(drivesChanged: true);
        if (InSetup && !_s.Config.Recovering) await FindForeignAsync();
        else if (_s.Config.Recovering && !_s.Busy && _s.Target is not null) await RecoverAsync();
    }

    // ---- General

    public bool InSetup => !_s.Config.SetupDone;
    public bool InApp => _s.Config.SetupDone;
    public bool CanChange => !_s.Running && !_s.Busy;
    /// <summary>The page on screen, or null during the setup.</summary>
    public Page? Shown => InApp ? _page : null;
    private System.Windows.Threading.DispatcherTimer? _messageTimer;
    /// <summary>A short note that disappears by itself.</summary>
    public string Message
    {
        get => _message;
        private set
        {
            Set(ref _message, value);
            _messageTimer?.Stop();
            if (value.Length == 0) return;
            _messageTimer = new() { Interval = TimeSpan.FromSeconds(4 + value.Length / 20d) };
            _messageTimer.Tick += (_, _) => Message = "";
            _messageTimer.Start();
        }
    }

    public void Go(Page p)
    {
        _page = p; _entry = null; _alias = null; _dir = ""; _query = ""; _tab = RestoreTab.Current; Message = "";
        RaiseAll();
        if (p == Page.Restore) _ = LoadFilesAsync();
        if (p is Page.Folders or Page.Drive) MeasureFolders();
        if (p == Page.Drive) { _ = FindForeignAsync(); _ = MeasureBackupAsync(); Seek(); }
    }

    public DialogModel? Dialog { get => _dialog; private set => Set(ref _dialog, value); }

    private async Task<bool> AskAsync(string title, string text, string ok, List<Choice>? choices = null, bool danger = false, bool info = false, bool time = false) =>
        await AskAsync(new DialogModel { Title = title, Text = text, Ok = ok, Choices = choices ?? [], Danger = danger, Info = info, Time = time }) is not null;

    /// <summary>Returns the filled-in dialog, or null if it was cancelled.</summary>
    private Task<DialogModel?> AskAsync(DialogModel d)
    {
        var done = new TaskCompletionSource<DialogModel?>();
        void Close(DialogModel? result) { Dialog = null; done.TrySetResult(result); }
        d.Accept = new Command(() => Close(d), () => d.Ready?.Invoke(d) ?? true); d.Cancel = new Command(() => Close(null));
        Dialog = d;
        return done.Task;
    }

    public async Task<bool> ConfirmQuitAsync() => await AskAsync(T("Mein Backup beenden?"),
        T("Bis zum nächsten Start wird nichts gesichert."), T("Beenden"));

    // ---- Setup

    private List<FolderRef> _setupFolders;
    private bool _driveStep, _skipFound;
    private long _stepSince;
    private string? _setupDrive;
    private int _setupHour = 20;
    private bool _setupManual;
    private List<BackupSet> _foreign = [];
    private int _foreignPick;
    private RestoreResult? _recovery;

    public bool StepRecover => InSetup && _s.Config.Recovering;
    public bool StepFound => InSetup && !StepRecover && !_skipFound && _foreign.Count > 0;
    public bool StepFolders => InSetup && !StepRecover && !StepFound && !_driveStep;
    public bool StepDrive => InSetup && !StepRecover && !StepFound && _driveStep;

    public string SetupTitle => StepRecover ? T("Deine Dateien kommen zurück") : StepFound ? _foreign.Count > 1 ? T("Deine Backups sind noch da") : T("Dein Backup ist noch da") : StepFolders ? T("Was möchtest du sichern?") : T("Wohin soll das Backup?");
    public string SetupHint => !HasSteps ? "" : _setupFolders.Count == 0 ? T("Wähle mindestens einen Ordner") : TotalText;
    public bool HasSteps => StepFolders || StepDrive;
    public string SetupStep => StepFolders ? T("Schritt 1 von 2") : T("Schritt 2 von 2");
    public Mood SetupMood => StepRecover ? _s.Target is null ? Mood.Missing : Mood.Returning : StepDrive && SetupDrive is null ? Mood.Missing : Mood.Good;
    public string SetupNextLabel => StepFound ? T("Dateien zurückholen") : StepFolders ? T("Weiter") : StepDrive ? T("Backup starten") : T("Trotzdem weiter");
    public string SetupBackLabel => StepFound ? T("Neu beginnen") : StepRecover ? T("Erneut versuchen") : T("Zurück");
    public bool HasSetupNext => !StepRecover || RecoveryFailed;
    public bool HasSetupBack => StepFound || StepDrive || StepRecover && RecoveryFailed || StepFolders && _foreign.Count > 0;

    public ICommand SetupBack => new Command(async () =>
    {
        if (StepRecover) { await RecoverAsync(); return; }
        if (StepFound) { _skipFound = true; _driveStep = false; _stepSince = Environment.TickCount64; }
        else if (_driveStep) _driveStep = false;
        else _skipFound = false;
        RaiseAll();
    });

    public ICommand SetupNext => new Command(async () =>
    {
        if (StepRecover)
        {
            if (!await _s.FinishRecoveryAsync(_recovery)) { _recovery = new() { BackupLost = true }; RaiseAll(); return; }
            await EnteredAppAsync(_s.Target?.Info.Waiting.Count is > 0 and var n ? F($"{Text.Files(n)} bleiben im Backup, bis du sie zurückholst") : "");
            return;
        }
        if (StepFound) { await AdoptAsync(); return; }
        if (StepFolders) { _driveStep = true; _stepSince = Environment.TickCount64; RaiseAll(); Seek(); return; }
        // Same button, same place: a double click on "Weiter" must not start the backup unseen.
        if (Environment.TickCount64 - _stepSince < 800) return;
        if (SetupDrive is not { } root) return;
        var run = _s.CompleteSetupAsync(root, _setupHour, _setupFolders, _setupManual);
        await EnteredAppAsync("");
        await run;
    }, () => StepFolders ? _setupFolders.Count > 0 : StepFound || StepRecover || SetupDrive is not null && _s.Drives.Count > 0);

    private async Task EnteredAppAsync(string message)
    {
        _page = Page.Home;
        _autostartOff = !App.IsDemo && !await Autostart.EnableAsync();
        Native.RestartAfterCrash(Autostart.Argument);
        Message = message;
        RaiseAll();
        EnteredApp?.Invoke();
    }
    /// <summary>The setup is over and the overview appears.</summary>
    public event Action? EnteredApp;

    private async Task FindForeignAsync()
    {
        _foreign = await _s.FindForeignAsync();
        if (_foreign.Count == 0) _skipFound = false;
        _foreignPick = Math.Clamp(_foreignPick, 0, Math.Max(0, _foreign.Count - 1));
        RaiseAll();
        foreach (var f in _foreign.Where(f => !_foreignSizes.ContainsKey(f.Root)).ToList())
        {
            _foreignSizes[f.Root] = await Task.Run(() => Scanner.Scan(f.FilesDir).Files.Values.Sum(m => m.Size));
            Raise(nameof(Foreign));
        }
    }
    private readonly Dictionary<string, long> _foreignSizes = [];

    public IReadOnlyList<ForeignItem> Foreign => [.. _foreign.Where(f => InSetup || _s.Target?.DriveRoot == f.DriveRoot && (_s.NetTarget is null || f.Info.Pc == _s.Pc.Name)).Select((f, i) =>
    {
        var drive = _s.Drives.FirstOrDefault(d => d.Root == f.DriveRoot);
        var parts = new List<string>();
        if (InSetup && drive is not null) parts.Add(BackupService.DisplayName(drive));
        if (_foreignSizes.TryGetValue(f.Root, out var size)) parts.Add(Text.Size(size));
        // The name only helps if there is something to mix up.
        if (_foreign.Count > 1 || !InSetup && f.Info.Pc != _s.Pc.Name) parts.Add(f.Info.Pc);
        return new ForeignItem(f.Info.LastCompleted is { } t ? Text.Cap(Text.When(t, _s.Now)) : T("Unvollständig"), string.Join(", ", parts), drive?.Kind == DriveKind.Network ? "nas" : "drive", i == _foreignPick,
            new Command(() => { _foreignPick = i; RaiseAll(); }), new Command(() => FetchAsync(f), () => CanChange), new Command(() => DeleteForeignAsync(f), () => CanChange && !InUseElsewhere(f)));
    })];

    /// <summary>Another PC wrote this backup not long ago and probably still does.</summary>
    private bool InUseElsewhere(BackupSet s) => s.Info.Pc != _s.Pc.Name && !(_s.Now - s.Info.LastCompleted > BackupSet.KeepDeleted);

    private async Task AdoptAsync()
    {
        var set = _foreign[_foreignPick];
        var folders = _s.MapFolders(set.Info);
        var pc = set.Info.Pc;
        if (InUseElsewhere(set) && !await AskAsync(F($"Ersetzt dieser PC {pc}?"), F($"Er führt dann das Backup von {pc} weiter. Sichert {pc} noch selbst, wähle „Neu beginnen“."), T("Ja, ersetzen"))) return;
        foreach (var f in folders.Where(_s.NeedsPlace))
        {
            // The drive this folder lived on does not exist here.
            if (!await AskAsync(F($"Wohin mit „{f.Alias}“?"), F($"Der bisherige Ort {f.Path} ist auf diesem PC nicht vorhanden. Wähle einen Ordner, in dem „{f.Alias}“ angelegt werden soll."), T("Ordner wählen"))) return;
            if (PickFolder() is not { } place) return;
            f.Path = Path.Combine(place, f.Alias);
        }
        await _s.AdoptAsync(set, folders);
        await RecoverAsync();
    }

    public bool RecoveryFailed => _recovery is { Complete: false } && !_s.Busy;
    public string RecoverText => _s.Busy ? T("Laufwerk bitte angeschlossen lassen") : _recovery switch
    {
        null => "", { DiskFull: true } => T("Auf diesem PC ist nicht genug Platz"), { BackupLost: true } => T("Schließe das Laufwerk wieder an"),
        { Failed: [var first, ..] f } => F($"{Text.Files(f.Count)} konnten nicht zurückgeholt werden, zuerst: {first}"), _ => ""
    };
    public double RecoverFraction => _s.Progress?.Fraction ?? 0;
    public string RecoverPercent => Percent(RecoverFraction);

    private async Task RecoverAsync()
    {
        _recovery = null; RaiseAll();
        if (_s.Target is null) await _s.RefreshAsync();
        var r = await _s.RecoverAsync();
        _recovery = r;
        if (r.Complete)
        {
            await EnteredAppAsync(r.Restored == 0 ? T("Alles schon da") : F($"{Text.Files(r.Restored)} zurückgeholt"));
            await _s.TickAsync();
        }
        else RaiseAll();
    }

    // ---- Folders

    /// <summary>Windows folders are shown in the current language, whatever they were called when the backup began.</summary>
    private static string Name(FolderRef f) => f.Known is { } k ? KnownFolder.DefaultAlias(k) : f.Alias;
    private string Name(string alias) => _s.Config.Folders.FirstOrDefault(f => f.Alias.Equals(alias, StringComparison.OrdinalIgnoreCase)) is { } f ? Name(f) : alias;

    private List<FolderRef> Folders => InSetup ? _setupFolders : _s.Config.Folders;

    public IReadOnlyList<object> Tiles
    {
        get
        {
            var active = Folders.Where(f => f.Active).ToList();
            var known = KnownFolder.All.Select(k => Tile(active.FirstOrDefault(f => f.Known == k), k));
            return [.. known, .. active.Where(f => f.Known is null).Select(f => Tile(f, null)), new AddTile(AddFolder)];
        }
    }

    /// <summary>Symbol, dark and light colour of the sheet of glass.</summary>
    private static (string Glyph, string Color, string Tint) Look(string? known) => known switch
    {
        KnownFolder.Desktop => ("\uE7F4", "#2B83D6", "#5AB4FF"), KnownFolder.Documents => ("\uE8A5", "#418FB0", "#8FDCFF"), KnownFolder.Pictures => ("\uE8B9", "#239A8F", "#4FD3C4"),
        KnownFolder.Videos => ("\uE714", "#8159C9", "#B494FF"), KnownFolder.Music => ("\uE8D6", "#DD6640", "#FF9F6B"), KnownFolder.Rest => ("\uE77B", "#667B8F", "#B4C6DC"), _ => ("\uE8B7", "#D99512", "#FFD15C")
    };

    private FolderTile Tile(FolderRef? f, string? known)
    {
        var (glyph, color, tint) = Look(known);
        var path = known is not null ? _s.Pc.KnownPath(known) : f!.Path!;
        var missing = f is not null && InApp && _s.Config.MissingFolders.Contains(f.Alias);
        var unsaved = f is not null && InApp && _s.SavedAt(f) is null;
        var info = missing ? T("Nicht gefunden") : unsaved ? T("Noch nicht gesichert") : _stats.TryGetValue(path, out var s) && s is { } v ? v.Count == 0 ? T("Leer") : Text.Size(v.Size) : T("Wird gezählt");
        return new(f is null ? KnownFolder.DefaultAlias(known!) : Name(f), info, glyph, color, tint, f is not null, missing || unsaved, path, new Command(() => ToggleAsync(f, known), () => !_s.Busy), known == KnownFolder.Rest);
    }

    private async Task ToggleAsync(FolderRef? f, string? known)
    {
        if (f is null)
        {
            var added = _s.AddFolder(Folders, known, null);
            FoldersChanged(F($"{Name(added)} ist ab der nächsten Sicherung dabei"));
            return;
        }
        if (InApp && !await AskAsync(F($"{Name(f)} nicht mehr sichern?"), T("Deine Originale bleiben. Die Kopien im Backup werden nach 30 Tagen gelöscht."), T("Entfernen"))) return;
        if (_s.Busy) return;
        _s.Deactivate(Folders, f);
        FoldersChanged(F($"{Name(f)} wird nicht mehr gesichert"));
    }

    private void FoldersChanged(string message)
    {
        if (InApp) { _s.Save(); Message = message; }
        MeasureFolders();
        RaiseAll();
    }

    public ICommand AddFolder => new Command(async () =>
    {
        if (PickFolder() is not { } path || _s.Busy) return;
        var target = InSetup ? null : _s.Target?.DriveRoot;
        var kind = KnownFolder.All.FirstOrDefault(k => PathOf.Normalize(_s.Pc.KnownPath(k)).Equals(PathOf.Normalize(path), StringComparison.OrdinalIgnoreCase));
        var (block, by) = _s.CheckFolder(path, Folders.Where(f => f.Active), target);
        if (block != BackupService.FolderBlock.None)
        {
            await AskAsync(T("Dieser Ordner geht nicht"), block switch
            {
                BackupService.FolderBlock.AlreadyIncluded => F($"Er wird schon mit „{Name(by!)}“ gesichert."),
                BackupService.FolderBlock.OnBackupDrive => T("Er liegt auf dem Backup-Laufwerk. Geht das Laufwerk kaputt, wären Original und Kopie weg."),
                BackupService.FolderBlock.WholeDrive => T("Bitte wähle einen einzelnen Ordner statt eines ganzen Laufwerks."),
                _ => T("Das ist ein Systemordner. Windows und Programme installierst du im Ernstfall einfach neu.")
            }, T("Verstanden"), info: true);
            return;
        }
        var f = _s.AddFolder(Folders, kind, kind is null ? path : null);
        FoldersChanged(F($"{Name(f)} ist ab der nächsten Sicherung dabei"));
    }, () => !_s.Busy);

    private static string? PickFolder()
    {
        var d = new Microsoft.Win32.OpenFolderDialog { Title = T("Ordner auswählen") };
        return d.ShowDialog(App.Current.MainWindow) == true ? d.FolderName : null;
    }

    private async void MeasureFolders()
    {
        var active = Folders.Where(f => f.Active).Select(f => f.Clone()).ToList();
        var sources = KnownFolder.All.Select(k => new FolderRef { Known = k }).Concat(active.Where(f => f.Known is null)).Select(f => (Folder: f, Path: f.Resolve(_s.Pc)!)).ToList();
        foreach (var (_, p) in sources) _stats.TryAdd(p, null);
        foreach (var (f, p) in sources)
        {
            _stats[p] = await Task.Run(() => { var s = f.ScanSource(_s.Pc, active); return (s.Files.Count, s.Files.Values.Sum(m => m.CloudOnly ? 0 : m.Size)); });
            RaiseAll();
        }
    }

    private long? Need(IEnumerable<FolderRef> folders)
    {
        long sum = 0;
        foreach (var f in folders.Where(f => f.Active))
        {
            if (f.Resolve(_s.Pc) is not { } p || !_stats.TryGetValue(p, out var s) || s is not { } v) return null;
            sum += v.Size;
        }
        return sum;
    }

    // ---- Drives and time

    /// <summary>The drive picked in the setup, or the most suitable one.</summary>
    private string? SetupDrive
    {
        get
        {
            var ok = _s.Drives.Where(d => DriveProblem(d) is null).ToList();
            return ok.Any(d => d.Root == _setupDrive) ? _setupDrive : ok.OrderBy(d => d.Kind switch { DriveKind.External => 0, DriveKind.Internal => 1, DriveKind.UsbStick => 2, _ => 3 }).FirstOrDefault()?.Root;
        }
    }

    private string? DriveProblem(DriveEntry d)
    {
        var (block, folder) = _s.CheckDrive(d, Folders.Where(f => f.Active));
        if (block == BackupService.DriveBlock.HoldsSource) return F($"Enthält deinen Ordner {Name(folder!)}");
        if (block == BackupService.DriveBlock.SameDisk) return T("Gleiche Festplatte wie deine Dateien");
        return Need(Folders) is { } n && n > d.Free && d.Root != _s.Target?.DriveRoot ? T("Zu klein") : null;
    }

    private static string KindOf(DriveKind k) => k switch { DriveKind.Internal => T("Interne Festplatte"), DriveKind.External => T("Externe Festplatte"), DriveKind.UsbStick => T("USB-Stick"), _ => T("Netzlaufwerk") };

    /// <summary>Everything a backup could go to, in the setup and later.</summary>
    public IReadOnlyList<DriveCard> DriveCards
    {
        get
        {
            var chosen = InSetup ? SetupDrive : _s.Target?.DriveRoot;
            // Windows' own disk can never be used, so it would only distract.
            var cards = _s.Drives.Where(d => !PathOf.IsInside(Environment.SystemDirectory, d.Root)).OrderBy(d => d.Kind).Select(d =>
            {
                var problem = DriveProblem(d);
                var on = d.Root == chosen;
                return new DriveCard(KindOf(d.Kind), BackupService.DisplayName(d), !on && problem is not null ? problem : F($"{Text.Size(d.Free)} frei"), "", on, on || problem is null && CanChange,
                    new Command(async () =>
                    {
                        if (InSetup) { _setupDrive = d.Root; RaiseAll(); }
                        else if (!on) await SwitchAsync(d);
                    }), d.Kind switch { DriveKind.UsbStick => "stick", DriveKind.Network => "nas", _ => "drive" }, IsNew(d.Root));
            }).ToList();
            var far = _s.NetTarget;
            if (InApp && _s.Target is null && _s.EmptyDrive is null) cards.Insert(0, new(far is null ? T("Backup-Laufwerk") : T("Netzlaufwerk"), _s.Config.DriveName, DriveText, "warn", true, true, new Command(() => far is null ? Task.CompletedTask : ConnectAsync(new(far.Host, far.Name), Inside(far.Root)), () => CanChange), far is null ? "drive" : "nas"));
            foreach (var d in _devices.Where(d => _s.Drives.All(x => x.Letter != @"\\" + d.Name) && !(InApp && far?.Name == d.Name)))
                cards.Add(new(T("Netzlaufwerk"), d.Name, d.Name == _connecting ? T("Verbindet …") : T("Anmelden"), "link", false, CanChange && _connecting is null, new Command(() => ConnectAsync(d)), "nas", IsNew(d.Name)));
            return cards;
        }
    }
    public bool NoDrives => DriveCards.Count == 0 && !Unformatted;
    public bool Unformatted => _s.Unformatted;

    /// <summary>A drive that was just plugged in slides into the list.</summary>
    private bool IsNew(string root)
    {
        if (_seenDrives.TryGetValue(root, out var since)) return since > 0 && Environment.TickCount64 - since < 400;
        _seenDrives[root] = _drivesShown ? Environment.TickCount64 : 0;
        return _drivesShown;
    }
    private readonly Dictionary<string, long> _seenDrives = [];
    private bool _drivesShown;

    /// <summary>The backup is gone from its drive: start a new one there.</summary>
    private async Task RenewAsync(DriveEntry d)
    {
        if (!await AskAsync(T("Neu sichern?"), F($"Auf {DriveName} entsteht ein neues Backup. Liegt das alte im Papierkorb, stelle es lieber dort wieder her. Die App findet es dann von selbst."), T("Neu sichern"))) return;
        Go(Page.Home);
        await _s.SwitchDriveAsync(d.Root);
    }

    private async Task SwitchAsync(DriveEntry d)
    {
        if (d == _s.EmptyDrive) { await RenewAsync(d); return; }
        var name = BackupService.DisplayName(d);
        if (!await AskAsync(F($"Zu {name} wechseln?"), F($"Das Backup auf {_s.Config.DriveName} bleibt dort liegen, wird aber nicht mehr aktualisiert."), T("Wechseln"))) return;
        Go(Page.Home);
        await _s.SwitchDriveAsync(d.Root);
    }

    public IReadOnlyList<HourItem> Hours { get; } = [.. Enumerable.Range(0, 24).Select(h => new HourItem(h, DateTime.Today.AddHours(h).ToString("t", L.Culture)))];
    public int Hour
    {
        get => InSetup ? _setupHour : _s.Config.Hour;
        set { if (InSetup) _setupHour = value; else if (value != _s.Config.Hour) _s.SetHour(value); Raise(); Raise(nameof(NextText)); }
    }

    /// <summary>The switch for the daily backup.</summary>
    public bool Automatic
    {
        get => InSetup ? !_setupManual : !_s.Config.Manual;
        set { if (InSetup) _setupManual = !value; else if (value == _s.Config.Manual) _s.SetAutomatic(value); RaiseAll(); }
    }
    public string AutomaticText => Automatic ? T("Jeden Tag") : T("Nur von Hand");
    public string AutomaticHint => Automatic ? T("Die App startet mit Windows. War der PC aus, holt sie die Sicherung nach.") : T("Du startest jede Sicherung selbst. Nach 14 Tagen erinnert dich die App.");
    public string Slogan => Automatic ? T("Täglich gesichert.") : T("Per Klick gesichert.");

    private async Task FetchAsync(BackupSet f)
    {
        var r = await _s.FetchForeignAsync(f);
        Message = r.Complete && r.Restored == 0 ? T("Alles schon da") : Summary(r);
    }

    private async Task DeleteForeignAsync(BackupSet f)
    {
        if (!await AskAsync(T("Älteres Backup löschen?"), T("Die Dateien darin sind dann endgültig weg."), T("Löschen"), danger: true)) return;
        var ok = await _s.DeleteAsync(f.Root);
        await FindForeignAsync();
        Message = ok ? T("Gelöscht") : T("Einiges ließ sich nicht löschen");
    }
}
