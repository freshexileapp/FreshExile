using System.Globalization;
using System.Xml.Linq;

namespace FreshExile.Core;

/// <summary>
/// What one worn item is worth to the build by PoB's own numbers: the build's DPS and EHP with it, and without it
/// (the slot left empty). <see cref="Dps"/> and <see cref="Ehp"/> are the share of the total the item carries:
/// 0.57 = without it the build has 57% less. Negative when the build is better off without it.
/// </summary>
public sealed record ItemWeight(string Slot, int Socket, double Dps, double Ehp)
{
    /// <summary>Under half a percent either way: not worth a label.</summary>
    public bool IsNoise => Math.Abs(Dps) < 0.005 && Math.Abs(Ehp) < 0.005;
}

/// <summary>PoB's numbers for one stage: the build as it stands and each item's share of it.</summary>
public sealed record BuildWeights(double Dps, double Ehp, IReadOnlyList<ItemWeight> Items)
{
    /// <summary>A worn item by its PoB slot ("Ring 2"), a jewel by its tree socket.</summary>
    public ItemWeight? For(string slot, int? socket) =>
        socket is > 0 ? Items.FirstOrDefault(w => w.Socket == socket) : Items.FirstOrDefault(w => w.Socket == 0 && w.Slot == slot);
}

public static class PobWeights
{
    /// <summary>
    /// The build's XML with PoB's active tree, gem set and item set switched to the stage's, so PoB computes the
    /// stage the gear tab shows and not the one PoB was saved on.
    /// </summary>
    public static string ForStage(string xml, Build build, Stage stage)
    {
        var doc = XDocument.Parse(xml);
        var root = doc.Root!;
        if (stage.Tree is { } tree && root.Element("Tree") is { } t && tree.Index < t.Elements("Spec").Count())
            t.SetAttributeValue("activeSpec", tree.Index + 1);
        if (stage.SkillSetIndex is { } si && root.Element("Skills") is { } sk
            && sk.Elements("SkillSet").ElementAtOrDefault(si)?.Attribute("id")?.Value is { } skillSetId)
            sk.SetAttributeValue("activeSkillSet", skillSetId);
        if (build.GearFor(stage) is { } gear && root.Element("Items") is { } it)
        {
            var i = build.ItemSets.ToList().IndexOf(gear.Set);
            if (it.Elements("ItemSet").ElementAtOrDefault(i)?.Attribute("id")?.Value is { } itemSetId)
                it.SetAttributeValue("activeItemSet", itemSetId);
        }
        return doc.ToString(SaveOptions.DisableFormatting);
    }

    /// <summary>
    /// The worker's answer: "base&lt;TAB&gt;dps&lt;TAB&gt;ehp", then "slot&lt;TAB&gt;socket&lt;TAB&gt;dps&lt;TAB&gt;ehp" per item,
    /// each without that item; lines joined by '|'. Null when it does not read.
    /// </summary>
    public static BuildWeights? Parse(string answer)
    {
        var lines = answer.Split('|', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) return null;
        var head = lines[0].Split('\t');
        if (head is not ["base", var bd, var be] || !Num(bd, out var dps) || !Num(be, out var ehp)) return null;
        var items = new List<ItemWeight>();
        foreach (var line in lines.Skip(1))
        {
            if (line.Split('\t') is not [var slot, var so, var d, var e]
                || !int.TryParse(so, NumberStyles.Integer, CultureInfo.InvariantCulture, out var socket)
                || !Num(d, out var withoutDps) || !Num(e, out var withoutEhp)) continue;
            items.Add(new ItemWeight(slot, socket, Share(dps, withoutDps), Share(ehp, withoutEhp)));
        }
        return new BuildWeights(dps, ehp, items);
    }

    /// <summary>The part of <paramref name="with"/> lost without the item: 1 when nothing is left (the main weapon).</summary>
    public static double Share(double with, double without) =>
        with <= 0 ? 0 : Math.Clamp(1 - without / with, -9.99, 1);

    /// <summary>"DPS 57% · EHP 4%": the parts of the build the item carries, the ones under half a percent left out.</summary>
    public static string Label(ItemWeight w)
    {
        var parts = new List<string>(2);
        if (Math.Abs(w.Dps) >= 0.005) parts.Add("DPS " + Percent(w.Dps));
        if (Math.Abs(w.Ehp) >= 0.005) parts.Add("EHP " + Percent(w.Ehp));
        return string.Join(" · ", parts);
    }

    static string Percent(double share) =>
        // an item the build is better off without: its share is negative, shown as what removing it gains
        (share < 0 ? "−" : "") + (Math.Abs(share) * 100).ToString(Math.Abs(share) < 0.1 ? "0.#" : "0", CultureInfo.InvariantCulture) + "%";

    static bool Num(string s, out double v) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && double.IsFinite(v);
}
