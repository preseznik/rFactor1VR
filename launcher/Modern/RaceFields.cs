namespace RFactor1VR.Modern;

using System.Windows.Controls;

internal sealed class RaceFields(string prefix = "", int maxOpponents = 60, int maxLaps = 999)
{
    internal readonly NumberBox Opponents = Ui.Number(prefix + "RaceOpponents", 0, maxOpponents);
    internal readonly ComboBox End = Ui.Combo(prefix + "RaceEnd");
    internal readonly NumberBox Laps = Ui.Number(prefix + "RaceLaps", 1, maxLaps);
    internal readonly NumberBox Minutes = Ui.Number(prefix + "RaceMinutes", 1, 1440);
    internal readonly NumberBox Strength = Ui.Number(prefix + "RaceAiStrength", 50, 120);
    internal readonly ComboBox Formation = Ui.Combo(prefix + "RaceFormation");
    internal readonly ComboBox Flags = Ui.Combo(prefix + "RaceFlags");
    internal readonly NumberBox Damage = Ui.Number(prefix + "RaceDamage", 0, 200);
    internal readonly ComboBox Failures = Ui.Combo(prefix + "RaceFailures");
    internal readonly NumberBox Fuel = Ui.Number(prefix + "RaceFuel", 0, 10);
    internal readonly NumberBox Tires = Ui.Number(prefix + "RaceTires", 0, 10);

    internal void AddTo(PageStack page, bool includeOpponents = true)
    {
        static void Field(PageStack target, string title, System.Windows.UIElement control) =>
            target.Add(new FieldRow(title, control));

        foreach (var (value, text) in new[] { (1, "Laps"), (2, "Time"), (3, "Laps or time, whichever comes first"), (0, "A share of the real race distance (set in rFactor)") })
            End.Items.Add(new Option(value.ToString(), text));
        foreach (var (value, text) in new[] { (0, "Standing start"), (1, "Formation lap, then a standing start"), (2, "Safety car lap, then a rolling start"),
                     (4, "Fast rolling start"), (3, "The track's default") })
            Formation.Items.Add(new Option(value.ToString(), text));
        foreach (var (value, text) in new[] { (0, "None"), (1, "Penalties only"), (2, "Penalties and full-course yellows") })
            Flags.Items.Add(new Option(value.ToString(), text));
        foreach (var (value, text) in new[] { (0, "Off"), (1, "Normal"), (2, "Scaled with the race length") })
            Failures.Items.Add(new Option(value.ToString(), text));

        var first = new PageStack();
        var second = new PageStack();
        if (includeOpponents) Field(first, "Opponents", Opponents);
        Field(first, "Race ends after", End);
        Field(first, "Laps", Laps);
        Field(first, "Minutes", Minutes);
        Field(first, "AI strength (%)", Strength);
        Field(second, "Start", Formation);
        Field(second, "Flag rules", Flags);
        Field(second, "Damage (%)", Damage);
        Field(second, "Mechanical failures", Failures);
        Field(second, "Fuel use (×)", Fuel);
        Field(second, "Tyre wear (×)", Tires);
        page.Add(new Columns(first, second, 1000, 0.5, 30));
    }
}
