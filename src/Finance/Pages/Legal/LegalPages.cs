using Base.Web;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Legal;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// The public page of a text (privacy or terms): readable by everybody with no sign-in, at a fixed address with the person's public id (<c>/legal/{slug}/privacy</c>, <c>/legal/{slug}/terms</c>). It shows the text with the person's entries in it and nothing else:
/// no menu, no name of the app's data, no other setting. An id nobody has is "not found", the same as an address that is no id.
/// </summary>
public abstract class LegalPublicPage(ReadPublicLegal read, string kind, string titleKey) : Page
{
    private PublicLegal? _legal;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new PublicLegalQuery(c.Route("slug"), kind));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _legal = result.Value;
    }

    public override void Define(PageBody page)
    {
        var blocks = LegalTemplates.Blocks(_legal!.Text);
        var title = blocks.FirstOrDefault(b => b.Part == LegalTemplates.Part.Title).Text;
        if (title is { Length: > 0 }) page.TitleOf(title); else page.Title(titleKey);
        page.Layout("narrow stack");
        page.Add(new Card(null, new LegalText([.. blocks.Where(b => b.Part != LegalTemplates.Part.Title)])));
    }
}

[Page("/legal/{slug}/privacy", PageAttribute.Public, MaxBody = 1024)]
public sealed class LegalPrivacyPage(ReadPublicLegal read) : LegalPublicPage(read, LegalTemplates.Privacy, "legal.privacy");

[Page("/legal/{slug}/terms", PageAttribute.Public, MaxBody = 1024)]
public sealed class LegalTermsPage(ReadPublicLegal read) : LegalPublicPage(read, LegalTemplates.Terms, "legal.terms");

/// <summary>The addresses without an id (<c>/legal/privacy</c>, <c>/legal/terms</c>): an installation of one person goes on to that person's page; with several people there is no "the one", so the address is not found.</summary>
public abstract class LegalSolePage(ReadSoleLegal read, string kind) : Page
{
    public override async ValueTask Load(PageContext c)
    {
        var slug = await c.Run(read, new None());
        if (!slug.Ok) { c.Fail(slug.Error!); return; }
        if (slug.Value is { } s) c.Redirect($"/legal/{s}/{kind}"); else c.Fail(Error.NotFound());
    }

    public override void Define(PageBody page) => page.Title("legal.title");
}

[Page("/legal/privacy", PageAttribute.Public, MaxBody = 1024)]
public sealed class LegalSolePrivacyPage(ReadSoleLegal read) : LegalSolePage(read, LegalTemplates.Privacy);

[Page("/legal/terms", PageAttribute.Public, MaxBody = 1024)]
public sealed class LegalSoleTermsPage(ReadSoleLegal read) : LegalSolePage(read, LegalTemplates.Terms);

/// <summary>A text in blocks: headings, paragraphs (each line of a paragraph is one line of the page) and lists. Every text is encoded by the writer.</summary>
internal sealed class LegalText(IReadOnlyList<LegalTemplates.Block> blocks) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("stack"u8);
        for (var i = 0; i < blocks.Count; i++)
        {
            var b = blocks[i];
            switch (b.Part)
            {
                case LegalTemplates.Part.Heading: h.Open(Tag.H2); h.Text(b.Text); h.Close(Tag.H2); break;
                case LegalTemplates.Part.Item:
                    h.Open(Tag.Ul);
                    for (; i < blocks.Count && blocks[i].Part == LegalTemplates.Part.Item; i++) { h.Open(Tag.Li); h.Text(blocks[i].Text); h.Close(Tag.Li); }
                    i--;
                    h.Close(Tag.Ul);
                    break;
                default:
                    h.Open(Tag.Div); h.Class("stack"u8); h.Class("s"u8);
                    foreach (var line in b.Text.Split('\n')) { h.Open(Tag.P); h.Text(line); h.Close(Tag.P); }
                    h.Close(Tag.Div);
                    break;
            }
        }
        h.Close(Tag.Div);
    }
}

/// <summary>A column of components with the kit's gap (a card is a stack with no gap, so a text under a control needs this, docs/LESSONS.md).</summary>
internal sealed class Column(params IComponent[] children) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("stack"u8);
        foreach (var c in children) c.Write(ref h);
        h.Close(Tag.Div);
    }
}

