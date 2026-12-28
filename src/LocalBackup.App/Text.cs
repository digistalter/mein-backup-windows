using System.Text.RegularExpressions;
using LocalBackup.Core;
using static LocalBackup.App.L;

namespace LocalBackup.App;

public static partial class Text
{
    public static string Date(DateTimeOffset t) => t.LocalDateTime.ToString("d", L.Culture);
    public static string Time(DateTimeOffset t) => t.LocalDateTime.ToString("t", L.Culture);

    public static string Size(long b)
    {
        double v = b;
        foreach (var (u, i) in new[] { "Bytes", "KB", "MB", "GB" }.Select((u, i) => (u, i)))
        {
            if (v < 1000) return v.ToString(i == 0 || v >= 100 ? "N0" : "0.#", L.Culture) + " " + T(u);
            v /= 1024;
        }
        return v.ToString("0.##", L.Culture) + " " + T("TB");
    }
    public static string Files(int n) => n == 1 ? T("1 Datei") : F($"{n:N0} Dateien");
    public static string Days(int n) => n == 1 ? T("1 Tag") : F($"{n} Tage");

    public static string When(DateTimeOffset t, DateTimeOffset now)
    {
        var l = t.LocalDateTime;
        var day = (l.Date - now.LocalDateTime.Date).Days switch { 0 => T("heute"), -1 => T("gestern"), 1 => T("morgen"), _ => Date(t) };
        return $"{day}, {Time(t)}";
    }
    /// <summary>Like <see cref="When"/>, but without the year while it is the current one.</summary>
    public static string Short(DateTimeOffset t, DateTimeOffset now)
    {
        var day = (t.LocalDateTime.Date - now.LocalDateTime.Date).Days is -1 or 0 or 1 ? null : Day(t, now);
        return day is null ? When(t, now) : $"{day}, {Time(t)}";
    }
    public static string Day(DateTimeOffset t, DateTimeOffset now) => t.LocalDateTime.Year != now.LocalDateTime.Year ? Date(t)
        : t.LocalDateTime.ToString(YearPart().Replace(L.Culture.DateTimeFormat.ShortDatePattern, "").Trim(), L.Culture);
    [GeneratedRegex("[/-]?y+[/-]?")] private static partial Regex YearPart();
    public static string Cap(string s) => s.Length == 0 ? s : char.ToUpper(s[0], L.Culture) + s[1..];

    /// <summary>How long ago the last backup was, for people who start it themselves.</summary>
    public static string Ago(DateTimeOffset t, DateTimeOffset now) => (now.LocalDateTime.Date - t.LocalDateTime.Date).Days switch { <= 0 => T("Heute gesichert"), 1 => T("Gestern gesichert"), var n => F($"Vor {n} Tagen gesichert") };

    /// <summary>Why a run did not finish.</summary>
    public static string Of(LogEntry l) => l.Outcome == Outcome.Missing && l.Drive.Contains("(\\\\") ? T("Nicht erreichbar") : Of(l.Outcome);
    private static string Of(Outcome o) => o switch { Outcome.Interrupted => T("Unterbrochen"), Outcome.Cancelled => T("Angehalten"), Outcome.Full => T("Laufwerk voll"), Outcome.Missing => T("Laufwerk fehlte"), Outcome.Gone => T("Backup fehlte"), _ => T("Fehler") };
    public static string Of(LogItem i) => i.Op switch
    {
        Op.New => T("Neu"), Op.Changed => T("Geändert"), Op.Deleted => T("Gelöscht"), Op.Purged => T("Endgültig entfernt"), Op.Recovered => T("Zurückgeholt"), Op.Repaired => T("Repariert"), _ => Of(i.Reason)
    };
    public static string Of(SkipReason r) => r switch
    {
        SkipReason.InUse => T("War geöffnet"), SkipReason.ChangedWhileReading => T("Wurde gerade geändert"), SkipReason.CloudOnly => T("Nur in der Cloud"), SkipReason.TooLarge => T("Zu groß für FAT32"), SkipReason.Damaged => T("Laufwerk speichert fehlerhaft"), _ => T("Nicht lesbar")
    };
}
