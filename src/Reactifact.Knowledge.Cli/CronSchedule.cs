using System.Globalization;

namespace Reactifact.Knowledge.Cli;

internal sealed class CronSchedule
{
    private readonly HashSet<int> _minutes;
    private readonly HashSet<int> _hours;
    private readonly HashSet<int> _days;
    private readonly HashSet<int> _months;
    private readonly HashSet<int> _weekdays;

    private CronSchedule(HashSet<int> minutes, HashSet<int> hours, HashSet<int> days, HashSet<int> months, HashSet<int> weekdays)
    {
        _minutes = minutes;
        _hours = hours;
        _days = days;
        _months = months;
        _weekdays = weekdays;
    }

    public static CronSchedule Parse(string expression)
    {
        var parts = expression.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 5)
        {
            throw new FormatException("cron expression must have 5 fields: minute hour day month weekday");
        }
        var minutes = ParseField(parts[0], 0, 59);
        var hours = ParseField(parts[1], 0, 23);
        var days = ParseField(parts[2], 1, 31);
        var months = ParseField(parts[3], 1, 12);
        var weekdays = ParseField(parts[4], 0, 7).Select(day => day == 7 ? 0 : day).ToHashSet();
        return new CronSchedule(minutes, hours, days, months, weekdays);
    }

    public DateTimeOffset Next(DateTimeOffset from)
    {
        var candidate = new DateTimeOffset(from.Year, from.Month, from.Day, from.Hour, from.Minute,
            from.Second == 0 && from.Millisecond == 0 ? 0 : 0, from.Offset).AddMinutes(1);
        var limit = candidate.AddDays(370);
        while (candidate <= limit)
        {
            if (!_months.Contains(candidate.Month))
            {
                candidate = new DateTimeOffset(candidate.Year, candidate.Month, 1, 0, 0, 0, candidate.Offset).AddMonths(1);
                continue;
            }
            var dayMatches = _days.Contains(candidate.Day) &&
                             _weekdays.Contains((int)candidate.DayOfWeek);
            if (!dayMatches)
            {
                candidate = new DateTimeOffset(candidate.Year, candidate.Month, candidate.Day, 0, 0, 0, candidate.Offset).AddDays(1);
                continue;
            }
            if (!_hours.Contains(candidate.Hour))
            {
                candidate = new DateTimeOffset(candidate.Year, candidate.Month, candidate.Day, candidate.Hour, 0, 0, candidate.Offset).AddHours(1);
                continue;
            }
            if (!_minutes.Contains(candidate.Minute))
            {
                candidate = candidate.AddMinutes(1);
                continue;
            }
            return candidate;
        }
        throw new FormatException("cron expression has no occurrence within a year");
    }

    private static HashSet<int> ParseField(string field, int min, int max)
    {
        var values = new HashSet<int>();
        foreach (var segment in field.Split(','))
        {
            var parts = segment.Split('/');
            if (parts.Length > 2)
            {
                throw new FormatException($"invalid cron segment '{segment}'");
            }
            var step = 1;
            if (parts.Length == 2 && (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out step) || step < 1))
            {
                throw new FormatException($"invalid cron step '{segment}'");
            }
            int start;
            int end;
            if (parts[0] == "*")
            {
                start = min;
                end = max;
            }
            else if (parts[0].Contains('-', StringComparison.Ordinal))
            {
                var bounds = parts[0].Split('-');
                if (bounds.Length != 2 ||
                    !int.TryParse(bounds[0], NumberStyles.None, CultureInfo.InvariantCulture, out start) ||
                    !int.TryParse(bounds[1], NumberStyles.None, CultureInfo.InvariantCulture, out end))
                {
                    throw new FormatException($"invalid cron range '{segment}'");
                }
            }
            else
            {
                if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out start))
                {
                    throw new FormatException($"invalid cron value '{segment}'");
                }
                end = step > 1 ? max : start;
            }
            if (start < min || end > max || start > end)
            {
                throw new FormatException($"cron value out of range in '{segment}'");
            }
            for (var value = start; value <= end; value += step)
            {
                values.Add(value);
            }
        }
        return values;
    }
}
