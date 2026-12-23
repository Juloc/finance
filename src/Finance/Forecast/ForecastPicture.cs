namespace Finance.Forecast;

/// <summary>What stands on one day: the figure and the range around it (both edges are the figure itself where nothing strays: every past day, and a forecast with no habits to read).</summary>
public sealed record DayFigure(DateOnly Day, decimal Value, decimal Low, decimal High);

/// <summary>
/// One point of the picture: a day, or a month from its first to its last day in the picture. <see cref="Value"/> is the day's figure or the mean of the month's days; <see cref="Low"/> and <see cref="High"/> are the
/// range of the day, or the lowest and the highest day of the month with their dates.
/// </summary>
public sealed record PicturePoint(int First, int Last, DateOnly Day, DateOnly LastDay, decimal Value, decimal Low, decimal High, DateOnly LowDay, DateOnly HighDay)
{
    /// <summary>Where the point stands on the axis of days: the day, or the middle of the month.</summary>
    public double At => (First + Last) / 2d;
}

/// <summary>A corner of the drawn line, at a place on the axis of days.</summary>
public readonly record struct LinePoint(double At, double Value, double Low, double High);

/// <summary>
/// The picture of the forecast worked out from the days, pure (no clock, no database, nothing of the drawing): one point a day in a short span, one a month from eleven months on. Everything that is drawn or said comes from
/// here (the line, the range, the lowest day, what a pointer reads), so point, figure and line cannot disagree.
/// </summary>
public sealed class ForecastPicture
{
    /// <summary>A span of more days than this (past and future together) speaks of months: about eleven of them.</summary>
    public const int DayLimit = 330;

    public IReadOnlyList<DayFigure> Days { get; }
    public int Today { get; }
    public bool Monthly { get; }
    public IReadOnlyList<PicturePoint> Points { get; }
    /// <summary>The corners of the line: the points, both ends of the picture and today, where the full line becomes a dashed one.</summary>
    public IReadOnlyList<LinePoint> Line { get; }
    /// <summary>The lowest day to come: the day in <see cref="Days"/> and the point it belongs to. In months its figure is the lower edge of the range at that point.</summary>
    public int LowestDay { get; }
    public int LowestPoint { get; }

    /// <summary><paramref name="days"/> without a gap, <paramref name="today"/> one of them. <paramref name="monthly"/> null: by the length of the span.</summary>
    public ForecastPicture(IReadOnlyList<DayFigure> days, DateOnly today, bool? monthly = null)
    {
        Days = days;
        Today = today.DayNumber - days[0].Day.DayNumber;
        Monthly = monthly ?? days.Count > DayLimit;
        Points = Monthly ? Months(days, Today) : [.. days.Select((d, i) => new PicturePoint(i, i, d.Day, d.Day, d.Value, d.Low, d.High, d.Day, d.Day))];
        Line = Corners(Points, days.Count - 1, Today);
        var from = Math.Min(Today + 1, days.Count - 1);
        LowestDay = from;
        for (var i = from + 1; i < days.Count; i++) if (days[i].Value < days[LowestDay].Value) LowestDay = i;
        LowestPoint = PointOf(LowestDay);
    }

    /// <summary>The point a day belongs to.</summary>
    public int PointOf(int day)
    {
        for (var i = 0; i < Points.Count; i++) if (Points[i].Last >= day) return i;
        return Points.Count - 1;
    }

    /// <summary>The height of the drawn line at a place on the axis of days.</summary>
    public LinePoint LineAt(double at) => Between(Line, at);

    /// <summary>
    /// The months. The running one is one point, and two (up to today, from tomorrow) only when the lowest day to come lies in it and an earlier day of it was lower still: the edge of one point would then be a day that is over,
    /// and the lowest day to come would lie beside it.
    /// </summary>
    private static List<PicturePoint> Months(IReadOnlyList<DayFigure> days, int today)
    {
        var lowest = -1;
        for (var i = today + 1; i < days.Count; i++) if (lowest < 0 || days[i].Value < days[lowest].Value) lowest = i;
        bool Running(DateOnly d) => d.Year == days[today].Day.Year && d.Month == days[today].Day.Month;
        var split = lowest >= 0 && Running(days[lowest].Day) && days.Take(today + 1).Any(d => Running(d.Day) && d.Value < days[lowest].Value);
        var points = new List<PicturePoint>();
        for (var first = 0; first < days.Count;)
        {
            var (last, low, high, sum) = (first, first, first, days[first].Value);
            while (last + 1 < days.Count && days[last + 1].Day.Month == days[first].Day.Month && !(split && last == today))
            {
                last++;
                sum += days[last].Value;
                if (days[last].Value < days[low].Value) low = last;
                if (days[last].Value > days[high].Value) high = last;
            }
            points.Add(new(first, last, days[first].Day, days[last].Day, sum / (last - first + 1), days[low].Value, days[high].Value, days[low].Day, days[high].Day));
            first = last + 1;
        }
        return points;
    }

    private static List<LinePoint> Corners(IReadOnlyList<PicturePoint> points, int last, int today)
    {
        var line = points.Select(p => new LinePoint(p.At, (double)p.Value, (double)p.Low, (double)p.High)).ToList();
        if (line[0].At > 0) line.Insert(0, line[0] with { At = 0 });
        if (line[^1].At < last) line.Add(line[^1] with { At = last });
        if (!line.Exists(p => p.At == today)) line.Insert(line.FindIndex(p => p.At > today), Between(line, today));
        return line;
    }

    private static LinePoint Between(IReadOnlyList<LinePoint> line, double at)
    {
        var j = 0;
        while (j < line.Count - 1 && line[j].At < at) j++;
        var (a, b) = (line[Math.Max(0, j - 1)], line[j]);
        var w = b.At == a.At ? 1 : Math.Clamp((at - a.At) / (b.At - a.At), 0, 1);
        return new(at, a.Value + (b.Value - a.Value) * w, a.Low + (b.Low - a.Low) * w, a.High + (b.High - a.High) * w);
    }
}
