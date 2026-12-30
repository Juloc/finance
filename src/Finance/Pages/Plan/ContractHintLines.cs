using System.Globalization;
using Base.Ui;
using Finance.Contracts;
using Finance.Hints;
using Finance.Services;
using Hint = Finance.Hints.Hint;

namespace Finance.Pages;

/// <summary>
/// The hints about contracts as "Braucht dich" and the page of one contract show them: a sign, the sentence and the two answers (<see cref="HintAnswerKeys"/>). The answers post to <paramref name="here"/>.
/// </summary>
internal sealed class ContractHintLines(IReadOnlyDictionary<Guid, ContractRow> rows, IReadOnlyList<PriceChangeRow> changes, IReadOnlyList<ProposalDto> proposals, IReadOnlyDictionary<Guid, ContractCategory> categories, string here, DateOnly today)
{
    /// <summary>Whether there is anything to say: a hint about a thing that is not there any more is left out.</summary>
    public bool Shows(string key) => Read(key) is not null;

    public void Write(ref Html h, IEnumerable<Hint> hints)
    {
        h.Open(Tag.Ul); h.Class("vt-tray"u8);
        foreach (var hint in hints)
        {
            if (!Shows(hint.Key)) continue;
            h.Open(Tag.Li); h.Class("vt-hint"u8); Line(ref h, hint); h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
    }


    private sealed record Say(string Icon, int Colour, string Title, Draw Sub, HintKey Yes, HintKey No, string Href)
    {
        /// <summary>The other name, of the question whether two contracts are one.</summary>
        public string Old { get; init; } = "";

        /// <summary>A third answer, where there is one.</summary>
        public HintKey? Third { get; init; }
    }

    private delegate void Draw(ref Html h);

    /// <summary>The window "Gekündigt" of a contract, filled in with the end by the notice period or with the last payment; it leads back to the page the hint stands on.</summary>
    private string Cancel(ContractRow row, bool last = false) => ContractCancelPage.Href(row.Id, here, last);

    private Say? Read(string key)
    {
        if (ContractHints.Proposal(key) is { } p)
        {
            var found = proposals.FirstOrDefault(x => x.ProviderKey == p.ProviderKey && x.Currency == p.Currency && x.Direction == p.Direction && x.Cycle == p.Cycle && x.Interval == p.Interval);
            if (found is null) return null;
            var view_ = "/contracts/proposal/view?" + ProposalList.Query(found);
            return new("tag", found.CategoryId is { } id && categories.TryGetValue(id, out var cat) && cat.Color is { } c ? c % 10 : (found.ProviderKey.Length % 10), found.Name,
                (ref Html w) => { w.T("contracts.hint.new", ("amount", ContractWords.Money(w, PlanText.Num(found.Amount), found.Currency)), ("cycle", ContractWords.Rhythm(w, found.Cycle, found.Interval))); },
                new HintKey("contract.proposal_yes", Ic.Plus, Href: view_), new HintKey("contracts.hint.no_contract", Ic.X, here, [("do", "answer"), ("key", key)]), view_);
        }
        var parts = key.Split(':');
        if (parts is ["rename", var from_, var into] && Guid.TryParse(from_, out var oldId) && Guid.TryParse(into, out var newId) && rows.TryGetValue(oldId, out var older) && rows.TryGetValue(newId, out var newer))
        {
            var sub = ContractRenames.Pairs([.. rows.Values]).Any(x => x.SameProvider && x.Key == key) ? "contracts.hint.same_sub" : "contracts.hint.renamed_sub";
            return new("link", 4, newer.Name, (ref Html w) => w.T(sub),
                new HintKey("contracts.hint.merge", Ic.Check, Href: "/contracts/merge?survivor=" + newer.Id.ToString("D") + "&absorbed=" + older.Id.ToString("D")),
                new HintKey("contracts.hint.two", Ic.X, here, [("do", "answer"), ("key", key)]), "/contracts/" + newer.Id.ToString("D")) { Old = older.Name };
        }
        if (parts is ["price", var change] && Guid.TryParse(change, out var changeId) && changes.FirstOrDefault(x => x.Id == changeId) is { } price)
        {
            var (from, to) = (PlanText.Num(price.OldAmount), PlanText.Num(price.NewAmount));
            return new("up", 5, price.ContractName,
                (ref Html w) => { w.T("contracts.hint.price_sub", ("to", ContractWords.Money(w, to, price.Currency)), ("from", ContractWords.Money(w, from, price.Currency)), ("month", BudgetPieces.Month(w, price.DetectedOn))); },
                new HintKey("contracts.hint.right", Ic.Check, here, [("do", "price_confirm"), ("id", price.Id.ToString("D"))]), new HintKey("contracts.hint.wrong", Ic.X, here, [("do", "price_ignore"), ("id", price.Id.ToString("D"))]), "/contracts/" + price.ContractId.ToString("D"));
        }
        if (parts is not ["contract", var idText, _, var kind] || !Guid.TryParse(idText, out var contract) || !rows.TryGetValue(contract, out var row)) return null;
        var href = "/contracts/" + row.Id.ToString("D");
        if (kind == "deadline" && row.CancelBy is { } by)
        {
            var days = by.DayNumber - today.DayNumber;
            return new("calendar", 5, row.Name, (ref Html w) =>
            {
                w.Open(Tag.B); w.Class("vt-warn"u8); w.T(days == 1 ? "contracts.hint.day_left" : "contracts.hint.days_left", "n", days.ToString(CultureInfo.InvariantCulture)); w.Close(Tag.B);
                var end = ContractTerm.SuggestedEnd(row.MinTermEndsOn, row.NoticeValue, row.NoticeUnit, row.AutoRenews, row.Cycle, row.Interval, row.DueAnchor, today, today, row.RenewMonths);
                if (ContractFigures.NextEnd(end, row.AutoRenews, row.Cycle, row.Interval, row.RenewMonths) is { } later) { w.Text(", "); w.T("contracts.hint.else_until", "month", BudgetPieces.Month(w, later) + " " + later.Year.ToString(CultureInfo.InvariantCulture)); }
            }, new HintKey("contracts.hint.cancelled", Ic.XCircle, Href: Cancel(row)), new HintKey("contracts.hint.goes_on", Ic.Repeat, here, [("do", "answer"), ("key", key)]), href);
        }
        if (kind == "stopped" && row.StoppedSince is { } since)
            return new("clock", 5, row.Name, (ref Html w) => w.T("contracts.hint.stopped_sub", ("month", ContractWords.Month(w, since, today)), ("amount", ContractWords.Money(w, PlanText.Num(row.Amount), row.Currency)), ("cycle", ContractWords.Rhythm(w, row.Cycle, row.Interval))),
                new HintKey("contracts.hint.ended", Ic.XCircle, Href: Cancel(row, last: true)), new HintKey("contracts.hint.still_comes", Ic.Clock, here, [("do", "answer"), ("key", key)]), href)
                { Third = new HintKey("contracts.hint.elsewhere", Ic.Link, Href: "/contracts/merge?survivor=" + row.Id.ToString("D")) };
        if (kind == "missing")
            return new("clock", 5, row.Name, (ref Html w) =>
            {
                var amount = ContractWords.Money(w, PlanText.Num(row.Amount), row.Currency);
                if (row.Cycle == "weekly") w.T("contracts.hint.missing_week", ("amount", amount), ("cycle", ContractWords.Rhythm(w, row.Cycle, row.Interval)));
                else w.T("contracts.hint.missing_day", ("amount", amount), ("day", row.DueAnchor.Day.ToString(CultureInfo.InvariantCulture)));
            }, new HintKey("contracts.hint.ended", Ic.XCircle, Href: Cancel(row, last: true)), new HintKey("contracts.hint.still_comes", Ic.Clock, here, [("do", "answer"), ("key", key)]), href);
        return null;
    }

    private void Line(ref Html h, Hint hint)
    {
        var say = Read(hint.Key)!;
        var title = hint.Code switch
        {
            "hint.contract.deadline" => "contracts.hint.cancel_q",
            "hint.contract.missing" => "contracts.hint.missing_t",
            "hint.contract.stopped" => "contracts.hint.stopped_t",
            "hint.contract.price" => "contracts.hint.dearer",
            "hint.contract.price_down" => "contracts.hint.cheaper",
            _ => null,
        };
        h.Open(Tag.A); h.Class("vt-what"u8); h.Set(Attr.Href, say.Href);
        new Avatar(say.Title) { IconName = say.Icon, Cat = say.Colour, Size = AvatarSize.Tray }.Write(ref h);
        h.Open(Tag.Span); h.Class("vt-g"u8);
        h.Open(Tag.Span); h.Class("vt-rn"u8); if (hint.Code == "hint.contract.renamed" && say.Old == say.Title) h.T("contracts.hint.same_t", "name", say.Title); else if (hint.Code == "hint.contract.renamed") h.T("contracts.hint.renamed_t", ("old", say.Old), ("new", say.Title)); else if (title is null) h.Text(say.Title); else h.T(title, "name", say.Title); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("vt-rm"u8); say.Sub(ref h); h.Close(Tag.Span);
        h.Close(Tag.Span);
        h.Close(Tag.A);
        new HintAnswerKeys(say.Yes, say.No, say.Third).Write(ref h);
    }
}
