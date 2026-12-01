using Base.Core;
using Base.Service;
using Finance.Accounts;
using Finance.Categories;
using Finance.Collections;
using Finance.Contracts;

namespace Finance.Services;

public sealed record ChoiceCategory(Guid Id, Guid? ParentId, string Name, int? Color, string? Icon, bool Archived);
public sealed record ChoiceName(Guid Id, string Name, string? Extra = null);

/// <summary>What the pages of Buchungen offer to choose from: the categories (the tree the picker shows), the accounts, the collections and the contracts. Names only; the person's own, in the order a list shows them.</summary>
public sealed record BookingChoices(IReadOnlyList<ChoiceCategory> Categories, IReadOnlyList<ChoiceName> Accounts, IReadOnlyList<ChoiceName> Collections, IReadOnlyList<ChoiceName> Contracts);

/// <summary>The choices of the filter, of the picker of a category and of the forms of a booking. Names of what the person made (a short list each, bounded), so one call serves a page.</summary>
public sealed class ReadBookingChoices(CategoryStore categories, AccountStore accounts, CollectionStore collections, ContractStore contracts) : StoreRead<None, BookingChoices>
{
    private const int Most = 300;

    protected override async ValueTask<Result<BookingChoices>> Run(Call<None> c)
    {
        var cats = await categories.ListAsync(c.UserId, c.Ct);
        var acc = await accounts.AllAsync(c.UserId, c.Ct);
        var cols = await collections.ListAsync(c.UserId, c.Ct);
        var cons = await contracts.ListAsync(c.UserId, null, c.Ct);
        return new BookingChoices(
            [.. cats.Select(x => new ChoiceCategory(x.Id, x.ParentId, x.Name, x.Color, x.Icon, x.ArchivedAt is not null))],
            [.. acc.Take(Most).Select(a => new ChoiceName(a.Id, a.Name, a.Source + (a.IsActive ? "" : ":hidden")))],
            [.. cols.Take(Most).Select(x => new ChoiceName(x.Id, x.Name))],
            [.. cons.Take(Most).Select(x => new ChoiceName(x.Id, x.Name))]);
    }
}
