using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Rates;
using Finance.Services;
using Finance.Tax;

namespace Finance.Pages;

internal static class TaxContext
{
    /// <summary>The number of a route part (a year); 0 when it is none.</summary>
    public static int RouteInt(this PageContext c, string name) => int.TryParse(c.Route(name), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
}

/// <summary>The words and addresses the pages of Steuern share.</summary>
internal static class TaxText
{
    public static string CaseAction(Guid id) => "/tax/case/" + id.ToString("D");

    public static string Year(int year) => "/tax/" + year.ToString(CultureInfo.InvariantCulture);

    /// <summary>The address of the year with what the page shows (its look, a code, the cases that do not count, the opened group) kept.</summary>
    public static string Here(int year, string? code = null, string? status = null, string? look = null, string? open = null)
    {
        var query = new List<string>();
        if (look is not null) query.Add("look=" + look);
        if (code is not null) query.Add("code=" + Uri.EscapeDataString(code));
        if (status is not null) query.Add("status=" + Uri.EscapeDataString(status));
        if (open is not null) query.Add("open=" + open);
        return Year(year) + (query.Count == 0 ? "" : "?" + string.Join('&', query));
    }

    /// <summary>The icon and colour of a root of the catalogue; the codes below it take their root's.</summary>
    public static (string Icon, int Cat) Mark(string code) => GermanyTax.RootOf(code) switch
    {
        "werbungskosten" => (Sym.Briefcase, 6), "sonderausgaben" => (Sym.Gift, 7), "spenden" => ("heart", 8), "aussergewoehnliche_belastungen" => ("pill", 3), "sonstige" => (Sym.Tag, 9), _ => ("home", 2),
    };

    /// <summary>An amount of a figure with the words that say it is not all of it; a figure that lacks a rate has no whole-looking number.</summary>
    public static string Amount(in Html h, TaxFigure f) => f.Total.Complete ? PlanText.Money(h, PlanText.Num(f.Total.Amount), f.Total.Currency) : "–";

    public static void Incomplete(ref Html h, TaxFigure f)
    {
        if (f.Total.Complete) return;
        h.Open(Tag.P); h.Class("rm"u8); h.Class("tax-note"u8);
        h.T("wealth.without", "what", WealthText.Missing(h.Texts, f.Total.Missing)); h.Text(" · "); h.Open(Tag.A); h.Set(Attr.Href, "/wealth/rates"); h.T("wealth.rates"); h.Close(Tag.A);
        h.Close(Tag.P);
    }

    /// <summary>A case of a booking: the name it was paid to, else the counterparty, else "no name".</summary>
    public static string Name(in Html h, TaxCandidateDto c) => c.Merchant.Length > 0 ? c.Merchant : c.Counterparty.Length > 0 ? c.Counterparty : h.Plain("tax.no_name");
}

/// <summary>
/// Analyse › Steuern (PAGES.md): the year with its figures (confirmed and suggested are never added) and its cases, those of one merchant and one code as one row that is decided at once; what does not count stands behind a link. "Jahr
/// prüfen", the export, the print view and what was learned are in the bar. While the assistant is off the page says so and leads to its switch.
/// </summary>
// the trips are the stopgap of the wrappers (the store opens its own connections, every one counts); M7 brings it to a handful
[Page("/tax/{year:int?}", FinanzenHost.Perm.Read)]
[Budget(Calls = 2, Trips = 30, Kb = 160, Ms = 150)]
public sealed class TaxPage(ReadTaxView read, ReadTaxGroup readGroup) : Page
{
    private TaxView _view = null!;
    private TaxGroupView? _open;
    private string? _code, _status, _look;
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        _code = c.Query("code") is { Length: > 0 } code && GermanyTax.Knows(code) ? code : null;
        _status = c.Query("status") == "rejected" ? "rejected" : null;
        _look = c.Query("look") is "b" or "c" ? c.Query("look") : null;
        var year = int.TryParse(c.Route("year"), NumberStyles.None, CultureInfo.InvariantCulture, out var y) ? y : (int?)null;
        var r = await c.Run(read, new TaxViewQuery(year));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
        if (_look != "c") return;
        // the look with two sides: the group beside the list is the asked one, else the first
        var open = _view.Groups.FirstOrDefault(g => g.Key == c.Query("open")) ?? Shown("suggested").FirstOrDefault();
        if (open is not null && await c.Run(readGroup, new TaxGroupQuery(_view.Year, open.Key)) is { Ok: true } one) _open = one.Value;
    }

