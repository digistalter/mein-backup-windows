using System.IO;
using System.Windows.Input;
using LocalBackup.Core;
using static LocalBackup.App.L;

namespace LocalBackup.App;

/// <summary>Kind: new, changed, deleted or warn.</summary>
public sealed record Chip(string Label, string Kind);
/// <summary>State of the dot in the timeline: "", quiet or warn.</summary>
public sealed record LogRow(string When, string State, IReadOnlyList<Chip> Chips, string Summary, bool Last, ICommand Open);
public sealed record EntryRow(string Name, string Folder, string Size, Chip Chip);
/// <summary>State: ok, bad, none or future.</summary>
public sealed record CalendarDay(string Number, string State, bool Today, bool Selected, string Tip, bool Enabled, ICommand Open);

/// <summary>The history: timeline, calendar and the details of a run.</summary>
public sealed partial class MainViewModel
{
    private LogEntry? _entry;
    public bool ShowLog => _entry is null;
    public bool ShowEntry => _entry is not null;
    public string LogTitle => _entry is null ? T("Verlauf") : Span(_entry);
    public ICommand LogBack => new Command(() => { if (_entry is null) Go(Page.Home); else Show(null); });
    private void Show(LogEntry? l) { _entry = l; RaiseAll(); }

    private static bool Saved(LogEntry l) => l.Outcome is Outcome.Ok or Outcome.NoChanges or Outcome.Hint or Outcome.Recovered;
    private static bool Quiet(LogEntry l) => l.Outcome == Outcome.NoChanges;

    private string Span(LogEntry l) => l.Runs == 1 ? Text.Cap(Text.Short(l.At, _s.Now))
        : l.From.LocalDateTime.Date == l.At.LocalDateTime.Date ? F($"{Text.Cap(Text.Short(l.From, _s.Now))} bis {Text.Time(l.At)}") : F($"{Text.Day(l.From, _s.Now)} bis {Text.Day(l.At, _s.Now)}");

    private static List<Chip> Chips(LogEntry l)
    {
        if (Quiet(l)) return [];
        if (!Saved(l)) return [new(Text.Of(l), "warn")];
        if (l.Outcome == Outcome.Recovered) return [new(F($"{Text.Files(l.Recovered)} zurückgeholt"), "new")];
        var list = new List<Chip>();
        if (l.New > 0) list.Add(new(F($"{l.New:N0} neu"), "new"));
        if (l.Changed > 0) list.Add(new(F($"{l.Changed:N0} geändert"), "changed"));
        if (l.Deleted > 0) list.Add(new(F($"{l.Deleted:N0} gelöscht"), "deleted"));
        if (l.Repaired > 0) list.Add(new(F($"{l.Repaired:N0} repariert"), "changed"));
        if (l.Skipped > 0) list.Add(new(F($"{l.Skipped:N0} übersprungen"), "warn"));
        if (l.MissingFolders.Count > 0) list.Add(new(T("Ordner fehlt"), "warn"));
        return list;
    }

    private static string Summary(LogEntry l) => Quiet(l) ? T("Nichts Neues") : Chips(l) is { Count: > 0 } c ? string.Join(", ", c.Select(x => x.Label)) : T("Aufgeräumt");

    public IReadOnlyList<LogRow> LogRows => [.. _s.Log.Select(l => new LogRow(Span(l), !Saved(l) || l.Outcome == Outcome.Hint ? "warn" : Quiet(l) ? "quiet" : "", Chips(l), Summary(l), l == _s.Log[^1], new Command(() => Show(l))))];

    public IReadOnlyList<EntryRow> EntryRows => _entry is null ? [] : [.. _entry.Items.OrderByDescending(i => i.Op == Op.Skipped).Select(i =>
        new EntryRow(Path.GetFileName(i.File), Path.Combine(Name(i.Folder), Path.GetDirectoryName(i.File) ?? ""), Text.Size(i.Size), new(Text.Of(i), i.Op switch { Op.Skipped => "warn", Op.Changed or Op.Repaired => "changed", Op.Deleted or Op.Purged => "deleted", _ => "new" })))];
    public bool HasEntryRows => _entry?.Items.Count > 0;
    public string EntryText
    {
        get
        {
            if (_entry is not { } l) return "";
            var why = l.MissingFolders.Count > 0 ? F($"{string.Join(", ", l.MissingFolders.Select(Name))} nicht gefunden") : l.Outcome == Outcome.Full ? F($"{Text.Size(l.BytesNeeded)} benötigt, {Text.Size(l.BytesFree)} frei") : l.Error;
            return why is null ? Summary(l) : $"{Summary(l)}: {why}";
        }
    }

