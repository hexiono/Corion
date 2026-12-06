using Corion.Shell;

var utc = TimeZoneInfo.Utc;
var east = TimeZoneInfo.CreateCustomTimeZone("Test UTC+2", TimeSpan.FromHours(2), "Test UTC+2", "Test UTC+2");
void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
DateTimeOffset At(string value) => DateTimeOffset.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
Check(ShieldUpdateSchedule.LastBoundaryUtc(At("2026-10-14T00:59:59Z"), utc) == At("2026-10-13T01:00:00Z"), "Before cutoff uses previous day");
Check(ShieldUpdateSchedule.LastBoundaryUtc(At("2026-10-14T01:00:00Z"), utc) == At("2026-10-14T01:00:00Z"), "Cutoff is inclusive");
Check(ShieldUpdateSchedule.LastBoundaryUtc(At("2026-10-13T23:00:00Z"), east) == At("2026-10-13T23:00:00Z"), "Uses local day and offset");
Check(ShieldUpdateSchedule.IsDue(At("2026-10-14T00:50:00Z"), At("2026-10-14T01:00:01Z"), utc), "Daily boundary is not a rolling 24-hour age");
Check(!ShieldUpdateSchedule.IsDue(At("2026-10-14T01:00:00Z"), At("2026-10-14T15:00:00Z"), utc), "Successful/manual refresh satisfies this day");
Check(ShieldUpdateSchedule.IsDue(null, At("2026-10-14T01:00:00Z"), utc), "No successful refresh catches up");
Check(ShieldUpdateSchedule.IsDue(At("2026-10-12T01:00:00Z"), At("2026-10-14T12:00:00Z"), utc), "Missed days catch up once");
// A synthetic zone shifts at 01:00 in March and repeats 01:00 in October.
var start = TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1,1,1,1,0,0),3,1);
var end = TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1,1,1,2,0,0),10,1);
var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(new DateTime(2026,1,1),new DateTime(2026,12,31),TimeSpan.FromHours(1),start,end);
var dst = TimeZoneInfo.CreateCustomTimeZone("Test DST",TimeSpan.Zero,"Test DST","Standard","Daylight",[rule]);
Check(ShieldUpdateSchedule.LastBoundaryUtc(At("2026-03-01T01:00:00Z"),dst)==At("2026-03-01T01:00:00Z"), "Skipped 01:00 uses first valid time");
Check(ShieldUpdateSchedule.LastBoundaryUtc(At("2026-10-01T00:30:00Z"),dst)==At("2026-10-01T00:00:00Z"), "Repeated 01:00 uses first occurrence");
Check(!ShieldUpdateSchedule.IsDue(At("2026-10-01T00:15:00Z"),At("2026-10-01T01:30:00Z"),dst), "Repeated hour cannot update twice");
Check(ShieldUpdateSchedule.NextCheckDelay(At("2026-10-14T00:59:59Z"),utc)==TimeSpan.FromSeconds(1), "Wake at the boundary instead of next polling minute");
Check(ShieldUpdateSchedule.NextCheckDelay(At("2026-10-14T12:00:00Z"),utc)==TimeSpan.FromMinutes(1), "Bounded idle polling catches resume/offline recovery");
Console.WriteLine("13 Shield calendar checks passed.");
