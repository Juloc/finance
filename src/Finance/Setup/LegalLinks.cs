namespace Finance.Setup;

/// <summary>The two public addresses a person gives Enable Banking: their privacy text and their terms (absolute, with the installation's address).</summary>
public sealed record LegalUrls(string Privacy, string Terms);

/// <summary>
/// The person's public legal texts, as the setup needs them. Stopgap: the page "Rechtstexte" (/settings/legal) is built on its own branch (legal-pages); until the two are joined this is <see cref="NoLegalLinks"/>, and the step shows "Rechtstexte einrichten" as a link.
/// When the service of that branch exists, an implementation reads the two addresses from it and returns null until the person saved the texts once.
/// </summary>
public interface ILegalLinks
{
    /// <summary>The two addresses of this person, or null while the texts were not saved once.</summary>
    Task<LegalUrls?> ForAsync(Guid userId, CancellationToken ct);
}

/// <summary>The stopgap until the legal pages are joined: no texts yet.</summary>
public sealed class NoLegalLinks : ILegalLinks
{
    public Task<LegalUrls?> ForAsync(Guid userId, CancellationToken ct) => Task.FromResult<LegalUrls?>(null);
}