    // ---- Calendar

    /// <summary>For every day the runs that touched it, newest first.</summary>
    private Dictionary<DateTime, List<LogEntry>> RunsByDay()
    {
        var days = new Dictionary<DateTime, List<LogEntry>>();
        foreach (var l in _s.Log)
            for (var d = l.At.LocalDateTime.Date; d >= l.From.LocalDateTime.Date; d = d.AddDays(-1))
                if (days.TryGetValue(d, out var list)) list.Add(l); else days[d] = [l];
        return days;
    }

    public IReadOnlyList<DayBar> Days
    {
        get
        {
            var runs = RunsByDay();
            return [.. Enumerable.Range(-13, 14).Select(i =>
            {
                var d = _s.Now.LocalDateTime.Date.AddDays(i);
                var on = runs.GetValueOrDefault(d);
                var state = on is null ? "" : on.Any(Saved) ? "ok" : "bad";
                return new DayBar(state, DayName(d) + ": " + (state switch { "ok" => T("gesichert"), "bad" => T("nicht gesichert"), _ => T("keine Sicherung") }));
            })];
        }
    }
    public string DaysLabel => F($"Verlauf öffnen, an {Days.Count(d => d.State == "ok")} der letzten 14 Tage gesichert");
    private string DayName(DateTime d) => d == _s.Now.LocalDateTime.Date ? Text.Cap(T("heute")) : d.ToString("d", L.Culture);

    public static IReadOnlyList<string> WeekDays => [.. Enumerable.Range(0, 7).Select(i => L.Culture.DateTimeFormat.AbbreviatedDayNames[((int)L.Culture.DateTimeFormat.FirstDayOfWeek + i) % 7].TrimEnd('.'))];

    public IReadOnlyList<CalendarDay> Calendar
    {
        get
        {
            var runs = RunsByDay();
            var today = _s.Now.LocalDateTime.Date;
            var first = today.AddDays(-28 - ((int)today.DayOfWeek - (int)L.Culture.DateTimeFormat.FirstDayOfWeek + 7) % 7);
            return [.. Enumerable.Range(0, 35).Select(i =>
            {
                var d = first.AddDays(i);
                var on = runs.GetValueOrDefault(d);
                var ok = on?.Where(Saved).ToList() ?? [];
                var pick = ok.FirstOrDefault(l => l.Items.Count > 0) ?? ok.FirstOrDefault() ?? on?.FirstOrDefault();
                return new CalendarDay(d.Day.ToString(L.Culture), d > today ? "future" : on is null ? "none" : ok.Count > 0 ? "ok" : "bad", d == today, pick is not null && pick == _entry,
                    DayName(d) + ": " + (d > today ? T("noch nicht dran") : pick is null ? T("keine Sicherung") : Summary(pick)), pick is not null, new Command(() => Show(pick)));
            })];
        }
    }

    /// <summary>Days in a row with a backup, or days since the last one.</summary>
    private (int Days, bool Good) Streak()
    {
        var saved = RunsByDay().Where(x => x.Value.Any(Saved)).Select(x => x.Key).ToHashSet();
        if (saved.Count == 0) return (0, true);
        var today = _s.Now.LocalDateTime.Date;
        var n = 0;
        for (var d = saved.Contains(today) ? today : today.AddDays(-1); saved.Contains(d); d = d.AddDays(-1)) n++;
        return n > 0 ? (n, true) : (Math.Max(0, (today - saved.Max()).Days), false);
    }

    public string LogHead => _entry is not { } l ? Text.Days(Streak().Days) : Touched(l) is > 0 and var n ? Number(n) : Saved(l) && l.Outcome != Outcome.Hint ? T("Nichts Neues") : T("Hinweis");
    public string LogSub => _entry is not { } l ? Streak().Good ? T("in Folge gesichert") : _s.Config.Manual ? T("seit der letzten Sicherung") : T("ohne Sicherung") : Touched(l) is > 0 and var n ? n == 1 ? F($"Datei auf {l.Drive}") : F($"Dateien auf {l.Drive}") : Saved(l) && l.Outcome != Outcome.Hint ? T("Alles war schon gesichert") : Summary(l);
    private static int Touched(LogEntry l) => l.New + l.Changed + l.Deleted + l.Purged + l.Skipped + l.Recovered + l.Repaired;
}
