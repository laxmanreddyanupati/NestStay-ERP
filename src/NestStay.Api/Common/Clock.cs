namespace NestStay.Api.Common;

// Properties operate on India time, so "today" must not depend on the server's time zone.
public static class Clock
{
    static readonly TimeSpan India = TimeSpan.FromMinutes(330);
    public static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow + India);
    public static DateTime IndiaNow => DateTime.UtcNow + India;
    // The instant at which an India calendar day begins.
    public static DateTimeOffset StartOf(DateOnly day) => new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), India).ToUniversalTime();
}

public static class Money
{
    public static bool Valid(decimal value) => value is >= 0 and <= 10_000_000 && decimal.Round(value, 2) == value;
}
