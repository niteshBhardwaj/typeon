internal static class RoutineCalendar
{
    public static TimeZoneInfo? Find(string? id)
    {
        if (id is not { Length: > 0 and <= 128 }) return null;
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (Exception error) when (error is TimeZoneNotFoundException or InvalidTimeZoneException or ArgumentException)
        {
            return null;
        }
    }

    public static DateOnly LocalDate(DateTimeOffset now, TimeZoneInfo zone) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);

    public static DateTimeOffset Due(DateOnly date, TimeOnly time, TimeZoneInfo zone)
    {
        var local = date.ToDateTime(time);
        // When a clock advances past the scheduled time, use the first valid minute.
        while (zone.IsInvalidTime(local)) local = local.AddMinutes(1);
        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }

    public static DateOnly Next(DateTimeOffset now, TimeOnly time, TimeZoneInfo zone)
    {
        var today = LocalDate(now, zone);
        return Due(today, time, zone) > now ? today : today.AddDays(1);
    }
}
