using Base.Core;
using Base.Data;
using Base.Service;
using Base.Web;
using Base.Web.Settings;
using Finance.Accounts;
using Finance.Categories;
using Finance.Hints;
using Finance.Jobs;
using Finance.Logic;
using Finance.Merchants;

namespace Finance.Services;

/// <summary>What one press put together and can be taken apart again: the merchants of the step, and how many of the bank's texts.</summary>
public sealed record TidyNameStep(Guid Id, string Name, int Merchants, int Texts);

public sealed record TidyNamesView(IReadOnlyList<MerchantGroup> Groups, IReadOnlyList<TidyNameStep> Steps, int Version)
{
    public int InAll { get; init; }
}

/// <summary>"Gleicher Händler": the groups of bank texts that probably mean one shop, those with the most bookings first, and the last steps. Two trips.</summary>
[NoTool("feeds the page; the tools read and change merchants one by one")]
public sealed class ReadTidyNames(SettingRules rules) : Service<None, TidyNamesView>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<TidyNamesView>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var names = batch.Add(MerchantGroups.NamesSql(false), MerchantGroups.ReadName, c.UserId);
        var known = batch.Add(MerchantGroups.MerchantsSql, MerchantGroups.ReadMerchant, c.UserId);
        var offers = batch.Add(MerchantGroups.OffersSql, MerchantGroups.ReadOffer, c.UserId);
        var apart = batch.Add(MerchantGroups.ApartSql, r => r.GetString(0), c.UserId);
        var steps = batch.Add(
            "select batch_id, min(name), count(*), array_agg(texts) from tidy_name_steps where user_id = $1 and undone_at is null group by 1 order by max(created_at) desc, 1 limit 5",
            r => new TidyNameStep(r.GetGuid(0), r.GetString(1), (int)r.GetInt64(2), r.GetFieldValue<int[]>(3).Sum()), c.UserId);
        await batch.RunAsync(c.Ct);
        var groups = MerchantGroups.Build(names.Items, known.Items, offers.Items, apart.Items.ToHashSet(StringComparer.Ordinal));
        var version = (await c.Sql.PersonAsync(rules, c.UserId, c.Ct)).GetValueOrDefault(TidyVersion.Key) == "2" ? 2 : 1;
        return new TidyNamesView([.. groups.Take(MerchantGroups.Most)], steps.Items, version) { InAll = groups.Count };
    }
}

/// <summary>A group as it stood on the page (<see cref="Stamp"/>); with <see cref="Name"/> and <see cref="Norms"/> what the person changed about it (null: as it stood).</summary>
public sealed record TidyNameItem(string Key, string Stamp, string? Name = null, IReadOnlyList<string>? Norms = null);

public sealed record TidyNamesTake(IReadOnlyList<TidyNameItem> Items);

/// <summary>The step that goes back with one press, and how many merchants it holds.</summary>
public sealed record TidyNamesDone(Guid Step, int Merchants);

