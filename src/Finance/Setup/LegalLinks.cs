using Finance.Services;
namespace Finance.Setup;

/// <summary>The two public addresses a person gives Enable Banking: their privacy text and their terms (absolute, with the installation's address).</summary>
public sealed record LegalUrls(string Privacy, string Terms);

/// <summary>The person's public legal texts, as the setup needs them (<see cref="StoreLegalLinks"/>; the page "Rechtstexte" is /settings/legal).</summary>
public interface ILegalLinks
{
    /// <summary>The two addresses of this person, or null while the texts were not saved once.</summary>
    Task<LegalUrls?> ForAsync(Guid userId, CancellationToken ct);
}

/// <summary>
/// The two addresses from the person's legal texts (<see cref="Finance.Legal.LegalStore"/>), absolute with the installation's own address (the scheme and host of the
/// bank redirect address, the one address the installation knows of itself); null until the person saved the texts once.
/// </summary>
public sealed class StoreLegalLinks(Finance.Legal.LegalStore store, Finance.Banks.BankConfig banks) : ILegalLinks
{
    public async Task<LegalUrls?> ForAsync(Guid userId, CancellationToken ct)
    {
        // only read: a person without a row has saved no texts, and the check must not make one
        if (await store.FindAsync(userId, ct) is not { Reviewed: true } row) return null;
        var origin = Uri.TryCreate(await banks.RedirectUrlAsync(ct), UriKind.Absolute, out var u) ? u.GetLeftPart(UriPartial.Authority) : "";
        return new(origin + LegalPaths.Page(row.Slug, Finance.Legal.LegalTemplates.Privacy), origin + LegalPaths.Page(row.Slug, Finance.Legal.LegalTemplates.Terms));
    }
}
