namespace LocalBackup.Core;

public static class Schedule
{
    /// <summary>Next daily time strictly after <paramref name="after"/>, in local time and correct across clock changes.</summary>
    public static DateTimeOffset Next(int hour, DateTimeOffset after, TimeZoneInfo zone)
    {
        var day = TimeZoneInfo.ConvertTime(after, zone).Date;
        for (var i = 0; ; i++)
        {
            var t = day.AddDays(i).AddHours(hour);
            while (zone.IsInvalidTime(t)) t = t.AddMinutes(30);
            var at = new DateTimeOffset(t, zone.GetUtcOffset(t));
            if (at > after) return at;
        }
    }
}
