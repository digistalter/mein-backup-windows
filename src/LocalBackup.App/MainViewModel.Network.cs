using System.Windows.Input;
using LocalBackup.Core;
using static LocalBackup.App.L;

namespace LocalBackup.App;

/// <summary>Storage in the home network: searching, signing in and choosing a folder.</summary>
public sealed partial class MainViewModel
{
    private readonly INetwork _net;
    private readonly List<NetDevice> _devices = [];
    private string? _connecting;
    /// <summary>The search for devices is running.</summary>
    public bool Seeking { get; private set; }

    private async void Seek()
    {
        if (Seeking) return;
        Seeking = true; _devices.Clear(); RaiseAll();
        try
        {
            var ui = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            await _net.DiscoverAsync(d => ui.BeginInvoke(() => { if (_devices.All(x => x.Name != d.Name)) { _devices.Add(d); RaiseAll(); } }), default);
        }
        finally { Seeking = false; RaiseAll(); }
    }

    /// <summary>For a device the search did not find.</summary>
    public ICommand AddByAddress => new Command(async () =>
    {
        var d = await AskAsync(new DialogModel
        {
            Title = T("Nicht dabei?"), Text = T("Festplatte oder USB-Stick: einfach anstecken, sie erscheinen von selbst. Für ein Netzlaufwerk gib hier die Adresse ein."),
            Ok = T("Weiter"), ByAddress = true, Ready = x => Address(x.Address) is not null
        });
        if (d is not null && Address(d.Address) is var (host, folder)) await ConnectAsync(new(host, host), folder);
    }, () => CanChange && _connecting is null);

    /// <summary>Understands <c>\\NAS\Backup</c>, <c>smb://NAS/Backup</c> and just <c>NAS</c>.</summary>
    private static (string Host, string? Folder)? Address(string text)
    {
        var s = text.Trim().Replace('/', '\\');
        if (s.StartsWith("smb:", StringComparison.OrdinalIgnoreCase)) s = s[4..];
        var parts = s.Trim('\\').Split('\\', 2);
        return parts[0].Length == 0 || parts[0].Any(c => char.IsWhiteSpace(c) || c is ':' or '"' or '*' or '?' or '<' or '>' or '|') ? null : (parts[0], parts.Length > 1 && parts[1].Length > 0 ? parts[1] : null);
    }

    private async Task ConnectAsync(NetDevice device, string? folder = null)
    {
        if (_connecting is not null) return;
        _connecting = device.Name; RaiseAll();
        try
        {
            if (await PlaceAsync(device, folder) is not { } root) return;
            await _s.AddPlaceAsync(new(root, device.Name, device.Host));
            if (_s.Drives.FirstOrDefault(d => d.Root == root) is not { } drive) { await NotThereAsync(device.Name); return; }
            if (!InSetup) { if (_s.Target?.DriveRoot != root) await SwitchAsync(drive); return; }
            _setupDrive = root;
            await FindForeignAsync();
            // There is a backup already, maybe the one this PC had before.
            if (_foreign.FindIndex(f => f.DriveRoot == root) is >= 0 and var i) { _foreignPick = i; _skipFound = false; }
        }
        finally { _connecting = null; RaiseAll(); }
    }

    private Task NotThereAsync(string name) => AskAsync(F($"{name} nicht erreichbar"), T("Ist das Gerät eingeschaltet und im selben Netzwerk?"), T("Verstanden"), info: true);

    /// <summary>Leads to a folder that a backup can really use, or null if the user gave up.</summary>
    private async Task<string?> PlaceAsync(NetDevice device, string? folder)
    {
        if (!await _net.IsThereAsync(device.Host)) { await NotThereAsync(device.Name); return null; }
        string user = "", error = "";
        var signedIn = false;
        while (true)
        {
            var places = await _net.FoldersAsync(device.Host, folder);
            if (places.Count > 0) return await ChooseAsync(device, places);
            if (signedIn)
            {
                await AskAsync(T("Kein Ordner gefunden"), folder is null ? F($"Gib auf {device.Name} einen Ordner frei, in den {user} schreiben darf.") : F($"Auf {device.Name} gibt es keinen Ordner „{folder}“, den {user} öffnen darf."), T("Verstanden"), info: true);
                return null;
            }
            // Windows may know the login already, so ask only now.
            var d = await AskAsync(new DialogModel { Title = F($"Bei {device.Name} anmelden"), Text = T("Windows merkt sich die Anmeldung. Mit einem eigenen Benutzer pro Person bleiben deine Dateien privat."), Ok = T("Anmelden"), Login = true, User = user, Error = error, Ready = x => x.User.Trim().Length > 0 });
            if (d is null) return null;
            user = d.User.Trim();
            var result = await _net.LoginAsync(device.Host, user, d.Password);
            if (result == LoginResult.Unreachable) { await NotThereAsync(device.Name); return null; }
            signedIn = result == LoginResult.Ok;
            error = result switch { LoginResult.Denied => T("Benutzer oder Passwort stimmt nicht"), LoginResult.OtherUser => T("Windows ist dort noch mit einem anderen Benutzer verbunden. Starte den PC neu und versuche es noch einmal."), _ => "" };
        }
    }

    private async Task<string?> ChooseAsync(NetDevice device, IReadOnlyList<DriveEntry> places)
    {
        var place = places[0];
        if (places.Count > 1)
        {
            var choices = places.Select(p => new Choice { Label = Inside(p.Root), Note = F($"{Text.Size(p.Free)} frei"), Value = p }).ToList();
            if (await AskAsync(new DialogModel { Title = T("Welcher Ordner?"), Text = T("Dieser PC bekommt darin seinen eigenen Ordner."), Ok = T("Weiter"), Choices = choices, Ready = x => x.Choices.Any(c => c.On) }) is null) return null;
            place = (DriveEntry)choices.First(c => c.On).Value!;
        }
        var problem = await _net.TryOutAsync(place.Root) switch
        {
            PlaceResult.Ok => null,
            PlaceResult.ReadOnly => F($"In den Ordner „{place.Label}“ darfst du nicht schreiben."),
            PlaceResult.NoDates => F($"{device.Name} merkt sich nicht, wann eine Datei geändert wurde. Ohne das erkennt die App keine Änderungen."),
            PlaceResult.ThisPc => T("Das ist dieser PC. Geht er kaputt, wären Original und Kopie weg."),
            _ => T("Ist das Gerät eingeschaltet und im selben Netzwerk?")
        };
        if (problem is null) return place.Root;
        await AskAsync(T("Dieser Ordner geht nicht"), problem, T("Verstanden"), info: true);
        return null;
    }

    /// <summary>The path below the device: <c>\\NAS\Backup\</c> becomes <c>Backup</c>.</summary>
    private static string Inside(string root) => root.StartsWith(@"\\", StringComparison.Ordinal) ? string.Join('\\', root.Trim('\\').Split('\\')[1..]) : System.IO.Path.GetFileName(root.TrimEnd('\\'));
}
