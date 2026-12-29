using Base.Ui;

namespace Finance.Pages;

/// <summary>"Zählt zum Vermögen" on the page of a thing of value or a loan: a row of its own with its switch, always in sight; the switch posts to the page and saves at once. Without the right to write it says yes or no.</summary>
internal sealed class CountsRow(string action, bool on, bool write, string labelKey) : IComponent
{
    public void Write(ref Html h) => PartRow.Tray(ref h, [new PartRow(PartRow.Tile("coins", 6), new T(labelKey), null,
        write ? new PostSwitch(action, on, labelKey) : new T(on ? "contract.yes" : "contract.no_word")) { Keys = write }]);
}
