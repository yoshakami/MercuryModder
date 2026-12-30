namespace MercuryModder.Helpers;

/// <summary>
/// WACCA unlock timestamps are stored as a 10-digit YYYYMMDDHH integer
/// (e.g. 2026101701), interpreted in UTC. Only whole hours survive the
/// round trip: minutes/seconds and the original offset are dropped, by
/// design of the stored format. 0 means "no date".
/// </summary>
public static class DateHelper
{
    public static long ToWaccaTime(this DateTimeOffset? date)
    {
        if (date == null) return 0;

        // Convert to UTC first: the stored digits are the UTC wall-clock
        // hour, not the timezone offset (the old code stored the offset
        // hours, which also borrowed from the day for negative offsets).
        DateTime utc = date.Value.UtcDateTime;
        return utc.Year * 1000000L
            + utc.Month * 10000L
            + utc.Day * 100L
            + utc.Hour;
    }

    public static DateTimeOffset? FromWaccaTime(long value)
    {
        if (value == 0) return null;

        // YYYYMMDDHH - 2026101701, in UTC.
        long year = value / 1000000;
        long month = (value / 10000) % 100;
        long day = (value / 100) % 100;
        long hour = value % 100;

        // Stored data contains sentinels (e.g. 9999123123, month 99) for
        // "never"/"always". Those are not real dates: report them as
        // "no date" instead of throwing during export. Year 9999 is
        // treated as a far-future sentinel, not a genuine unlock date.
        if (value < 0 || year < 1 || year >= 9999
            || month < 1 || month > 12
            || day < 1 || day > DateTime.DaysInMonth((int)year, (int)month)
            || hour < 0 || hour > 23)
        {
            return null;
        }

        return new DateTimeOffset((int)year, (int)month, (int)day, (int)hour, 0, 0, TimeSpan.Zero);
    }
}
