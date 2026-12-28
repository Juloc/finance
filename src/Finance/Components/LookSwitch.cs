using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Base.Web.Pages;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// "Fassung A B C": the switch between the looks of a page or a card (<see cref="Looks"/>), written for an administrator only. It posts to <see cref="LookPage"/> and comes back to <paramref name="back"/>; with <see cref="FormId"/> it is part of a
/// form instead, whose page keeps what was typed (<see cref="Pressed"/>).
/// </summary>
internal sealed class LookSwitch(string what, char look, string back) : IComponent
{
    public const string Field = "look", WhatField = "what", BackField = "back", Css = "p/LookSwitch.css";
    private static readonly string[] All = ["a", "b", "c"];

    public string? FormId { get; init; }

    /// <summary>The look a post of a form asks for, null when it is an ordinary post.</summary>
    public static string? Pressed(FormData form) => Looks.Valid(form.Get(Field)) ? form.Get(Field) : null;

    public void Write(ref Html h)
    {
        h.Use(Css);
        var keys = new Piece((ref Html w) =>
        {
            w.Open(Tag.Div); w.Class("look"u8);
            w.Open(Tag.Span); w.T("look.name"); w.Close(Tag.Span);
            foreach (var l in All)
                new Button("look.one", l[0] == look ? ButtonKind.Tonal : ButtonKind.Quiet) { Words = [("look", l.ToUpperInvariant())], Name = Field, Value = l, FormId = FormId, NoValidate = FormId is not null, Size = ButtonSize.Small }.Write(ref w);
            w.Close(Tag.Div);
        });
        if (FormId is not null) keys.Write(ref h);
        else new Form("/look", new HiddenField(WhatField, what), new HiddenField(BackField, back), keys) { Layout = "" }.Write(ref h);
    }
}

/// <summary>Takes the choice of a <see cref="LookSwitch"/> and goes back to where it was made.</summary>
[Page("/look", FinanzenHost.Perm.Admin)]
public sealed class LookPage(ChooseLook choose) : Page
{
    public override ValueTask Load(PageContext c) { c.Redirect("/"); return ValueTask.CompletedTask; }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(choose, new LookChoice(form.Get(LookSwitch.WhatField), form.Get(LookSwitch.Field)));
        if (!done.Ok) return PageResult.Fail(done.Error!);
        return PageResult.Redirect(RequestChecks.LocalOrNull(form.Get(LookSwitch.BackField)) ?? "/");
    }

    public override void Define(PageBody page) => page.Title("look.name");
}
