using System.Globalization;

namespace FreeGameLauncher.Core.Deals;

/// <summary>The time and price texts of the Deals page (UI spec, "Time texts"), in the user's time zone and Windows date style.</summary>
public static class DealTexts
{
    /// <summary>"25 min left", "5 h left", "1 day left", "13 days left".</summary>
    public static string Left(DateTimeOffset end, DateTimeOffset now)
    {
        var left = end - now;
        if (left.TotalHours < 1) return $"{Math.Max(1, (int)Math.Ceiling(left.TotalMinutes))} min left";
        if (left.TotalHours < 24) return $"{(int)left.TotalHours} h left";
        return DaysLeft((int)left.TotalDays);
    }

    /// <summary>Whole days, for an end known only as a date (that day counts in full).</summary>
    public static string DaysLeft(int days) => days switch { <= 0 => "Last day", 1 => "1 day left", _ => $"{days} days left" };

    /// <summary>"Ends today at 22:00", "Ends tomorrow at 22:00", "Ends Dec 25". No end: "End date not given".</summary>
    public static string Ends(DateTimeOffset? end, DateTimeOffset now, TimeZoneInfo zone, CultureInfo culture) => end is not { } e
        ? "End date not given"
        : DayWord(e, now, zone) is { } word ? $"Ends {word.ToLowerInvariant()} at {Time(e, zone, culture)}" : $"Ends {Date(Local(e, zone), culture)}";

    /// <summary>"Today 22:00", "Tomorrow 22:00", "Dec 26".</summary>
    public static string Starts(DateTimeOffset start, DateTimeOffset now, TimeZoneInfo zone, CultureInfo culture) =>
        DayWord(start, now, zone) is { } word ? $"{word} {Time(start, zone, culture)}" : Date(Local(start, zone), culture);

    /// <summary>How long a sale has left: by the hour when the store gave one, else in whole days.</summary>
    public static string SaleLeft(SaleEvent s, DateTimeOffset now, TimeZoneInfo zone) =>
        s.EndUtc is { } e ? Left(e, now) : s.End is { } d ? DaysLeft(d.DayNumber - Today(now, zone).DayNumber) : "End date not given";

    /// <summary>The last day of a sale, "Jan 4", from the hour when known (in local time), else the date as given.</summary>
    public static DateOnly? SaleEnd(SaleEvent s, TimeZoneInfo zone) => s.EndUtc is { } e ? Local(e, zone) : s.End;

    public static DateOnly? SaleStart(SaleEvent s, TimeZoneInfo zone) => s.StartUtc is { } e ? Local(e, zone) : s.Start;

    /// <summary>"Dec 25", in the order Windows uses for month and day, with the short month name.</summary>
    public static string Date(DateOnly d, CultureInfo culture) => d.ToString(culture.DateTimeFormat.MonthDayPattern.Replace("MMMM", "MMM"), culture);

    /// <summary>"$10.00" for US dollars; "8.49 GBP" for another currency (Steam's prices follow the country).</summary>
    public static string Price(decimal price, string? currency) =>
        currency is null or "USD" ? price.ToString("$0.00", CultureInfo.InvariantCulture) : $"{price.ToString("0.00", CultureInfo.InvariantCulture)} {currency}";

    static string? DayWord(DateTimeOffset t, DateTimeOffset now, TimeZoneInfo zone) =>
        (Local(t, zone).DayNumber - Today(now, zone).DayNumber) switch { 0 => "Today", 1 => "Tomorrow", _ => null };

    static string Time(DateTimeOffset t, TimeZoneInfo zone, CultureInfo culture) => TimeZoneInfo.ConvertTime(t, zone).ToString("t", culture);
    static DateOnly Local(DateTimeOffset t, TimeZoneInfo zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(t, zone).DateTime);
    static DateOnly Today(DateTimeOffset now, TimeZoneInfo zone) => Local(now, zone);
}
