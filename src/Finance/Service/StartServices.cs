using Base.Core;
using Base.Service;
using Finance.Categories;
using Finance.Start;

namespace Finance.Services;

/// <summary>
/// The start page as one read: what <see cref="StartService"/> works out (the five tiles and the hints), unchanged. Every figure is the answer of the function that owns it; this only hands it to the page. The one thing it adds is the
/// name of the category a "spending" hint is about (the hint holds its id), so the sentence can be written.
/// </summary>
// stopgap (move to base 1.0): StartService opens its own connections (0.x stores); the reads move onto the request's connection in M7
[NoTool("feeds the start page; the figures are the owning services' own")]
public sealed class ReadStart(StartService start, CategoryStore categories) : StoreRead<None, StartAnswer>
{
    protected override async ValueTask<Result<StartAnswer>> RunTool(Call<None> c)
    {
        var answer = await start.AnswerAsync(c.UserId, c.Ct);
        if (!answer.Hints.Items.Any(h => h.Args.ContainsKey("categoryId"))) return answer;
        var names = (await categories.ListAsync(c.UserId, c.Ct)).ToDictionary(x => x.Id.ToString(), x => x.Name);
        var items = answer.Hints.Items.Select(h => h.Args.TryGetValue("categoryId", out var id) && names.TryGetValue(id, out var name)
            ? h with { Args = new Dictionary<string, string>(h.Args) { ["category"] = name } } : h).ToList();
        return answer with { Hints = answer.Hints with { Items = items } };
    }
}
