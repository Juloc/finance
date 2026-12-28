using System.Globalization;
using System.Text;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Finance.Tests.Fixtures;

namespace Finance.Tests;

/// <summary>The test data is invented and stays so (SEC-06), and the invented numbers add up, so a reader test that fails points at the reader.</summary>
public class FixtureTests
{
    /// <summary>The public sample IBANs; any other IBAN-shaped text in the test data may be somebody's account.</summary>
    private static readonly HashSet<string> SampleIbans = [FinanzguruWorkbook.SampleIban, "GB82WEST12345698765432"];

    [Fact]
    public void The_test_data_names_only_public_sample_IBANs()
    {
        var files = Directory.EnumerateFiles(Path.Combine(Repository.Root, "dev", "fixtures"))
            .Concat(Directory.EnumerateFiles(Path.Combine(Repository.Root, "tests", "Finance.Tests"), "*.cs", SearchOption.AllDirectories))
            .Concat(Directory.EnumerateFiles(Path.Combine(Repository.Root, "dev", "fake-enable-banking"), "*.cs"));

        // Latin-1 reads every byte, so the file in cp1252 is searched like the others.
        var foreign = files
            .SelectMany(file => Regex.Matches(File.ReadAllText(file, Encoding.Latin1), @"\b[A-Z]{2}[0-9]{2}[A-Z0-9]{11,30}\b").Select(match => match.Value))
            .Where(iban => !SampleIbans.Contains(iban))
            .Distinct()
            .ToArray();

        Assert.True(foreign.Length == 0, "Not a public sample IBAN: " + string.Join(", ", foreign));
    }

    [Fact]
    public void The_finanzguru_sample_adds_up_to_its_balances_and_its_splits_to_their_original()
    {
        decimal Amount(Dictionary<string, string?> row) => decimal.Parse(row["Betrag"]!, CultureInfo.InvariantCulture);
        var bookings = FinanzguruWorkbook.Sample.Where(row => row["Referenz-Original-ID"] is null).Reverse().ToArray();

        var balance = 500.00m;
        foreach (var row in bookings)
        {
            balance += Amount(row);
            Assert.Equal(balance, decimal.Parse(row["Kontostand"]!, CultureInfo.InvariantCulture));
        }
        foreach (var original in FinanzguruWorkbook.Sample.Where(row => row["Split-Typ"] == "Original"))
            Assert.Equal(Amount(original), FinanzguruWorkbook.Sample.Where(row => row["Referenz-Original-ID"] == original["Buchungs-ID"]).Sum(Amount));
    }

    /// <summary>dev/smoke.sh zips dev/fixtures/finanzguru.sheet1.xml into the export it uploads: it is the builder's sample, cell for cell.</summary>
    [Fact]
    public void The_finanzguru_sheet_of_the_smoke_test_is_the_builders_sample()
    {
        using var zip = new ZipArchive(new MemoryStream(FinanzguruWorkbook.Create(FinanzguruWorkbook.Sample)));
        using var stream = zip.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        var built = XDocument.Load(stream);
        var fixture = XDocument.Load(Path.Combine(Repository.Root, "dev", "fixtures", "finanzguru.sheet1.xml"));
        fixture.DescendantNodes().OfType<XComment>().ToList().ForEach(c => c.Remove());

        Assert.True(XNode.DeepEquals(built.Root, fixture.Root), "dev/fixtures/finanzguru.sheet1.xml is not FinanzguruWorkbook.Sample");
    }
}
