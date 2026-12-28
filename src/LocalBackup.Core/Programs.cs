using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace LocalBackup.Core;

public interface IPrograms
{
    /// <summary>Programs the user installed, or null if they could not be determined.</summary>
    Task<List<ProgramEntry>?> ListAsync(CancellationToken ct = default);
    Task<bool> InstallAsync(string id, CancellationToken ct = default);
}

/// <summary>Uses winget, the package manager that comes with Windows. It works without a Microsoft account.</summary>
public sealed class WindowsPrograms : IPrograms
{
    // Building blocks that other programs bring along, and parts of Windows.
    private static readonly string[] HiddenIds = ["Microsoft.VCLibs.", "Microsoft.VCRedist.", "Microsoft.UI.Xaml.", "Microsoft.WindowsAppRuntime.", "Microsoft.DotNet.Native.", "Microsoft.DotNet.Runtime.", "Microsoft.DotNet.DesktopRuntime.", "Microsoft.DotNet.AspNetCore.", "Microsoft.AppInstaller", "Microsoft.Edge", "Microsoft.WindowsTerminal", "Microsoft.OneDrive"];
    private static readonly string[] HiddenNames = ["Microsoft Windows ", "Microsoft Edge", "Microsoft Update Health", "Microsoft Visual C++", "Microsoft OneDrive", "Windows ", "NVIDIA ", "AMD ", "Intel", "Realtek "];

    public async Task<List<ProgramEntry>?> ListAsync(CancellationToken ct = default)
    {
        var known = new List<ProgramEntry>();
        var file = Path.Combine(Path.GetTempPath(), $"lb-{Guid.NewGuid():N}.json");
        try
        {
            // The table is translated and has no fixed layout, the export has no names. Together they are reliable.
            var export = await RunAsync(["export", "--output", file, "--source", "winget", "--disable-interactivity"], TimeSpan.FromMinutes(2), ct);
            var list = await RunAsync(["list", "--source", "winget", "--disable-interactivity"], TimeSpan.FromMinutes(2), ct);
            if (export.Code != 0 || list.Code != 0 || !File.Exists(file)) return null;
            known = Combine(await File.ReadAllTextAsync(file, ct), list.Output);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or System.ComponentModel.Win32Exception) { return null; }
        finally { FileCopy.TryDelete(file); }
        return Merge(known, RegistryNames());
    }

    public static List<ProgramEntry> Combine(string exportJson, string table)
    {
        using var doc = JsonDocument.Parse(exportJson);
        var ids = doc.RootElement.GetProperty("Sources").EnumerateArray().SelectMany(s => s.GetProperty("Packages").EnumerateArray()).Select(p => p.GetProperty("PackageIdentifier").GetString()!).Distinct();
        var lines = table.Split('\n').Select(l => l[(l.LastIndexOf('\r', Math.Max(0, l.TrimEnd().Length - 1)) + 1)..].TrimEnd()).ToList();
        return [.. ids.Select(id =>
        {
            var name = lines.Select(l => (Line: l, At: (l + " ").IndexOf(" " + id + " ", StringComparison.OrdinalIgnoreCase))).Where(x => x.At > 0).Select(x => x.Line[..x.At].Trim().TrimEnd('…')).FirstOrDefault(n => n.Length > 0);
            return new ProgramEntry(name ?? id, id);
        })];
    }

    public static List<ProgramEntry> Merge(List<ProgramEntry> known, IEnumerable<string> registry)
    {
        var result = known.Where(k => !HiddenIds.Any(h => k.Id!.StartsWith(h, StringComparison.OrdinalIgnoreCase))).ToList();
        foreach (var n in registry.Distinct(StringComparer.OrdinalIgnoreCase))
            if (!HiddenNames.Any(h => n.StartsWith(h, StringComparison.OrdinalIgnoreCase)) && !known.Any(k => n.StartsWith(k.Name, StringComparison.OrdinalIgnoreCase)))
                result.Add(new(n, null));
        return [.. result.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    private static List<string> RegistryNames()
    {
        var names = new List<string>();
        foreach (var (root, view) in new[] { (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32), (RegistryHive.CurrentUser, RegistryView.Default) })
        {
            using var hive = RegistryKey.OpenBaseKey(root, view);
            using var all = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall");
            foreach (var sub in all?.GetSubKeyNames() ?? [])
            {
                using var k = all!.OpenSubKey(sub);
                if (k?.GetValue("DisplayName") is string { Length: > 0 } n && k.GetValue("SystemComponent") is not 1 && k.GetValue("ParentKeyName") is null && k.GetValue("ReleaseType") is null) names.Add(n.Trim());
            }
        }
        return names;
    }

    public async Task<bool> InstallAsync(string id, CancellationToken ct = default)
    {
        if (!IsValidId(id)) return false;
        try { return (await RunAsync(["install", "--id", id, "--exact", "--source", "winget", "--silent", "--accept-package-agreements", "--disable-interactivity"], TimeSpan.FromMinutes(30), ct)).Code == 0; }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    /// <summary>The list is read from a drive, so it must not be able to smuggle in options.</summary>
    public static bool IsValidId(string id) => id.Length is > 2 and < 200 && char.IsLetterOrDigit(id[0]) && id.All(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' or '+');

    private static async Task<(int Code, string Output)> RunAsync(string[] args, TimeSpan limit, CancellationToken ct)
    {
        var info = new ProcessStartInfo("winget.exe", args) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardInput = true, StandardOutputEncoding = Encoding.UTF8 };
        using var p = Process.Start(info)!;
        p.StandardInput.Close();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(limit);
        try
        {
            var text = await p.StandardOutput.ReadToEndAsync(timeout.Token);
            await p.WaitForExitAsync(timeout.Token);
            return (p.ExitCode, text);
        }
        catch (OperationCanceledException) { try { p.Kill(true); } catch (InvalidOperationException) { } return (-1, ""); }
    }
}
