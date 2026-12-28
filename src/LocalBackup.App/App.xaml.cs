using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using LocalBackup.Core;
using Forms = System.Windows.Forms;
using static LocalBackup.App.L;

namespace LocalBackup.App;

public partial class App
{
    private static string _dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LocalBackup");
    private Mutex? _single;
    private EventWaitHandle? _show;
    private BackupService _service = null!;
    private MainViewModel _vm = null!;
    private MainWindow _window = null!;
    private Forms.NotifyIcon? _tray;
    private TrayPopup? _popup;
    private DispatcherTimer? _drivesTimer;
    private bool _awake;

    public static bool IsDemo { get; private set; }
    /// <summary>"light" or "dark" to override Windows in the demo, for screenshots.</summary>
    public static string? DemoTheme { get; private set; }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Once the app is running, an unexpected error must not end it: then nothing would be backed up any more.
        DispatcherUnhandledException += (_, x) => { LogError(x.Exception); x.Handled = _window is not null; };
        AppDomain.CurrentDomain.UnhandledException += (_, x) => { if (x.ExceptionObject is Exception ex) LogError(ex); };
        var lang = Array.IndexOf(e.Args, "--lang");
        L.Start(lang >= 0 && lang + 1 < e.Args.Length ? e.Args[lang + 1] : null);
        IPc pc = new WindowsPc();
        INetwork network = new WindowsNetwork(pc);
        IPrograms programs = new WindowsPrograms();
        var id = "LocalBackup";
        var demo = Array.IndexOf(e.Args, "--demo");
        if (demo >= 0 && demo + 1 < e.Args.Length)
        {
            var dir = Path.GetFullPath(e.Args[demo + 1]);
            pc = new DemoPc(dir); network = new DemoNetwork(dir, pc); programs = new DemoPrograms(dir); _dataDir = Path.Combine(dir, "Einstellungen"); IsDemo = true; id += "Demo" + Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes(dir.ToLowerInvariant()))[..Math.Min(150, dir.Length * 2)];
            DemoTheme = e.Args.Contains("--light") ? "light" : e.Args.Contains("--dark") ? "dark" : null;
        }
        var background = Autostart.StartedByWindows(e.Args);

        _single = new Mutex(true, @"Local\" + id, out var first);
        _show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\" + id + "Show");
        if (!first) { if (!background) _show.Set(); Shutdown(); return; }
        ThreadPool.RegisterWaitForSingleObject(_show, (_, _) => Dispatcher.BeginInvoke(Open), null, -1, false);

        _service = new BackupService(pc, _dataDir);
        // Started by Windows before the setup was finished: nothing to do yet.
        if (background && !_service.Config.SetupDone && !_service.Config.Recovering) { Shutdown(); return; }

        Theme.Start();
        _vm = new MainViewModel(_service, programs, network);
        _window = new MainWindow { DataContext = _vm };
        MainWindow = _window;
        new WindowInteropHelper(_window).EnsureHandle();
        _window.DrivesChanged += OnDrivesChanged;
        CreateTray();
        _service.Changed += () => { UpdateTray(); KeepAwake(); };
        _service.Notified += Notify;
        Native.OnSessionEnd(End);
        Microsoft.Win32.SystemEvents.PowerModeChanged += (_, x) => { if (x.Mode == Microsoft.Win32.PowerModes.Resume) Dispatcher.BeginInvoke(OnDrivesChanged); };

        System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += (_, _) => { if (_service.NetTarget is not null) Dispatcher.BeginInvoke(OnDrivesChanged); };

        if (!background || _service.Config.Recovering) Open();
        if (_service.Config.SetupDone) await _vm.CheckAutostartAsync();
        await _vm.StartAsync();
        // Leave the PC some air right after signing in.
        if (background) await Task.Delay(TimeSpan.FromSeconds(45));
        var timer = new DispatcherTimer(TimeSpan.FromSeconds(20), DispatcherPriority.Background, async (_, _) => { await _service.TickAsync(); await _vm.RefreshProgramsDailyAsync(); }, Dispatcher);
        timer.Start();
        await _service.TickAsync();
    }

    /// <summary>Drives report several events in a row and need a moment before they can be read.</summary>
    private void OnDrivesChanged()
    {
        if (_drivesTimer is null)
        {
            _drivesTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            _drivesTimer.Tick += async (_, _) => { _drivesTimer.Stop(); await _vm.DrivesChangedAsync(); };
        }
        _drivesTimer.Stop(); _drivesTimer.Start();
    }

    private void KeepAwake()
    {
        var needed = _service.Running || _service.Busy;
        if (needed != _awake) Native.KeepAwake(_awake = needed);
    }

    private void CreateTray()
    {
        using var stream = GetResourceStream(new Uri("Assets/App.ico", UriKind.Relative)).Stream;
        _tray = new Forms.NotifyIcon { Icon = new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize), Text = T("Mein Backup") };
        _tray.MouseUp += (_, _) => ShowPopup();
        _tray.BalloonTipClicked += (_, _) => Open();
        UpdateTray();
    }

    private void UpdateTray()
    {
        if (_tray is null) return;
        _tray.Visible = _service.Config.SetupDone;
        var t = T("Mein Backup") + ": " + _vm.HeroHead;
        _tray.Text = t.Length > 63 ? t[..63] : t;
    }

    private void ShowPopup()
    {
        if (_popup is not null) return;
        _popup = new TrayPopup { DataContext = _vm };
        _popup.Closed += (_, _) => _popup = null;
        _popup.Show();
        Native.ToFront(new WindowInteropHelper(_popup).Handle);
    }

    private void Balloon(string title, string text) => _tray?.ShowBalloonTip(8000, title, text, Forms.ToolTipIcon.None);

    private void Notify(Notice n, LogEntry log)
    {
        var drive = _service.Config.DriveName;
        var (title, text) = n switch
        {
            Notice.DriveMissing when _service.EmptyDrive is not null => (T("Backup nicht gefunden"), F($"Auf {drive} fehlt der Ordner „Backup“")),
            Notice.DriveMissing when _service.NetTarget is { } n1 => (F($"{n1.Name} nicht erreichbar"), T("Unterwegs ist das normal. Zu Hause wird die Sicherung nachgeholt.")),
            Notice.DriveMissing => (T("Laufwerk fehlt"), F($"Schließe {drive} an. Die Sicherung wird dann nachgeholt.")),
            Notice.Interrupted when _service.NetTarget is not null => (T("Sicherung unterbrochen"), T("Zu Hause geht es automatisch weiter.")),
            Notice.Interrupted => (T("Sicherung unterbrochen"), T("Beim Anschließen des Laufwerks geht es automatisch weiter.")),
            Notice.Full => (F($"Zu wenig Platz auf {drive}"), T("Dein bisheriges Backup ist unverändert.")),
            Notice.Hint => (T("Sicherung mit Hinweisen"), _vm.HeroSub),
            Notice.Back => (_service.NetTarget is { } n2 ? F($"{n2.Name} ist wieder da") : F($"{drive} ist angeschlossen"), F($"Zuletzt gesichert: {Text.When(log.At, _service.Now)}. Klicke hier, um neu zu sichern.")),
            Notice.Reminder => (T("Zeit für eine Sicherung"), F($"Zuletzt gesichert: {Text.When(log.At, _service.Now)}. Klicke hier, um neu zu sichern.")),
            Notice.FirstDone when _service.Config.Manual && log.New > 0 => (T("Sicherung abgeschlossen"), F($"{Text.Files(log.New)} gesichert. Die nächste startest du selbst.")),
            Notice.FirstDone => (T("Sicherung abgeschlossen"), log.New == 0 ? T("Es gab noch keine Dateien zu sichern.") : F($"{Text.Files(log.New)} gesichert. Ab jetzt läuft alles von selbst.")),
            _ => (T("Sicherung fehlgeschlagen"), T("Die App versucht es in Kürze noch einmal."))
        };
        Balloon(title, text);
    }

    public void Open()
    {
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
        _vm.Opened();
    }

    public void WindowClosing()
    {
        // Without a finished setup there is nothing to do in the background.
        if (!_service.Config.SetupDone) { End(); return; }
        _window.Hide();
        if (_service.Config.TrayHintShown) return;
        _service.Config.TrayHintShown = true; _service.Save();
        Balloon(T("Mein Backup läuft im Hintergrund weiter"), T("Du findest es über das Symbol neben der Uhr."));
    }

    public async Task QuitAsync()
    {
        Open();
        if (await _vm.ConfirmQuitAsync()) End();
    }

    private void End()
    {
        _service.Shutdown();
        if (_tray is not null) { _tray.Visible = false; _tray.Dispose(); }
        _window.AllowClose = true;
        Shutdown();
    }

    public static void LogError(Exception e)
    {
        try
        {
            Directory.CreateDirectory(_dataDir);
            var path = Path.Combine(_dataDir, "errors.txt");
            if (File.Exists(path) && new FileInfo(path).Length > 1 << 20) File.Delete(path);
            File.AppendAllText(path, $"{DateTime.Now:s} {e}\n\n");
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
    }
}
