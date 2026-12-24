using System.Globalization;
using System.Text;
using Finance.Forecast;

namespace Finance.Pages;

/// <summary>
/// Where everything of the picture of Prognose stands, worked out once and without a page: places in thousandths of the plot (from the left, from the top), the paths of the line, the areas and the range. The component
/// writes it, the pointer reads the same places, so what is drawn, what is marked and what is said lie on each other (ForecastPictureTests).
/// </summary>
public sealed class ForecastDrawing
{
    private readonly ForecastPicture _p;
    private readonly int _last;
    private static readonly double[] Steps = [50, 100, 250, 500, 1000, 2000, 2500, 5000, 10000, 20000, 25000, 50000, 100000, 250000, 500000, 1000000];

    public double Bottom { get; }
    public double Top { get; }
    public double Step { get; }

    public ForecastDrawing(ForecastPicture picture, ForecastPicture? before, bool band)
    {
        (_p, _last) = (picture, Math.Max(1, picture.Days.Count - 1));
        var values = picture.Line.SelectMany(p => band ? [p.Low, p.High, p.Value] : new[] { p.Value }).Concat(before?.Line.Select(p => p.Value) ?? []).ToList();
        var (low, high) = (Math.Min(0, values.Min()), Math.Max(100, values.Max()));
        Step = Steps.FirstOrDefault(s => (high - low) / s <= 6, Math.Pow(10, Math.Ceiling(Math.Log10((high - low) / 6))));
        (Bottom, Top) = (Math.Floor(low / Step) * Step, Math.Ceiling(high / Step) * Step);
    }

    public double X(double at) => at / _last * 1000;
    public double Y(double value) => (Top - value) / (Top - Bottom) * 1000;
    /// <summary>The height the areas stand on: the zero line, or the lower edge when all is above it.</summary>
    private double Ground => Y(Math.Max(0, Bottom));

    public static string Num(double v) => Math.Round(v, 1).ToString("0.#", CultureInfo.InvariantCulture);
    /// <summary>A place as the outer picture takes it, in percent.</summary>
    public static string Percent(double thousandths) => Math.Round(thousandths / 10, 2).ToString("0.##", CultureInfo.InvariantCulture) + "%";

    private string Path(IEnumerable<LinePoint> points, Func<LinePoint, double> value, char first = 'M')
    {
        var sb = new StringBuilder();
        foreach (var p in points) { sb.Append(sb.Length == 0 ? first : 'L').Append(Num(X(p.At))).Append(' ').Append(Num(Y(value(p)))); }
        return sb.ToString();
    }

    private IEnumerable<LinePoint> Past => _p.Line.Where(p => p.At <= _p.Today);
    private IEnumerable<LinePoint> Future => _p.Line.Where(p => p.At >= _p.Today);

    public string PastLine => Path(Past, p => p.Value);
    public string FutureLine => Path(Future, p => p.Value);
    public string PastArea => Area(Past);
    public string FutureArea => Area(Future);

    private string Area(IEnumerable<LinePoint> points)
    {
        var list = points.ToList();
        return list.Count < 2 ? "" : Path(list, p => p.Value) + "L" + Num(X(list[^1].At)) + " " + Num(Ground) + "L" + Num(X(list[0].At)) + " " + Num(Ground) + "Z";
    }

    /// <summary>The range: in months from the lowest to the highest day, past and future; in days how far typical months stray, which only the future knows.</summary>
    public string Range
    {
        get
        {
            var list = (_p.Monthly ? _p.Line : Future).ToList();
            return list.Count < 2 ? "" : Path(list, p => p.High) + Path(list.AsEnumerable().Reverse(), p => p.Low, 'L') + "Z";
        }
    }

    public string LineOf(ForecastPicture before) => Path(before.Line.Where(p => p.At >= before.Today), p => p.Value);

    /// <summary>Where a point stands: on the line.</summary>
    public (double X, double Y) Place(PicturePoint p) => (X(p.At), Y((double)p.Value));

    /// <summary>Where the lowest day to come is marked: on the line in days, on the lower edge of the range in months.</summary>
    public (double X, double Y) Lowest => (X(_p.Points[_p.LowestPoint].At), Y((double)_p.Days[_p.LowestDay].Value));

    /// <summary>The figures at the side, from the bottom up.</summary>
    public IEnumerable<double> Guides() { for (var v = Bottom; v <= Top + Step / 2; v += Step) yield return v; }

    /// <summary>
    /// The days that are named under the picture on a plot of <paramref name="width"/> pixels: each Monday of a short span, else the first of a month, as many as fit; none beside today, which has its own word, and none at the very edge.
    /// </summary>
    public IEnumerable<int> Ticks(double width, double gap)
    {
        var days = _p.Days;
        var weekly = days.Count <= 70;
        var month = width / (days.Count / 30.4);
        var every = new[] { 1, 2, 3, 4, 6, 12 }.FirstOrDefault(q => q * month > gap + 4, 12);
        var last = double.MinValue;
        for (var i = 0; i < days.Count; i++)
        {
            var d = days[i].Day;
            var x = X(i) / 1000 * width;
            if (!(weekly ? d.DayOfWeek == DayOfWeek.Monday : d.Day == 1 && (d.Month - 1) % every == 0) || x - last < gap || x > width - 18 || Math.Abs(x - X(_p.Today) / 1000 * width) < gap) continue;
            last = x;
            yield return i;
        }
    }

    /// <summary>The payments that get a sign on a plot of <paramref name="width"/> pixels: the most important first, and no two closer than <paramref name="gap"/> pixels.</summary>
    public List<PictureEvent> Signs(IEnumerable<PictureEvent> wanted, double width, double gap)
    {
        var taken = new List<(PictureEvent Event, double X)>();
        foreach (var e in wanted)
        {
            var x = X(DayOf(e)) / 1000 * width;
            if (taken.TrueForAll(t => Math.Abs(t.X - x) > gap)) taken.Add((e, x));
        }
        return [.. taken.Select(t => t.Event)];
    }

    public int DayOf(PictureEvent e) => Math.Clamp(e.Day.DayNumber - _p.Days[0].Day.DayNumber, 0, _p.Days.Count - 1);

    /// <summary>From this amount (in the report currency) on a payment that does not come every month is a special one.</summary>
    public const int SpecialFrom = 50;

    /// <summary>Which payments may get a sign: the one-off ones always; then the special ones (from <see cref="SpecialFrom"/> on, not every month) or the largest expense of each month without the rent; largest first.</summary>
    public static IEnumerable<PictureEvent> Wanted(IEnumerable<PictureEvent> events, string signs, DateOnly from)
    {
        var all = events.Where(e => e.Day >= from && !e.Spread).ToList();
        var once = all.Where(e => e.Kind == ForecastPlay.Once);
        var others = all.Where(e => e.Kind != ForecastPlay.Once);
        others = signs switch
        {
            "none" => [],
            "largest" => others.Where(e => e.Amount < 0 && !e.Rent).GroupBy(e => (e.Day.Year, e.Day.Month)).Select(g => g.MinBy(e => e.Amount)!),
            _ => others.Where(e => e.Special && Math.Abs(e.Amount) >= SpecialFrom),
        };
        return once.OrderByDescending(e => Math.Abs(e.Amount)).Concat(others.OrderByDescending(e => Math.Abs(e.Amount)).Take(40));
    }
}
