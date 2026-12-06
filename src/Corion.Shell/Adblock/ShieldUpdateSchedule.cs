namespace Corion.Shell;

/// <summary>One successful refresh after the most recent local 01:00 boundary.</summary>
internal static class ShieldUpdateSchedule
{
    internal static bool IsDue(DateTimeOffset? successfulRefresh, DateTimeOffset now, TimeZoneInfo zone) =>
        successfulRefresh is null || successfulRefresh < LastBoundaryUtc(now, zone);

    internal static DateTimeOffset LastBoundaryUtc(DateTimeOffset now, TimeZoneInfo zone)
    {
        var date = TimeZoneInfo.ConvertTime(now, zone).Date;
        var boundary = Boundary(date, zone);
        while (boundary > now) boundary = Boundary(date = date.AddDays(-1), zone);
        return boundary;
    }

    internal static TimeSpan NextCheckDelay(DateTimeOffset now, TimeZoneInfo zone)
    {
        var date = TimeZoneInfo.ConvertTime(now, zone).Date;
        var next = Boundary(date, zone);
        while (next <= now) next = Boundary(date = date.AddDays(1), zone);
        var untilBoundary = next - now;
        return untilBoundary < TimeSpan.FromMinutes(1) ? untilBoundary : TimeSpan.FromMinutes(1);
    }

    private static DateTimeOffset Boundary(DateTime date, TimeZoneInfo zone)
    {
        var local = DateTime.SpecifyKind(date.AddHours(1), DateTimeKind.Unspecified);
        // Some zones skip this wall-clock time. Use the first valid instant;
        // in a repeated hour choose the first occurrence, so it fires once.
        while (zone.IsInvalidTime(local)) local = local.AddMinutes(1);
        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }
}
