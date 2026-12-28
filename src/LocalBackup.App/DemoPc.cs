using System.IO;
using LocalBackup.Core;

namespace LocalBackup.App;

/// <summary>
/// A pretend PC for trying things out and for screenshots: <c>LocalBackup.exe --demo C:\Temp\demo</c>.
/// Uses PC\... as Windows folders, every folder in Laufwerke\ as a drive ("E Backup-Platte") and Netz\DXP2800\Backup as a folder in the network. Never touches real data.
/// </summary>
public sealed class DemoPc(string root) : IPc
{
    public string Name => "DEMO-PC";
    public string UserProfile => Path.Combine(root, "PC");
    public string KnownPath(string kind) => kind == KnownFolder.Rest ? UserProfile : Path.Combine(UserProfile, kind switch { KnownFolder.Documents => "Dokumente", KnownFolder.Pictures => "Bilder", KnownFolder.Music => "Musik", _ => kind });
    public int? DiskOf(string path) => null;
    public bool HasUnformatted() => Directory.Exists(Path.Combine(root, "Unformatiert"));
    public DriveEntry? Share(string place) => Directory.Exists(place) ? new(place, Path.GetFileName(place.TrimEnd('\\')), DriveKind.Network, "NTFS", 7450L << 30, 5350L << 30, null) : null;
    public IReadOnlyList<DriveEntry> Drives()
    {
        var dir = Path.Combine(root, "Laufwerke");
        if (!Directory.Exists(dir)) return [];
        return [.. Directory.GetDirectories(dir).Order().Select(d =>
        {
            var name = Path.GetFileName(d);
            var stick = name[0] == 'F';
            long size = stick ? 64L << 30 : 2000L << 30, free = stick ? 51L << 30 : 1240L << 30;
            return new DriveEntry(d + "\\", name[2..], stick ? DriveKind.UsbStick : name[0] == 'D' ? DriveKind.Internal : DriveKind.External, "NTFS", size, free, null) { Letter = name[0] + ":" };
        })];
    }
}

/// <summary>Invented programs. The file Programme.txt lists what is "installed"; delete lines to play a fresh PC.</summary>
public sealed class DemoPrograms(string root) : IPrograms
{
    private static readonly ProgramEntry[] All = [new("Bitwarden", "Demo.Bitwarden"), new(L.Language == "de" ? "Druckersoftware" : "Printer software", null), new("Firefox", "Demo.Firefox"), new("LibreOffice", "Demo.LibreOffice"), new("Visual Studio Code", "Demo.Code"), new("VLC", "Demo.VLC")];
    private string FilePath => Path.Combine(root, "Programme.txt");

    public Task<List<ProgramEntry>?> ListAsync(CancellationToken ct = default)
    {
        if (!File.Exists(FilePath)) File.WriteAllLines(FilePath, All.Select(p => p.Name));
        var names = File.ReadAllLines(FilePath);
        return Task.FromResult<List<ProgramEntry>?>([.. All.Where(p => names.Contains(p.Name))]);
    }

    public async Task<bool> InstallAsync(string id, CancellationToken ct = default)
    {
        await Task.Delay(700, ct);
        if (id == "Demo.VLC") return false; // one failure, to show how it looks
        File.AppendAllLines(FilePath, All.Where(p => p.Id == id).Select(p => p.Name));
        return true;
    }
}

/// <summary>Pretended devices: every folder in Netz\ is one, its folders are what it offers. The password is "demo".</summary>
public sealed class DemoNetwork(string root, IPc pc) : INetwork
{
    private readonly HashSet<string> _signedIn = [];
    private string Dir(string host) => Path.Combine(root, "Netz", host);

    public async Task DiscoverAsync(Action<NetDevice> found, CancellationToken ct)
    {
        await Task.Delay(700, ct);
        if (Directory.Exists(Dir(""))) foreach (var d in Directory.GetDirectories(Dir("")).OrderDescending()) { found(new(Path.GetFileName(d), Path.GetFileName(d))); await Task.Delay(700, ct); }
        await Task.Delay(700, ct);
    }
    public Task<bool> IsThereAsync(string host) => Task.FromResult(Directory.Exists(Dir(host)));
    public async Task<LoginResult> LoginAsync(string host, string user, string password)
    {
        await Task.Delay(400);
        if (password != "demo") return LoginResult.Denied;
        _signedIn.Add(host);
        return LoginResult.Ok;
    }
    public Task<IReadOnlyList<DriveEntry>> FoldersAsync(string host, string? folder = null) => Task.FromResult<IReadOnlyList<DriveEntry>>(!_signedIn.Contains(host) ? [] :
        [.. Directory.GetDirectories(Dir(host)).Where(d => folder is null || Path.GetFileName(d).Equals(folder, StringComparison.OrdinalIgnoreCase)).Select(d => pc.Share(d + "\\")!)]);
    public Task<PlaceResult> TryOutAsync(string place) => Task.FromResult(WindowsNetwork.TryOut(place));
}
