namespace Julekalender.Domain;

public sealed class TimeZoneService
{
    private readonly TimeZoneInfo _zone;

    public TimeZoneService(string timeZoneId)
    {
        _zone = Resolve(timeZoneId);
    }

    public TimeZoneInfo Zone => _zone;

    public DateTimeOffset ToZone(DateTimeOffset utc) =>
        TimeZoneInfo.ConvertTime(utc, _zone);

    public DateOnly ToLocalDate(DateTimeOffset utc) =>
        DateOnly.FromDateTime(ToZone(utc).DateTime);

    public DateTimeOffset StartOfDay(DateOnly date)
    {
        var local = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, _zone.GetUtcOffset(local));
    }

    public DateTimeOffset EndOfDay(DateOnly date)
    {
        var local = date.ToDateTime(new TimeOnly(23, 59, 59), DateTimeKind.Unspecified);
        return new DateTimeOffset(local, _zone.GetUtcOffset(local));
    }

    public bool IsDrawOpen(DateTimeOffset utcNow, DateOnly lastDrawDate) =>
        utcNow <= EndOfDay(lastDrawDate);

    private static TimeZoneInfo Resolve(string id)
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(id);
        }
        catch (TimeZoneNotFoundException)
        {
            // Windows may use different IDs; try common alias.
            return TimeZoneInfo.FindSystemTimeZoneById("W. Europe Standard Time");
        }
    }
}
