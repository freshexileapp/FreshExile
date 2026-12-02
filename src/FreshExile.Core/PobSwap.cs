using System.Globalization;

namespace FreshExile.Core;

/// <summary>
/// One item put into the build by PoB in place of what it would replace: the place (PoB's slot, "Ring 2",
/// "Jewel 49080"), and the build's DPS and EHP change with it there as a fraction (+0.12 = 12% more).
/// </summary>
public sealed record SwapGain(string Slot, double Dps, double Ehp)
{
    /// <summary>Under half a percent either way: the item changes nothing worth saying.</summary>
    public bool IsNoise => Math.Abs(Dps) < 0.005 && Math.Abs(Ehp) < 0.005;
}

/// <summary>PoB's answer to a swap request: the build's own DPS and EHP and, for each item asked, its gain (null: no place for it).</summary>
public sealed record PobSwap(double Dps, double Ehp, IReadOnlyList<SwapGain?> Items)
{
    /// <summary>
    /// "base&lt;TAB&gt;dps&lt;TAB&gt;ehp", then per item "slot&lt;TAB&gt;dps&lt;TAB&gt;ehp" with the item there or "-";
    /// lines joined by '|'. Null when it does not read or holds another count of items.
    /// </summary>
    public static PobSwap? Parse(string answer, int count)
    {
        var lines = answer.Split('|');
        if (lines.Length != count + 1) return null;
        if (lines[0].Split('\t') is not ["base", var bd, var be] || !Num(bd, out var dps) || !Num(be, out var ehp)) return null;
        var items = new List<SwapGain?>(count);
        foreach (var line in lines.Skip(1))
            items.Add(line.Split('\t') is [var slot, var d, var e] && Num(d, out var withDps) && Num(e, out var withEhp)
                ? new SwapGain(slot, Gain(dps, withDps), Gain(ehp, withEhp))
                : null);
        return new PobSwap(dps, ehp, items);
    }

    static double Gain(double before, double after) => before <= 0 ? 0 : Math.Clamp(after / before - 1, -1, 99);

    /// <summary>
    /// The item classes PoB can wear: worn gear, flasks and jewels. Anything else (maps, gems, currency) is not asked about.
    /// </summary>
    public static bool Fits(GameItem item) => !item.IsGem && item.ItemClass is { } c && (Worn.Contains(c) || c.EndsWith(" Flasks", StringComparison.Ordinal));

    static readonly HashSet<string> Worn =
    [
        "Helmets", "Body Armours", "Gloves", "Boots", "Belts", "Amulets", "Rings", "Shields", "Quivers", "Jewels", "Tinctures",
        "Claws", "Daggers", "Rune Daggers", "Wands", "One Hand Swords", "Thrusting One Hand Swords", "One Hand Axes",
        "One Hand Maces", "Sceptres", "Bows", "Staves", "Warstaves", "Two Hand Swords", "Two Hand Axes", "Two Hand Maces",
        "Fishing Rods",
    ];

    /// <summary>"DPS +12% · EHP −3%"; the parts under half a percent left out, "±0" when both are.</summary>
    public static string Label(SwapGain g)
    {
        var parts = new List<string>(2);
        if (Math.Abs(g.Dps) >= 0.005) parts.Add("DPS " + Percent(g.Dps));
        if (Math.Abs(g.Ehp) >= 0.005) parts.Add("EHP " + Percent(g.Ehp));
        return parts.Count == 0 ? "±0" : string.Join(" · ", parts);
    }

    static string Percent(double v) =>
        (v < 0 ? "−" : "+") + (Math.Abs(v) * 100).ToString(Math.Abs(v) < 0.1 ? "0.#" : "0", CultureInfo.InvariantCulture) + "%";

    /// <summary>PoB's slot as the player reads it: "Ring 2" → "кольцо 2", "Jewel 49080" → "джевел (гнездо 49080)".</summary>
    public static string SlotName(string slot) => slot switch
    {
        "Weapon 1" => Loc.T("оружие"),
        "Weapon 2" => Loc.T("вторая рука"),
        "Helmet" => Loc.T("шлем"),
        "Body Armour" => Loc.T("нательник"),
        "Gloves" => Loc.T("перчатки"),
        "Boots" => Loc.T("ботинки"),
        "Belt" => Loc.T("пояс"),
        "Amulet" => Loc.T("амулет"),
        "Ring 1" => Loc.T("кольцо 1"),
        "Ring 2" => Loc.T("кольцо 2"),
        _ when slot.StartsWith("Flask ", StringComparison.Ordinal) => Loc.T($"фласка {slot[6..]}"),
        _ when slot.StartsWith("Jewel ", StringComparison.Ordinal) => Loc.T($"джевел (гнездо {slot[6..]})"),
        _ => slot,
    };

    static bool Num(string s, out double v) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && double.IsFinite(v);
}