/// <summary>
/// Einstellungen › Rechtstexte (PAGES.md): the person's privacy text and terms text, each a textarea with the prepared text in it, the entries that fill its placeholders (name, address, e-mail) and the language of the prepared texts, the public addresses with a copy button
/// and a preview, and a way back to the prepared text. They are the person's own whatever the role. Saving marks the texts as looked at once.
/// </summary>
[Page("/settings/legal", Permissions.Session, MaxBody = 128 * 1024)]
public sealed class LegalSettingsPage(ReadLegal read, SaveLegal save, ResetLegal reset) : Page
{
    private LegalView _view = null!;
    private string _origin = "";
    private string? _key;      // the step of the guided setup this page was opened from (?setup=): its save leads on through the frame

    public override async ValueTask Load(PageContext c)
    {
        _origin = c.Origin;
        _key = SetupFrame.From(c);
        var result = await c.Run(read, new None());
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (form.Get("do") == "reset")
        {
            var back = await c.Run(reset, new LegalReset(form.Get("kind")));
            return back.Ok ? PageResult.Redirect("/settings/legal", "legal.reset_done") : PageResult.Fail(back.Error!);
        }
        var key = SetupFrame.From(c);
        var done = await c.Run(save, new LegalSave(form.Get("lang"), form.Get("name"), form.Get("address"), form.Get("email"), form.Get("privacy"), form.Get("terms")));
        return done.Ok ? PageResult.Redirect(key is null ? "/settings/legal" : SetupFrame.AfterStep(key), "legal.saved") : PageResult.From(done.Error!);
    }

    private IComponent Address(string kind, string titleKey)
    {
        var path = $"/legal/{_view.Slug}/{kind}";
        return new Column(new T(titleKey), new CopyText(_origin + path, "legal.copy"),
            new LinkButton(path, "legal.preview", ButtonKind.Quiet) { IconName = Ic.Eye, NewTab = true });
    }

    public override void Define(PageBody page)
    {
        page.Title("legal.title").Sub("legal.sub").Back("/settings").Layout("narrow stack");
        page.Add(new Card("legal.addresses", new Column(new Muted(new T("legal.addresses_text")), Address(LegalTemplates.Privacy, "legal.privacy"), Address(LegalTemplates.Terms, "legal.terms"))));
        page.Add(new Form(_key is null ? "/settings/legal" : "/settings/legal?setup=" + Uri.EscapeDataString(_key),
            new Card("legal.you", new Column(
                new Muted(new T("legal.you_text")),
                new FormSelect("lang", "legal.lang", Form, [new(LegalTemplates.De, "legal.lang.de"), new(LegalTemplates.En, "legal.lang.en")], _view.Lang) { Dropdown = true }.Hint("legal.lang_hint"),
                new FormControl("name", "legal.name", Form, ControlKind.Text, 200, _view.Name).Hints("name"),
                new FormControl("address", "legal.address", Form, ControlKind.Multiline, 500, _view.Address).Hint("legal.address_hint"),
                new FormControl("email", "legal.email", Form, ControlKind.Text, 200, _view.Email).Hints("email"))),
            new Card("legal.privacy", new Column(new FormControl("privacy", "legal.text", Form, ControlKind.Multiline, SaveLegal.MaxText, _view.Privacy).Hint("legal.text_hint"))),
            new Card("legal.terms", new Column(new FormControl("terms", "legal.text", Form, ControlKind.Multiline, SaveLegal.MaxText, _view.Terms).Hint("legal.text_hint"))),
            new Button(_key is null ? "legal.save" : "guide.save_next", ButtonKind.Primary) { IconName = Ic.Check }));
        page.Add(new Card("legal.reset", new Column(new Muted(new T("legal.reset_text")),
            new PostButton("/settings/legal", "legal.reset_privacy") { Mini = false, IconName = Ic.Refresh, Fields = [("do", "reset"), ("kind", LegalTemplates.Privacy)] },
            new PostButton("/settings/legal", "legal.reset_terms") { Mini = false, IconName = Ic.Refresh, Fields = [("do", "reset"), ("kind", LegalTemplates.Terms)] })));
    }
}
