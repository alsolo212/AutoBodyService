using System.Globalization;
using AutoBodyService.Application.InspectionSchedule;

namespace AutoBodyService.Api.Controllers;

internal static class PublicWeeklyHours
{
    private static readonly string[] Days = ["Пн", "Вт", "Ср", "Чт", "Пт", "Сб", "Нд"];

    public static LandingWeeklyIntervalResponse[] Intervals(WeeklySchedule weekly) => weekly.Intervals.Select(interval =>
        new LandingWeeklyIntervalResponse((int)interval.DayOfWeek, Format(interval.Start), Format(interval.End))).ToArray();

    public static string? Summary(WeeklySchedule weekly)
    {
        if (weekly.Intervals.Count == 0) return null;
        var byDay = Intervals(weekly).ToLookup(interval => interval.DayOfWeek);
        var lines = Days.Select((label, index) =>
        {
            var intervals = byDay[(index + 1) % Days.Length].Select(interval => $"{interval.Start}–{interval.End}").ToArray();
            return $"{label} {(intervals.Length == 0 ? "вихідний" : string.Join(", ", intervals))}";
        });
        return string.Join(" · ", lines);
    }

    private static string Format(TimeOnly time) => time.ToString("HH:mm", CultureInfo.InvariantCulture);
}
