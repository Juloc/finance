using System.Text.Json;
using Base.Data;
using Base.Service;
using Base.Web;
using Base.Web.Settings;
using Npgsql;

namespace Finance.Shares;

/// <summary>
/// <b>The owner's AI switch counts for the owner's data</b> (AI-3, decision 557): a call that does not come from the browser (a token, the hub, a rule) and touches an account somebody shared with the person gets none of that owner's
/// data when the owner has "The AI may use my tools" off. The owners who are hidden from the call are read here once, through the base's <see cref="SettingsStore"/> and <see cref="AiToolsSwitch"/>; the shared reads and
/// <see cref="Access"/> then leave those owners out, so a hidden account answers as one that does not exist. A browser page is never asked (<see cref="Via.Browser"/> hides nothing).
/// </summary>
public sealed class ToolReach(NpgsqlDataSource db, SettingsStore settings, BaseAppOptions options)
{
    public async ValueTask<Guid[]> HiddenOwnersAsync(Caller caller, CancellationToken ct)
    {
        if (caller.Via == Via.Browser) return [];
        var owners = await db.QueryAsync("select distinct a.user_id from account_shares s join accounts a on a.id = s.account_id where s.person_id = $1", r => r.GetGuid(0), ct, caller.UserId);
        var hidden = new List<Guid>();
        foreach (var owner in owners)
            if (!AiToolsSwitch.IsOn(Word(await settings.GetAllAsync(owner, ct)), options.AiToolsOffByDefault)) hidden.Add(owner);
        return [.. hidden];
    }

    private static string? Word(IReadOnlyDictionary<string, string> all)
    {
        if (!all.TryGetValue(AiToolsSwitch.Key, out var json)) return null;
        try { using var doc = JsonDocument.Parse(json); return doc.RootElement.ValueKind == JsonValueKind.String ? doc.RootElement.GetString() : null; }
        catch (JsonException) { return null; }
    }
}
