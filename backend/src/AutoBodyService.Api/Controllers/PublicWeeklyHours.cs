using System.Globalization;
using AutoBodyService.Application.InspectionSchedule;

namespace AutoBodyService.Api.Controllers;

internal static class PublicWeeklyHours
{
    private static readonly string[] Days = ["Пн", "Вт", "Ср", "Чт", "Пт", "Сб", "Нд"];

    private static readonly string[] RussianDays = ["Пн", "Вт", "Ср", "Чт", "Пт", "Сб", "Вс"];

    public static LandingWeeklyIntervalResponse[] Intervals(WeeklySchedule weekly) => weekly.Intervals.Select(interval =>
        new LandingWeeklyIntervalResponse((int)interval.DayOfWeek, Format(interval.Start), Format(interval.End))).ToArray();

    public static string? Summary(WeeklySchedule weekly, bool russian)
    {
        if (weekly.Intervals.Count == 0) return null;
        var byDay = Intervals(weekly).ToLookup(interval => interval.DayOfWeek);
        var days = russian ? RussianDays : Days;
        var closed = russian ? "выходной" : "вихідний";
        var lines = days.Select((label, index) =>
        {
            var intervals = byDay[(index + 1) % days.Length].Select(interval => $"{interval.Start}–{interval.End}").ToArray();
            return $"{label} {(intervals.Length == 0 ? closed : string.Join(", ", intervals))}";
        });
        return string.Join(" · ", lines);
    }

    private static string Format(TimeOnly time) => time.ToString("HH:mm", CultureInfo.InvariantCulture);
}
