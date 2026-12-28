using Base.Core;

namespace Finance.Planned;

/// <summary>
/// What a person knows of one single payment to come (ARCHITECTURE 14.13): the amount without a sign, and either its <see cref="Day"/> or only its <see cref="Month"/> (the first of it).
/// <see cref="About"/>: the amount is not known to the cent.
/// </summary>
public sealed record PlannedFields(string Direction, decimal Amount, string Currency, bool About, DateOnly? Day, DateOnly? Month, string Name, Guid? AccountId, Guid? CategoryId, Guid? ContractId, string Note)
{
    public bool Income => Direction == "income";
}

/// <summary>
/// A planned payment as it is stored. <see cref="Open"/>: not dropped and met by no booking; a met one whose booking was deleted is open again. <see cref="Keys"/> are the provider keys of its contract.
/// </summary>
public sealed record PlannedPayment(Guid Id, PlannedFields Fields, bool Dropped, Guid? BookingId, bool MetByHand, DateTimeOffset CreatedAt, IReadOnlyList<string> Keys)
{
    public bool Open => !Dropped && BookingId is null;
    public string State => Dropped ? "dropped" : BookingId is null ? "open" : "met";
}

/// <summary>What a person or their AI sends: the day as a day, or a month as any day of it.</summary>
public sealed record PlannedRequest(string? Direction, string? Name, decimal? Amount, string? Currency = null, bool? About = null, DateOnly? Day = null, DateOnly? Month = null, Guid? AccountId = null, Guid? CategoryId = null,
    Guid? ContractId = null, string? Note = null);

public sealed record PlannedUpdate(Guid Id, string? Direction, string? Name, decimal? Amount, string? Currency = null, bool? About = null, DateOnly? Day = null, DateOnly? Month = null, Guid? AccountId = null, Guid? CategoryId = null,
    Guid? ContractId = null, string? Note = null)
{
    public PlannedRequest Request => new(Direction, Name, Amount, Currency, About, Day, Month, AccountId, CategoryId, ContractId, Note);
}

/// <summary>The check of what was sent; every wrong field is named (FORM-02).</summary>
public static class PlannedInput
{
    public const int MaxName = 100, MaxNote = 2000, MaxPlanned = 500;

    public static PlannedFields? Fields(PlannedRequest b, DateOnly today, out Error? error)
    {
        var v = new Validator();
        var direction = v.OneOf("direction", b.Direction ?? "expense", Finance.Contracts.ContractStore.Directions);
        var name = v.Text("name", b.Name, MaxName);
        var money = MoneyJson.Read(v, b.Amount, b.Currency ?? "EUR");
        if (b.Amount is <= 0) v.Fail("amount", "contract.amount");
        if (b.Day is null == b.Month is null) v.Fail("day", b.Day is null ? Validator.Required : Validator.NotValid);
        PlanDates.Check(v, "day", b.Day, today);
        PlanDates.Check(v, "month", b.Month, today);
        var note = v.OptionalText("note", b.Note, MaxNote, multiline: true);
        error = v.Error;
        return v.Ok ? new(direction, money!.Amount, money.Currency, b.About ?? false, b.Day, b.Month is { } m ? new(m.Year, m.Month, 1) : null, name, b.AccountId, b.CategoryId, b.ContractId, note) : null;
    }
}
