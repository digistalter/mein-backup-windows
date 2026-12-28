using System.Windows.Input;
using LocalBackup.Core;
using static LocalBackup.App.L;

namespace LocalBackup.App;

public sealed class ProgramRow : Observable
{
    public required string Name { get; init; }
    public string State { get; init; } = "";
    public bool Installed { get; init; }
    public bool Warn { get; init; }
    public bool CanPick { get; init; }
    public required Action<bool> Picked { get; init; }
    private bool _on;
    public bool On { get => _on; set { if (Set(ref _on, value)) Picked(value); } }
}

/// <summary>The list of installed programs and bringing them back after a reinstallation.</summary>
public sealed partial class MainViewModel
{
    private readonly HashSet<string> _unpicked = [], _failed = [];
    private (string Name, int Index, int Count)? _install;
    private DateTimeOffset _programsRead;

    public async Task RefreshProgramsDailyAsync()
    {
        if (_s.Now - _programsRead > TimeSpan.FromHours(20) && !Installing) await RefreshProgramsAsync();
    }

    private async Task RefreshProgramsAsync()
    {
        _programsRead = _s.Now;
        if (await Task.Run(() => _programs.ListAsync()) is { } list) await _s.SetProgramsAsync(list);
        RaiseAll();
    }

    public bool HasMissing => _s.MissingPrograms.Count > 0;
    public bool Installing => _install is not null;
    public bool ShowProgramsHint => InApp && HasMissing && !_s.Running;
    public string ProgramsHint => _s.MissingPrograms.Count == 1 ? T("1 Programm fehlt noch") : F($"{_s.MissingPrograms.Count} Programme fehlen noch");
    public ICommand OpenPrograms => new Command(() => { Go(Page.Restore); _tab = RestoreTab.Programs; RaiseAll(); });
    private Panel ProgramsPanel => _install is { } i ? new(Mood.Returning, F($"{i.Index + 1} von {i.Count}"), F($"Installiere {i.Name}"))
        : HasMissing ? new(Mood.Good, _s.MissingPrograms.Count == 1 ? T("1 Programm fehlt") : F($"{_s.MissingPrograms.Count} Programme fehlen"), T("Mit „Installieren“ akzeptierst du die Lizenzen"), new(Picked.Count > 0 ? F($"{Picked.Count} installieren") : T("Installieren"), InstallPrograms), new(T("Ausblenden"), ForgetPrograms, false))
        : _s.Config.Programs.Count == 0 ? new(Mood.Good, T("Keine Programme"), T("Die App sucht morgen noch einmal"))
        : new(Mood.Good, _s.Config.Programs.Count == 1 ? T("1 Programm") : F($"{_s.Config.Programs.Count} Programme"), T("Nach einer Neuinstallation holt die App sie zurück"));

    private List<ProgramEntry> Listed => [.. _s.MissingPrograms.Concat(_s.Config.Programs).Where(p => !Searching || p.Name.Contains(_query.Trim(), StringComparison.CurrentCultureIgnoreCase))];
    private List<ProgramEntry> Picked => [.. _s.MissingPrograms.Where(p => p.Id is not null && !_unpicked.Contains(p.Id))];

    public IReadOnlyList<ProgramRow> ProgramRows
    {
        get
        {
            var missing = _s.MissingPrograms;
            return [.. Listed.Select(p =>
            {
                var gone = missing.Contains(p);
                var failed = gone && p.Id is not null && _failed.Contains(p.Id);
                return new ProgramRow
                {
                    Name = p.Name, CanPick = gone && p.Id is not null && !Installing, Warn = gone && (p.Id is null || failed),
                    Installed = !gone, State = !gone ? "" : p.Id is null ? T("Selbst installieren") : failed ? T("Hat nicht geklappt") : "",
                    Picked = on => { if (p.Id is null) return; if (on) _unpicked.Remove(p.Id); else _unpicked.Add(p.Id); Raise(nameof(RestoreButtons)); CommandManager.InvalidateRequerySuggested(); },
                    // Last, because setting it already uses Picked.
                    On = gone && p.Id is not null && !_unpicked.Contains(p.Id)
                };
            })];
        }
    }

    private ICommand InstallPrograms => new Command(async () =>
    {
        var picked = Picked;
        var done = 0;
        _failed.Clear(); Message = "";
        try
        {
            for (var i = 0; i < picked.Count; i++)
            {
                _install = (picked[i].Name, i, picked.Count); RaiseAll();
                if (await _programs.InstallAsync(picked[i].Id!)) done++;
                else { _failed.Add(picked[i].Id!); _unpicked.Add(picked[i].Id!); }
            }
        }
        finally { _install = null; }
        await RefreshProgramsAsync();
        Message = done == 1 ? T("1 Programm installiert") : F($"{done} Programme installiert");
    }, () => !Installing && Picked.Count > 0);

    private ICommand ForgetPrograms => new Command(async () => { await _s.ForgetMissingProgramsAsync(); }, () => !Installing && CanChange);
}
