using Base.Core;
using Base.Data;
using Base.Service;

namespace Finance.Services;

// stopgap (base: per-app tool switch with ai_off and ServiceInfo.Transient, agreed by the base chief 2026-12-12; switch to it and delete this)
// The base has no hook for an app to gate its tools: a call through the tool door runs the service like a page does (RequestScope.Run), only its caller says how it came (Via.Token or Via.Hub).
// So the gate sits here, in the one class every [Tool] service of this app derives from (a test fails for a [Tool] that does not).

/// <summary>What the person said about the AI reaching their finances: <c>ai_access</c>, one row per person, no row means off. One statement that names the person (DATA-03).</summary>
public sealed class AiSwitch(DataSources data)
{
    public const string Code = "ai_off";

    /// <summary>The answer of every tool while the switch is off. The code is the one the base will use, so the move to the base's part changes nothing for the AI.</summary>
    public static readonly Error Off = new(ErrorKind.Forbidden, Code, "KI-Zugriff ist in Finanzen aus. Einschalten unter Einstellungen › KI.");

    public const string Sql = "select enabled from ai_access where user_id = $1";

    /// <summary>The switch on a connection the caller does not have (an Execute service): the read side of the data sources.</summary>
    public async ValueTask<bool> OnAsync(Guid userId, CancellationToken ct)
    {
        await using var cmd = data.Read.CreateCommand(Sql);
        cmd.Parameters.AddWithValue(userId);
        return await cmd.ExecuteScalarAsync(ct) is true;
    }
}

/// <summary>Lets the host hand every gated service the switch once at the start (a service is a singleton and has no constructor argument for it).</summary>
public interface IAiGated
{
    void Attach(AiSwitch aiSwitch);
}

/// <summary>
/// The base class of every service that is a <c>[Tool]</c> (and of the stores' stopgap bases). It seals <see cref="Service{TIn, TOut}.Run"/>: every call that did not come from the person's own page (<see cref="Via.Token"/>, <see cref="Via.Hub"/> and a hub's <see cref="Via.Rule"/>: closed by default) runs only while the
/// person's switch is on, else it answers <c>ai_off</c>, for reads and writes alike. A call of the person's own page (<see cref="Via.Browser"/>) is never touched. A service that is not attached (no switch known) is refused for the door: closed, never open.
/// </summary>
public abstract class AiService<TIn, TOut> : Service<TIn, TOut>, IAiGated
{
    private AiSwitch? _switch;

    void IAiGated.Attach(AiSwitch aiSwitch) => _switch = aiSwitch;

    protected abstract ValueTask<Result<TOut>> RunTool(Call<TIn> c);

    protected sealed override async ValueTask<Result<TOut>> Run(Call<TIn> c)
    {
        if (Info.Area is Area.User or Area.Admin && c.Caller.Via is not Via.Browser && !await OnAsync(c)) return AiSwitch.Off;
        return await RunTool(c);
    }

    private async ValueTask<bool> OnAsync(Call<TIn> c)
    {
        switch (Info.Op)
        {
            case Op.Read: return (await c.Sql.QueryAsync(AiSwitch.Sql, r => r.GetBoolean(0), c.Ct, c.UserId)).FirstOrDefault();
            case Op.Write: return (await c.Tx.QueryAsync(AiSwitch.Sql, r => r.GetBoolean(0), c.Ct, c.UserId)).FirstOrDefault();
            default: return _switch is not null && await _switch.OnAsync(c.UserId, c.Ct);
        }
    }
}

/// <summary>At the start of the host: hands the switch to every gated service (see <see cref="IAiGated"/>). Not background work: it does something once and ends.</summary>
public sealed class AiGateStart(IEnumerable<IService> services, AiSwitch aiSwitch) : Microsoft.Extensions.Hosting.IHostedService
{
    public Task StartAsync(CancellationToken ct)
    {
        foreach (var service in services.OfType<IAiGated>()) service.Attach(aiSwitch);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}
