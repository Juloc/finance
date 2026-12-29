using Base.Core;
using Base.Data;
using Base.Service;
using Base.Web.Settings;
using Finance.Loans;

namespace Finance.Services;

/// <summary>What the switch does to one payment of the person's own: the loan's name, its payment and what of it is interest and principal at present.</summary>
public sealed record LoanExample(string Name, string Currency, decimal Payment, PaymentSplit Split);

/// <summary>How the sums count: the switch for loan payments and an example from the person's own loans; none when no loan has a plan and a contract, for only those are split.</summary>
public sealed record FigureSettings(bool Split, LoanExample? Example);

/// <summary>Einstellungen › Auswertung: the person's switch for loan payments (<see cref="LoanSettings"/>) with what it does to the payment of a loan of theirs, in one trip.</summary>
[NoTool("a person's own setting is read on the settings page")]
public sealed class ReadFigureSettings(SettingRules rules, TimeProvider time) : Service<None, FigureSettings>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<FigureSettings>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var person = batch.AddPerson(c.UserId);
        var (loans, figures) = LoanStore.Add(batch, c.UserId);
        await batch.RunAsync(c.Ct);
        var book = LoanStore.SplitBookOf(loans.Items, figures.Items);
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        // the same split the analysis makes, of the plan's own payment; a loan that costs no interest shows nothing
        var example = loans.Items.Where(l => l.Fields is { IsActive: true, Payment: not null })
            .Select(l => book.Of(l.Fields.ContractId, today, l.Fields.Payment!.Value) is { Interest: > 0 } split ? new LoanExample(l.Fields.Name, l.Fields.Currency, l.Fields.Payment.Value, split) : null)
            .FirstOrDefault(x => x is not null);
        return new FigureSettings(LoanSettings.On(SettingsRead.Declared(person, rules, SettingScope.Person)), example);
    }
}
