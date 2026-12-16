using Base.Core;
using Base.Data;
using Base.Service;
using Base.Web.Settings;
using Finance.Loans;

namespace Finance.Services;

/// <summary>Einstellungen › Auswertung: the person's switch for loan payments (<see cref="LoanSettings"/>), in one trip.</summary>
[NoTool("a person's own setting is read on the settings page")]
public sealed class ReadFigureSettings(SettingRules rules) : Service<None, bool>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<bool>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var person = batch.AddPerson(c.UserId);
        await batch.RunAsync(c.Ct);
        return LoanSettings.On(SettingsRead.Declared(person, rules, SettingScope.Person));
    }
}
