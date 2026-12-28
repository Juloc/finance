using Base.Core;
using Base.Data;
using Base.Service;
using Finance.Forecast;
using Finance.Notices;

namespace Finance.Services;

/// <summary>What the person is told about, with the currency its amount is in.</summary>
public sealed record NoticeSettings(NoticeChoice Choice, string Currency);

/// <summary>Einstellungen › Warnungen: the person's choice (<see cref="NoticeChoice"/>). It is saved with the base's SaveSettings.</summary>
[NoTool("a person's own setting is read on the settings page")]
public sealed class ReadNoticeSettings : Service<None, NoticeSettings>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<NoticeSettings>> Run(Call<None> c)
    {
        var stored = await c.Sql.QueryAsync("select value::text from user_settings where user_id = $1 and key = $2", r => r.GetString(0), c.Ct, c.UserId, NoticeChoice.Key);
        return new NoticeSettings(NoticeChoice.Read(stored.Count == 0 ? null : stored[0]), await ForecastService.ReportCurrencyAsync(c.Sql, c.UserId, c.Ct));
    }
}
