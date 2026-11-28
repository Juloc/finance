using System.Globalization;

namespace Finance.Tests;

/// <summary>Runs a test under another culture of the host ("" is the invariant one) and puts the old one back.</summary>
internal sealed class CultureScope : IDisposable
{
    private readonly CultureInfo previous = CultureInfo.CurrentCulture;

    public CultureScope(string name) => CultureInfo.CurrentCulture = name.Length == 0 ? CultureInfo.InvariantCulture : new CultureInfo(name);

    public void Dispose() => CultureInfo.CurrentCulture = previous;
}
