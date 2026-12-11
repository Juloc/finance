using Base.Core;
using Base.Service;
using Finance.Start;

namespace Finance.Services;

/// <summary>The start page as one read: what <see cref="StartService"/> works out (the five tiles and the hints), unchanged. Every figure is the answer of the function that owns it; this only hands it to the page.</summary>
// stopgap (move to base 1.0): StartService opens its own connections (0.x stores); the reads move onto the request's connection in M7
[NoTool("feeds the start page; the figures are the owning services' own")]
public sealed class ReadStart(StartService start) : StoreRead<None, StartAnswer>
{
    protected override async ValueTask<Result<StartAnswer>> Run(Call<None> c) => await start.AnswerAsync(c.UserId, c.Ct);
}
