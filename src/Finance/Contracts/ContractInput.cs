using Base.Core;

namespace Finance.Contracts;

public sealed record ContractRequest(string? Direction, string? Name, decimal? Amount, string? Currency, string? Cycle, int? Interval, DateOnly? AnchorOn, DateOnly? EndsOn, Guid? AccountId, Guid? CategoryId,
    bool? IsActive, bool? CountsAsFixedCost, DateOnly? MinTermEndsOn, int? NoticeValue, string? NoticeUnit, bool? AutoRenews, string? CancelState, DateOnly? CancelSentOn, DateOnly? CancelConfirmedOn,
    string? CustomerNumber, string? Contact, string? Note, string? MatchText = null, int? RenewMonths = null);
public sealed record ProposalDto(string ProviderKey, string Name, string Direction, string Currency, string Cycle, int Interval, string Amount, decimal Confidence, bool Sure, int Payments, DateOnly FirstDay, DateOnly LastDay, DateOnly NextDay, Guid? CategoryId, Guid? AccountId);
public sealed record ProposalRequest(string? ProviderKey, string? Currency, string? Direction, string? Cycle, int? Interval, decimal? Amount = null);
/// <summary>A proposal answered as "ended" (on a day, or on the day of its last payment), as "the same as" an existing contract, and a change of a contract from a day.</summary>
public sealed record ProposalEnded(ProposalRequest Proposal, DateOnly? EndsOn);
public sealed record ProposalAttach(ProposalRequest Proposal, Guid? ContractId);
/// <param name="Replaces">The change ahead that is edited (14.14): this one takes its place.</param>
public sealed record ContractChangeFrom(Guid Id, decimal? Amount, Guid? AccountId, DateOnly? From, Guid? Replaces = null);
/// <summary>The contracts (and proposals that were found) that become one with the survivor, and the name and category of the result; without them the survivor's.</summary>
public sealed record MergeRequest(Guid? SurvivorId, Guid[]? AbsorbedIds, bool? Preview, ProposalRequest[]? Proposals = null, string? Name = null, Guid? CategoryId = null);
public sealed record BookingContractRequest(Guid? ContractId, bool? None);

/// <summary>What a person may send about contracts, and the check of it: every wrong field is named (FORM-02), the day of a contract lies inside the dates the plan knows (<see cref="PlanDates"/>).</summary>
public static class ContractInput
{
    public const int MaxNote = 2000;

    /// <summary>The filters and the grouping as the store reads them; what is no id, no rhythm or no grouping is named as wrong.</summary>
    public static ContractFilter Filter(Finance.Services.ContractsQuery q, Validator v)
    {
        Guid[]? Ids(string field, string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            var ids = text.Split(',', 50, StringSplitOptions.TrimEntries).Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).Distinct().ToArray();
            if (ids.Contains(Guid.Empty)) v.Fail(field, Validator.NotValid);
            return ids;
        }
        var cycles = string.IsNullOrWhiteSpace(q.Cycles) ? null : q.Cycles.Split(',', 50, StringSplitOptions.TrimEntries).Distinct().ToArray();
        if (cycles is not null && !cycles.All(IsCycle)) v.Fail("cycles", Validator.NotValid);
        if (q.Group is not null) v.OneOf("group", q.Group, ContractGroups.Kinds);
        return new(q.State, string.IsNullOrWhiteSpace(q.Q) ? null : q.Q.Trim(), Ids("accountIds", q.AccountIds), Ids("categoryIds", q.CategoryIds), cycles, q.Group);
    }

    /// <summary><c>monthly</c>, or <c>monthly:3</c> with an interval of 1 to 52.</summary>
    public static bool IsCycle(string text) =>
        text.Split(':') is var p && ContractCycle.Cycles.Contains(p[0]) && (p.Length == 1 || p.Length == 2 && int.TryParse(p[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) && n is >= 1 and <= 52);

    public static ProposalRequest? Proposal(ProposalRequest b, bool full, out Error? error)
    {
        var v = new Validator();
        if (string.IsNullOrWhiteSpace(b.ProviderKey)) v.Fail("providerKey", Validator.Required);
        else if (b.ProviderKey.Length > ContractStore.MaxKey) v.Fail("providerKey", Validator.TooLong);
        MoneyJson.Currency(v, b.Currency);
        if (full)
        {
            v.OneOf("direction", b.Direction, ContractStore.Directions);
            v.OneOf("cycle", b.Cycle, ContractCycle.Cycles);
            if (b.Interval is not > 0) v.Fail("interval", Validator.Required);
            if (b.Amount is not > 0) v.Fail("amount", Validator.Required);
        }
        error = v.Error;
        return v.Ok ? b : null;
    }

    public static ContractFields? Fields(ContractRequest b, DateOnly today, out Error? error)
    {
        var v = new Validator();
        var direction = v.OneOf("direction", b.Direction ?? "expense", ContractStore.Directions);
        var name = v.Text("name", b.Name, 100);
        var money = MoneyJson.Read(v, b.Amount, b.Currency);
        if (b.Amount is <= 0) v.Fail("amount", "contract.amount");
        var cycle = v.OneOf("cycle", b.Cycle ?? "monthly", ContractCycle.Cycles);
        var interval = v.Int("interval", b.Interval ?? 1, 1, 52);
        if (b.AnchorOn is null) v.Fail("anchorOn", Validator.Required);
        PlanDates.Check(v, "anchorOn", b.AnchorOn, today);
        PlanDates.Check(v, "endsOn", b.EndsOn, today);
        var state = v.OneOf("cancelState", b.CancelState ?? "none", ContractStore.CancelStates);
        // a confirmed cancellation ends the contract: without the day it ends on, it would be expected for ever
        if (state == "confirmed" && b.EndsOn is null) v.Fail("endsOn", "contract.cancel_needs_end");
        if ((b.NoticeValue is null) != string.IsNullOrEmpty(b.NoticeUnit)) v.Fail(b.NoticeValue is null ? "noticeValue" : "noticeUnit", Validator.Required);
        if (b.NoticeValue is not null)
        {
            v.Int("noticeValue", b.NoticeValue, 0, 3650);
            v.OneOf("noticeUnit", b.NoticeUnit, ContractStore.NoticeUnits);
        }
        if (b.RenewMonths is not null) v.Int("renewMonths", b.RenewMonths, 1, 120);
        var customer = v.OptionalText("customerNumber", b.CustomerNumber, 100);
        var contact = v.OptionalText("contact", b.Contact, 300);
        var note = v.OptionalText("note", b.Note, MaxNote, multiline: true);
        var matchText = v.OptionalText("matchText", b.MatchText, 100);
        error = v.Error;
        return v.Ok
            ? new ContractFields(direction, name, money!.Amount, money.Currency, cycle, interval, b.AnchorOn!.Value, b.EndsOn, b.AccountId, b.CategoryId, b.IsActive ?? true, b.CountsAsFixedCost ?? true, b.MinTermEndsOn,
                b.NoticeValue, b.NoticeValue is null ? null : b.NoticeUnit, b.AutoRenews ?? false, state, b.CancelSentOn, b.CancelConfirmedOn, customer, contact, note, MatchText: matchText, RenewMonths: b.RenewMonths)
            : null;
    }
}