    private List<TaxGroup> Shown(string status) => [.. _view.Groups.Where(g => g.Status == status && (_code is null || g.Code == _code || g.Code.StartsWith(_code + ".", StringComparison.Ordinal)))];

    public override void Define(PageBody page)
    {
        page.Title("tax.title").Layout("stack");
        page.Add(new AnalysisCapsule("tax"));
        if (!_view.Settings.Enabled)
        {
            page.Add(new Card(null, new EmptyState(Ic.Lock, "tax.disabled.title", "tax.disabled.text", "/settings/tax", "tax.disabled.go", Ic.Right)));
            return;
        }
        var (year, overview) = (_view.Year, _view.Overview!);
        var here = TaxText.Here(year, _code, _status, _look);
        page.Add(new TaxHead(_view, _look));
        page.Add(Bar(year));
        if (_view.Groups.Count == 0)
        {
            page.Add(new Card(null, new EmptyState(Ic.Search, "tax.empty.title", "tax.empty.text", _write ? TaxText.Year(year) + "/check" : null, "tax.run", Ic.Refresh)));
            return;
        }
        var (wait, sure, off) = (Shown("suggested"), Shown("confirmed"), Shown("rejected"));
        IComponent rejected = off.Count == 0 || _status is not null ? new Piece((ref Html h) => { }) : new LinkButton(TaxText.Here(year, _code, "rejected", _look), "tax.rejected_list_link", ButtonKind.Quiet) { IconName = Ic.Eye };
        if (_status is not null)
        {
            page.Back(TaxText.Here(year, _code, null, _look));
            page.Add(new TaxRows("tax.status.rejected", "tax.nothing_rejected", off, year, here, _write));
            return;
        }
        switch (_look)
        {
            case "b":
                page.Add(new TaxByCode(overview, _view.Groups, year, here, _write));
                page.Add(new TaxHints(overview));
                page.Add(rejected);
                break;
            case "c":
                page.Add(new TaxSides(wait, sure, _open, year, here, Form, _write, [new TaxHints(overview), rejected]));
                break;
            default:
                page.Add(new Piece((ref Html h) =>
                {
                    h.Open(Tag.Div); h.Class("tax-cols"u8);
                    h.Open(Tag.Div); h.Class("stack"u8);
                    new TaxRows("tax.status.suggested", "tax.nothing_to_check", wait, year, here, _write).Write(ref h);
                    new TaxRows("tax.status.confirmed", "tax.nothing_confirmed", sure, year, here, _write).Write(ref h);
                    rejected.Write(ref h);
                    h.Close(Tag.Div);
                    h.Open(Tag.Div); h.Class("stack"u8);
                    new TaxCodes(overview, year, _code, _look).Write(ref h);
                    new TaxHints(overview).Write(ref h);
                    h.Close(Tag.Div);
                    h.Close(Tag.Div);
                }));
                break;
        }
    }

    private ActionBar Bar(int year)
    {
        var y = TaxText.Year(year);
        List<IComponent> keys = [];
        if (_write)
        {
            keys.Add(new LinkButton(y + "/check", "tax.run", ButtonKind.Primary) { IconName = Ic.Refresh, Dialog = true });
            keys.Add(new LinkButton(y + "/add", "tax.add_short", ButtonKind.Quiet) { IconName = Ic.Plus });
            keys.Add(new LinkButton(y + "/export", "tax.export", ButtonKind.Quiet) { IconName = "download", Dialog = true });
        }
        keys.Add(new LinkButton(y + "/print", "tax.print", ButtonKind.Quiet) { IconName = "file", InMenu = _write });
        keys.Add(new LinkButton("/tax/mappings", "tax.mappings", ButtonKind.Quiet) { IconName = Ic.List, InMenu = _write });
        return new ActionBar(null, null, [.. keys]) { Pill = true };
    }
}
