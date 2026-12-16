using Base.Core;
using Base.Service;
using Finance.Legal;

namespace Finance.Services;

/// <summary>What the settings page shows: the person's entries, both texts as they stand (the prepared one where nothing was changed), their public id and whether the page was saved once.</summary>
public sealed record LegalView(string Slug, string Lang, string Name, string Address, string Email, string Privacy, string Terms, bool PrivacyCustom, bool TermsCustom, bool Reviewed);

/// <summary>What the person saves: the language of the prepared texts, the three entries and the two texts.</summary>
public sealed record LegalSave(string? Lang, string? Name, string? Address, string? Email, string? Privacy, string? Terms);

/// <summary>Which text goes back to the prepared one: <c>privacy</c> or <c>terms</c>.</summary>
public sealed record LegalReset(string? Kind);

/// <summary>Where the links are to point: the origin of the request (<c>https://host</c>), so a service that has no request can still give whole addresses. Null gives the paths only.</summary>
public sealed record LegalLinksQuery(string? Origin = null);

/// <summary>The public addresses of the person's two pages (paths, and whole addresses when an origin was given) and whether the texts were looked at once (the settings page was saved). For the setup flow.</summary>
public sealed record LegalLinks(string PrivacyPath, string TermsPath, string PrivacyUrl, string TermsUrl, bool Reviewed);

/// <summary>Which public page: the public id from the address and the kind (<c>privacy</c> or <c>terms</c>).</summary>
public sealed record PublicLegalQuery(string? Slug, string? Kind);

/// <summary>A public page: its text with the person's entries filled in, and nothing else of the person.</summary>
public sealed record PublicLegal(string Kind, string Text);

internal static class LegalPaths
{
    public static string Page(string slug, string kind) => $"/legal/{slug}/{kind}";
    public static bool IsSlug(string? slug) => slug is { Length: 20 } && slug.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
}

/// <summary>The person's own legal texts and entries for the settings page. They are the person's own whatever the role, as the settings are.</summary>
[NoTool("the texts are published under the person's name; they are written by the person on the page")]
public sealed class ReadLegal(LegalStore store) : Service<None, LegalView>
{
    public override ServiceInfo Info => new(Op.Read, Permissions.Session);

    protected override async ValueTask<Result<LegalView>> Run(Call<None> c)
    {
        var r = await store.GetAsync(c.UserId, c.Ct);
        return new LegalView(r.Slug, r.Lang, r.Name, r.Address, r.Email, r.Privacy ?? LegalTemplates.Default(LegalTemplates.Privacy, r.Lang), r.Terms ?? LegalTemplates.Default(LegalTemplates.Terms, r.Lang), r.Privacy is not null, r.Terms is not null, r.Reviewed);
    }
}

/// <summary>
/// Saves the entries and the two texts. A text that is empty or the same as the prepared one of the chosen language is stored as null, so it follows the prepared text and keeps its placeholders. Saving marks the texts as looked at (<see cref="LegalLinks.Reviewed"/>).
/// Only the person's own row is changed (the person is the caller's).
/// </summary>
[NoTool("the texts are published under the person's name; they are written by the person on the page")]
public sealed class SaveLegal(LegalStore store) : Service<LegalSave, None>
{
    public const int MaxText = 20000;

    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    private static string? Own(string kind, string lang, string? text)
    {
        var t = LegalTemplates.Normalize(text ?? "");
        return t.Length == 0 || t == LegalTemplates.Normalize(LegalTemplates.Default(kind, lang)) ? null : t;
    }

    protected override Error? Validate(LegalSave input)
    {
        var v = new Validator();
        v.OneOf("lang", input.Lang, [LegalTemplates.De, LegalTemplates.En]);
        v.OptionalText("name", input.Name, 200);
        v.OptionalText("address", input.Address, 500, multiline: true);
        v.OptionalText("email", input.Email, 200);
        v.OptionalText("privacy", input.Privacy, MaxText, multiline: true);
        v.OptionalText("terms", input.Terms, MaxText, multiline: true);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<LegalSave> c)
    {
        var i = c.In;
        await store.GetAsync(c.UserId, c.Ct);                                       // the row exists
        await store.SaveAsync(c.UserId, i.Lang!, (i.Name ?? "").Trim(), LegalTemplates.Normalize(i.Address ?? ""), (i.Email ?? "").Trim(), Own(LegalTemplates.Privacy, i.Lang!, i.Privacy), Own(LegalTemplates.Terms, i.Lang!, i.Terms), c.Ct);
        c.Wrote();
        return new None();
    }
}

/// <summary>Puts one text back to the prepared one.</summary>
[NoTool("the texts are published under the person's name; they are written by the person on the page")]
public sealed class ResetLegal(LegalStore store) : Service<LegalReset, None>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override Error? Validate(LegalReset input)
    {
        var v = new Validator();
        v.OneOf("kind", input.Kind, [LegalTemplates.Privacy, LegalTemplates.Terms]);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<LegalReset> c)
    {
        await store.GetAsync(c.UserId, c.Ct);
        await store.ResetAsync(c.UserId, c.In.Kind!, c.Ct);
        c.Wrote();
        return new None();
    }
}

/// <summary>The two public addresses of the signed-in person and whether the texts were looked at once. Made for the setup flow, which names the addresses in the application at the bank interface provider.</summary>
[NoTool("an address the person copies from the page; no AI needs it")]
public sealed class ReadLegalLinks(LegalStore store) : Service<LegalLinksQuery, LegalLinks>
{
    public override ServiceInfo Info => new(Op.Read, Permissions.Session);

    protected override async ValueTask<Result<LegalLinks>> Run(Call<LegalLinksQuery> c)
    {
        var r = await store.GetAsync(c.UserId, c.Ct);
        var origin = (c.In.Origin ?? "").TrimEnd('/');
        var (privacy, terms) = (LegalPaths.Page(r.Slug, LegalTemplates.Privacy), LegalPaths.Page(r.Slug, LegalTemplates.Terms));
        return new LegalLinks(privacy, terms, origin + privacy, origin + terms, r.Reviewed);
    }
}

/// <summary>
/// A public page: anybody may ask, with no session and no caller. The answer is the text with the entries filled in and nothing else (no name of an account, no id, no other setting). An id that is not a public id, or that nobody has, is "not found".
/// </summary>
public sealed class ReadPublicLegal(LegalStore store) : Service<PublicLegalQuery, PublicLegal>
{
    public override ServiceInfo Info => ServiceInfo.Public(Op.Read);

    protected override async ValueTask<Result<PublicLegal>> Run(Call<PublicLegalQuery> c)
    {
        if (!LegalPaths.IsSlug(c.In.Slug) || !LegalTemplates.IsKind(c.In.Kind)) return Error.NotFound();
        if (await store.BySlugAsync(c.In.Slug!, c.Ct) is not { } r) return Error.NotFound();
        var kind = c.In.Kind!;
        var text = (kind == LegalTemplates.Privacy ? r.Privacy : r.Terms) ?? LegalTemplates.Default(kind, r.Lang);
        return new PublicLegal(kind, LegalTemplates.Fill(text, r.Name, r.Address, r.Email));
    }
}

/// <summary>The public id of the one person of an installation that has exactly one, for the addresses without an id; null for none or several.</summary>
public sealed class ReadSoleLegal(LegalStore store) : Service<None, string?>
{
    public override ServiceInfo Info => ServiceInfo.Public(Op.Read);

    protected override async ValueTask<Result<string?>> Run(Call<None> c) => await store.SoleSlugAsync(c.Ct);
}
