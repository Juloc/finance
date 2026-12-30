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

    /// <summary>What asked every time before base 2.0.1-dev.190 still does, whatever <see cref="ServiceInfo.GoesOut"/> says: deleting, merging, rolling back, reapplying.</summary>
    private static readonly string[] AskedBefore =
    [
        "delete_account", "delete_asset", "delete_asset_valuation", "delete_booking", "delete_bookings", "delete_budget", "delete_category", "delete_collection",
        "delete_contract", "delete_group", "delete_loan", "delete_merchant", "delete_planned_payment", "delete_rule", "delete_savings_goal", "delete_security",
        "delete_tax_mapping", "delete_trade", "delete_transfer_memory", "fetch_merchant_picture", "leave_share", "lower_share", "merge_categories", "merge_category",
        "merge_contracts", "merge_merchant", "remove_merchant_picture", "reset_legal", "revoke_share", "save_legal", "start_import_rollback", "start_reapply", "start_tax_check"
    ];

    [Fact]
    public async Task TheListOfToolsThatAlwaysAskDidNotGetShorter()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var asks = kit.App.Services.GetServices<IService>().Where(s => ToolMarks.IsTool(s.GetType()) && s.Info.AlwaysAsks).Select(s => ToolMarks.Name(s.GetType())).ToHashSet();

        Assert.Empty(AskedBefore.Except(asks));
        Assert.Superset(new HashSet<string> { "lower_share", "revoke_share", "leave_share", "start_price_refresh", "update_security" }, asks);
    }
}
