using Base.Service;
using Base.Ui;
using Finance.Rates;
using Finance.Services;

namespace Finance.Pages;

/// <summary>Kurse: why a total may be incomplete. Whether the fetch is on, how far the table reaches, the last failure and which of the person's currencies have no rate near today (their amounts are named, never counted 1:1).</summary>
[Page("/wealth/rates", FinanzenHost.Perm.Read)]
// the 8 trips are the stopgap: the setting, the job state and the rates are read on their own connections
[Budget(Trips = 8)]
public sealed class RatesPage(ReadRateStatus read) : Page
{
    private RateStatus _status = null!;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _status = r.Value;
    }

    public override void Define(PageBody page)
    {
        var s = _status;
        page.Title("rates.title").WithoutHead().Add(new HiddenHeading("rates.title"));
        List<IComponent> lines = [];
        if (!s.Enabled) lines.Add(new Notice("", new T("rates.off")));
        if (s.Failing) lines.Add(new Notice("", new T("rates.failing")));
        lines.Add(new Piece((ref Html w) =>
        {
            w.Open(Tag.P);
            if (s.Oldest is { } oldest && s.Newest is { } newest) w.T("rates.state", ("oldest", PlanText.Day(oldest)), ("newest", PlanText.Day(newest))); else w.T("rates.none");
            w.Close(Tag.P);
        }));
        if (s.Missing.Count > 0) lines.Add(new Piece((ref Html w) => { w.Open(Tag.P); w.T("rates.missing", "what", string.Join(", ", s.Missing)); w.Close(Tag.P); }));
        page.Add(new Card("rates.title", [.. lines]));
        page.Add(new ActionBar(null, null, new LinkButton("/wealth", "common.back", ButtonKind.Quiet) { IconName = Ic.Left }));
    }
}