/// <summary>Puts the chosen groups together: each gets its merchant, the texts become its spellings. All of one press goes back with one press. A group that looks different by now is passed over.</summary>
[NoTool("the person takes on the page what was proposed there; a tool makes a merchant with CreateMerchant and gives it spellings")]
public sealed class TakeTidyNames(MerchantStore merchants) : Service<TidyNamesTake, TidyNamesDone>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(TidyNamesTake input)
    {
        var v = new Validator();
        if (input.Items.Count is 0 or > MerchantGroups.Most) v.Fail("items", Validator.OutOfRange);
        foreach (var item in input.Items)
        {
            if (item.Name is not null) v.Text("name", item.Name, 100);
            if (item.Name is not null && MerchantIndex.Spelling(item.Name).Length == 0) v.Fail("name", Validator.NotValid);
            if (item.Norms is { Count: 0 }) v.Fail("names", Validator.Required);
        }
        return v.Error;
    }

    protected override async ValueTask<Result<TidyNamesDone>> Run(Call<TidyNamesTake> c)
    {
        var db = new TxDb(c.Tx);
        await PersonLock.TakeAsync(db, c.UserId, c.Ct);
        var found = (await MerchantGroups.LoadAsync(db, c.UserId, c.Ct)).ToDictionary(g => g.Key, StringComparer.Ordinal);
        var chosen = new List<MerchantStore.Gather>();
        foreach (var item in c.In.Items.DistinctBy(i => i.Key))
        {
            if (!found.TryGetValue(item.Key, out var g) || g.Stamp != item.Stamp) continue;
            var norms = g.Names.Select(n => n.Norm).Where(n => item.Norms?.Contains(n) != false).ToList();
            if (norms.Count == 0) continue;
            // a text that holds a chosen one is found by it, whatever the person said: better to say so than to do it
            if (g.Names.Any(n => !norms.Contains(n.Norm) && norms.Exists(s => MerchantGroups.Holds(n.Norm, s)))) return Error.Conflict("merchant.holds", "A text that was left out holds one that was chosen.");
            var name = g.Merchant is null && item.Name?.Trim() is { Length: > 0 } own ? own : g.Name;
            // the name takes further texts along only when all it finds were chosen
            var whole = g.Whole && name == g.Name && norms.Count == g.Names.Count;
            chosen.Add(new(g.Merchant, name, MerchantGroups.Enough(whole ? [MerchantIndex.Spelling(name), .. norms] : norms), norms.Count));
        }
        if (chosen.Count == 0) return Error.NotFound();
        var step = Ids.New();
        return await merchants.GatherAsync(db, c.UserId, chosen, step, c.Ct) is { } refused ? refused : new TidyNamesDone(step, chosen.Count);
    }
}

/// <summary>"Nicht derselbe", or the way back from it.</summary>
public sealed record TidyNamesApart(string? Key, bool Back = false);

/// <summary>Remembers that the texts of a group are not one merchant: the group is not proposed again until the answer is taken back.</summary>
[NoTool("the answer to a proposal of the page")]
public sealed class KeepTidyNamesApart(TimeProvider time) : Service<TidyNamesApart, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(TidyNamesApart input) => input.Key is { Length: 20 } key && key.All(char.IsAsciiHexDigitLower) ? null : Error.NotFound();

    protected override async ValueTask<Result<None>> Run(Call<TidyNamesApart> c)
    {
        var db = new TxDb(c.Tx);
        await PersonLock.TakeAsync(db, c.UserId, c.Ct);
        var key = MerchantGroups.ApartPrefix + c.In.Key;
        if (c.In.Back) return await db.ExecAsync("delete from hint_answers where user_id = $1 and key = $2", c.Ct, c.UserId, key) == 0 ? Error.NotFound() : new None();
        if (!(await MerchantGroups.LoadAsync(db, c.UserId, c.Ct)).Any(g => g.Key == c.In.Key)) return Error.NotFound();
        await SamePaymentAnswers.StoreAsync(db, c.UserId, key, HintStore.Ignored, time.GetUtcNow(), c.Ct);
        return new None();
    }
}

/// <summary>Takes the groups of one press apart again (<see cref="MerchantStore.UngatherAsync"/>).</summary>
[NoTool("the person takes back their own step on the page")]
public sealed class UndoTidyNames(MerchantStore merchants) : Service<TidyUndo, int>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(TidyUndo input) => input.Id is null ? Error.NotFound() : null;

    protected override async ValueTask<Result<int>> Run(Call<TidyUndo> c) => await merchants.UngatherAsync(new TxDb(c.Tx), c.UserId, c.In.Id!.Value, c.Ct);
}

/// <summary>Whether the AI may be asked, and the job that asks it about merchants; the answer is the job's id.</summary>
// Op.Execute: it starts work beside the request; nothing is written by the request itself
[NoTool("an AI does not ask itself")]
public sealed class StartMerchantAi(HubAi hub, MerchantAi ai, JobRegistry jobs) : Service<None, Guid>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Write);

    protected override async ValueTask<Result<Guid>> Run(Call<None> c)
    {
        if (!await hub.AvailableAsync(c.UserId, c.Ct)) return AiCodes.OffError();
        var (id, person) = (Ids.New(), c.UserId);
        return jobs.Start(person, id, (progress, ct) => ai.RunAsync(person, progress, ct)) ? id : StartImportUpload.JobBusy;
    }
}
