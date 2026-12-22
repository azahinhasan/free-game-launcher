namespace FreeGameLauncher.Core.Data;

/// <summary>Hours played on each day of the current week, Monday first, in local time.</summary>
public static class WeekPlaytime
{
    public static DateTime StartOfWeek(DateTime localNow) => localNow.Date.AddDays(-(((int)localNow.DayOfWeek + 6) % 7));

    /// <summary>shortcut: a session that crosses midnight counts on the day it started; split it if that matters.</summary>
    public static double[] Hours(IEnumerable<Session> sessions, DateTime localNow)
    {
        var start = StartOfWeek(localNow);
        var hours = new double[7];
        foreach (var s in sessions)
        {
            if (s.EndedAt is not { } end) continue;
            var day = (s.StartedAt.ToLocalTime().Date - start).Days;
            if (day is >= 0 and < 7) hours[day] += Math.Max(0, (end - s.StartedAt).TotalHours);
        }
        return hours;
    }
}
