using Base.Service;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>Every tool says whether it gives something to the outside (<see cref="ServiceInfo.GoesOut"/>), and an answer with text of others is marked (<see cref="ServiceInfo.ForeignText"/>).</summary>
public sealed class ToolOutsideTests
{
    [Fact]
    public async Task EveryToolSaysWhetherItGoesOutAndWhetherItsAnswerHoldsForeignText()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var services = kit.App.Services.GetServices<IService>().ToList();
        var tools = services.Where(s => ToolMarks.IsTool(s.GetType())).ToDictionary(s => ToolMarks.Name(s.GetType()), s => s.Info);

        Assert.Empty(ToolMarks.UnsaidOut(services));
        Assert.Empty(tools.Where(t => !t.Value.IsRead && t.Value.GoesOut is null).Select(t => t.Key));
        Assert.True(tools["fetch_merchant_picture"].GoesOut);
        Assert.True(tools["save_legal"].GoesOut);
        Assert.True(tools["read_bookings"].ForeignText);
        Assert.True(tools["read_import_rows"].ForeignText);
    }
}
