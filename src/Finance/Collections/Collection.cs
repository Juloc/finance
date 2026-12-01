using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Bookings;
using Finance.Categories;
using Finance.Rates;

namespace Finance.Collections;

/// <summary>What a collection's bookings add up to in one currency: the outgoing and the incoming apart, each booking once.</summary>
public sealed record CollectionSum(string Currency, string Out, string In, long Bookings);

/// <summary>The same in the report currency (ARCHITECTURE 15.2): every booking converted at its own day's rate, the outgoing and the incoming apart; a booking without a rate is left out and named by the total.</summary>
public sealed record CollectionConverted(TotalDto Out, TotalDto In);

public sealed record CollectionRow(
    Guid Id, string Name, string Note, int? Color, string? Icon, DateOnly? StartsOn, DateOnly? EndsOn, string Status, long Bookings, long Pending, IReadOnlyList<CollectionSum> Sums, CollectionConverted? Converted = null);

public sealed record CollectionFields(string Name, string Note, int? Color, string? Icon, DateOnly? StartsOn, DateOnly? EndsOn, string Status);

/// <summary>The limits of a person's collections (ARCHITECTURE 13.2).</summary>
public static class CollectionLimits
{
    public const int MaxMembers = 500, MaxCollections = 500;
    public static readonly string[] States = ["active", "completed", "archived"];
}
