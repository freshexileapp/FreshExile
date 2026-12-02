using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace FreshExile.Core;

/// <summary>
/// An item tooltip read off the screen (OCR lines plus the picture) turned into the text the game would copy with
/// Ctrl+C, for the items the game does not copy: a heist Curio Display and the like. The tooltip's sections stand apart by
/// a wider gap between lines; the colour says what a line is: the name's colour the rarity, blue a mod, red a flag
/// (Corrupted), orange-brown a unique's flavour text.
/// </summary>
public static partial class TooltipText
{
    public static Action<string>? Trace;

    enum Tint { Grey, White, Blue, Red, Orange, Yellow, Teal, Other }

    sealed record Row(string Text, double Y, double H, Tint Tint);

    /// <param name="cased">A line in the tooltip's capitals → as the game writes it (bases, unique names, stats); null when unknown.</param>
    public static string? Build(Pixels crop, IReadOnlyList<OcrLine> lines, Func<string, string?>? cased = null)
    {
        // a lone character is noise off the scene ("3" of a stack beside the tooltip), the stand's own label is not the item
        // Alt's "— UNSCALABLE VALUE" beside a mod is a note, not part of it
        var rows = Rows(crop, lines.Where(l => l.Text.Trim().Length > 1 && !UnscalableRx().IsMatch(l.Text)).ToList())
            .Where(r => !r.Text.Equals("CURIO DISPLAY", StringComparison.OrdinalIgnoreCase)).ToList();
        if (rows.Count == 0) return null;
        // with Alt held the tooltip writes small "Prefix Modifier "of Superstition" (Tier: 2)" over each mod: they say
        // which mods are implicit, and they are not the item's lines
        var lineHeight = rows.Select(r => r.H).OrderBy(h => h).ElementAt(rows.Count / 2);
        bool AffixHeader(Row r) => r.Text.Contains("MODIFIER", StringComparison.OrdinalIgnoreCase)
            || (r.H < lineHeight * 0.8 && r.Tint != Tint.Blue && Flag(r.Text) == null && !RequiresRx().IsMatch(r.Text) && !r.Text.Contains(':'));
        var blocks = Blocks(rows);
        foreach (var b in blocks) Trace?.Invoke("block: " + string.Join(" | ", b.Select(r => $"{r.Tint} {r.Text}")));

        string Case(string s) => cased?.Invoke(s) ?? Title(s);

        // the header: the name and the base of a rare or a unique, one line for anything else
        var head = blocks[0];
        var rarity = head[0].Tint switch
        {
            Tint.Yellow => "Rare",
            Tint.Orange => "Unique",
            Tint.Blue => "Magic",
            Tint.Teal => "Gem",
            _ => "Normal",
        };
        var sb = new StringBuilder();
        if (rarity == "Gem")
        {
            sb.Append("Item Class: Skill Gems\nRarity: Gem\n");
            sb.Append(Case(head[0].Text)).Append('\n');
        }
        else
        {
            var cls = blocks.Skip(1).Take(1).SelectMany(b => b).Select(r => WeaponClass(r.Text)).FirstOrDefault(c => c != null)
                      ?? ClassOfBase(head[^1].Text);
            if (cls != null) sb.Append("Item Class: ").Append(cls).Append('\n');
            sb.Append("Rarity: ").Append(rarity).Append('\n');
            // a rare / unique whose name line is hidden (a boss's life bar over it): the base alone still searches
            if (rarity is "Rare" or "Unique" && head.Count >= 2)
                sb.Append(rarity == "Unique" ? Case(head[0].Text) : Title(head[0].Text)).Append('\n').Append(Case(head[1].Text)).Append('\n');
            else if (rarity is "Rare" or "Unique")
                sb.Append(Title(head[0].Text)).Append('\n').Append(Case(head[0].Text)).Append('\n');
            else sb.Append(Case(head[0].Text)).Append('\n');
        }

        var props = new List<string>();
        var reqs = new List<string>();
        var flags = new List<string>();
        var modBlocks = new List<List<(string Text, bool Implicit)>>();
        var advanced = false;
        var headerImplicit = false;
        var itemLevel = 0;
        foreach (var block in blocks.Skip(1))
        {
            var mods = new List<(string Text, bool Implicit)>();
            foreach (var r in block)
            {
                if (Flag(r.Text) is { } flag) { if (flag.Length > 0) flags.Add(flag); continue; }
                if (ItemLevelRx().Match(r.Text) is { Success: true } il) { itemLevel = int.Parse(il.Groups[1].Value, CultureInfo.InvariantCulture); continue; }
                if (AffixHeader(r))
                {
                    advanced = true;
                    headerImplicit = r.Text.Contains("IMPLICIT", StringComparison.OrdinalIgnoreCase);
                    continue;
                }
                var req = RequiresRx().Match(r.Text);
                if (req.Success) { reqs.AddRange(Requirements(r.Text)); continue; }
                // "ELEMENTAL DAMAGE: 58-115": a grey name with a blue value, a property all the same
                if (PropRx().Match(r.Text) is { Success: true } known && Props.Any(p => p.Equals(known.Groups[1].Value.Trim(), StringComparison.OrdinalIgnoreCase)))
                {
                    props.Add(Prop(known.Groups[1].Value) + ": " + known.Groups[2].Value.Trim().ToLowerInvariant());
                    continue;
                }
                // "CRITICAL STRIKE CL IANCE: 6.45%" under a life bar: a name and a number is a property, never a mod
                if (NumberPropRx().IsMatch(r.Text)) continue;
                switch (r.Tint)
                {
                    case Tint.Blue: mods.Add((Case(ModText(r.Text)), headerImplicit)); break;
                    // a unique's flavour text, a usage hint: not the item's lines
                    case Tint.Orange or Tint.Red: break;
                    default:
                        if (PropRx().Match(r.Text) is { Success: true } p) props.Add(Prop(p.Groups[1].Value) + ": " + p.Groups[2].Value.Trim().ToLowerInvariant());
                        else if (WeaponClass(r.Text) != null) props.Add(Title(r.Text));
                        break;
                }
            }
            if (mods.Count > 0) modBlocks.Add(mods);
        }

        if (props.Count > 0) sb.Append("--------\n").Append(string.Join('\n', props)).Append('\n');
        if (reqs.Count > 0) sb.Append("--------\nRequirements:\n").Append(string.Join('\n', reqs)).Append('\n');
        // without Alt the tooltip shows no item level: 0 searches without one, the section only marks where the mods start
        sb.Append("--------\nItem Level: ").Append(itemLevel).Append('\n');
        // with Alt the headers said which mods are implicit; without, a block of its own over the explicits is the implicit
        // (or an enchant, priced the same way)
        var all = modBlocks.SelectMany((b, i) => b.Select(m => (m.Text, Implicit: advanced ? m.Implicit : modBlocks.Count > 1 && i == 0))).ToList();
        if (all.Any(m => m.Implicit))
            sb.Append("--------\n").Append(string.Join('\n', all.Where(m => m.Implicit).Select(m => m.Text + " (implicit)"))).Append('\n');
        if (all.Any(m => !m.Implicit))
            sb.Append("--------\n").Append(string.Join('\n', all.Where(m => !m.Implicit).Select(m => m.Text))).Append('\n');
        foreach (var f in flags) sb.Append("--------\n").Append(f).Append('\n');
        return sb.ToString().TrimEnd('\n');
    }

    /// <summary>The OCR's pieces of one screen line joined (it splits at wide spaces), top to bottom, each with its colour.</summary>
    static List<Row> Rows(Pixels crop, IReadOnlyList<OcrLine> lines)
    {
        var rows = new List<Row>();
        // one screen line: pieces at the same height standing close side by side; a label on the ground or the game's own
        // interface at that height further off ("ORB OF ALCHEMY", "Rage") is a line of its own
        var groups = new List<List<OcrLine>>();
        foreach (var l in lines.OrderBy(l => l.CenterY))
        {
            var g = groups.FirstOrDefault(g => g.Any(o => Math.Abs(o.CenterY - l.CenterY) < Math.Min(o.H, l.H) * 0.5
                                                         && Math.Max(o.X, l.X) - Math.Min(o.Right, l.Right) < Math.Max(o.H, l.H) * 1.5));
            if (g != null) g.Add(l);
            else groups.Add([l]);
        }
        // the tooltip's lines are centred: each crosses the middle of the tooltip, a piece of the scene beside it does not
        var middle = groups.Select(g => (g.Min(l => l.X) + g.Max(l => l.Right)) / 2).OrderBy(c => c).ElementAtOrDefault(groups.Count / 2);
        foreach (var group in groups.Where(g => g.Min(l => l.X) <= middle && g.Max(l => l.Right) >= middle).OrderBy(g => g.Min(l => l.Y)))
        {
            var text = string.Join(" ", group.OrderBy(l => l.X).Select(l => l.Text.Trim())).Trim();
            if (text.Length == 0) continue;
            // the widest piece carries the line's colour ("68 GOLD" on the ground beside a line is a piece of its own)
            var main = group.OrderByDescending(l => l.W).First();
            rows.Add(new Row(text, group.Min(l => l.Y), group.Max(l => l.Bottom) - group.Min(l => l.Y), TintOf(crop, main)));
        }
        return rows;
    }

    /// <summary>Sections: a gap between two lines well over the usual step starts a new one.</summary>
    static List<List<Row>> Blocks(List<Row> rows)
    {
        // the empty space between one line's letters and the next one's: a section's lines stand about a third of a line
        // apart, sections a line apart (by steps alone, Alt's small affix headers made the steps shorter and split the name)
        var gaps = rows.Zip(rows.Skip(1), (a, b) => b.Y - (a.Y + a.H)).OrderBy(d => d).ToList();
        var lineHeight = rows.Select(r => r.H).OrderBy(h => h).ElementAt(rows.Count / 2);
        var usual = gaps.Count == 0 ? 0 : gaps[(gaps.Count - 1) / 3];
        var cut = Math.Max(usual * 1.7, lineHeight * 0.7);
        var blocks = new List<List<Row>> { new() { rows[0] } };
        for (var i = 1; i < rows.Count; i++)
        {
            if (rows[i].Y - (rows[i - 1].Y + rows[i - 1].H) > cut) blocks.Add([]);
            blocks[^1].Add(rows[i]);
        }
        return blocks;
    }

    /// <summary>The text's colour: the brightest pixels of the line (the letters), averaged, put in a family.</summary>
    static Tint TintOf(Pixels crop, OcrLine line)
    {
        int x0 = Math.Clamp((int)line.X, 0, crop.Width - 1), x1 = Math.Clamp((int)Math.Ceiling(line.Right), x0 + 1, crop.Width);
        int y0 = Math.Clamp((int)line.Y, 0, crop.Height - 1), y1 = Math.Clamp((int)Math.Ceiling(line.Bottom), y0 + 1, crop.Height);
        var px = new List<(int R, int G, int B, int L)>();
        for (var y = y0; y < y1; y++)
            for (var x = x0; x < x1; x++)
            {
                var i = crop.Index(x, y);
                int b = crop.Bgra[i], g = crop.Bgra[i + 1], r = crop.Bgra[i + 2];
                px.Add((r, g, b, Math.Max(r, Math.Max(g, b))));
            }
        if (px.Count == 0) return Tint.Other;
        var top = px.OrderByDescending(p => p.L).Take(Math.Max(1, px.Count / 10)).ToList();
        double R = top.Average(p => p.R), G = top.Average(p => p.G), B = top.Average(p => p.B);
        var tint = Classify(R, G, B);
        Trace?.Invoke(FormattableString.Invariant($"tint {R:0},{G:0},{B:0} {tint} {line.Text}"));
        return tint;
    }

    static Tint Classify(double r, double g, double b)
    {
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        if (max - min < 40) return max > 180 ? Tint.White : Tint.Grey;
        if (b > r + 30 && b > g + 30) return Tint.Blue;
        if (g > r + 30 && b > r + 30) return Tint.Teal;
        if (r > 150 && g > 150 && b < g - 40) return Tint.Yellow;
        if (r > g + 60 && g < 90 && b < 90) return Tint.Red;
        if (r > g + 30 && g > b + 15) return Tint.Orange;
        return Tint.Other;
    }

    /// <summary>A flag line as the game copies it; "" for a line that is dropped (Contraband); null when not a flag.</summary>
    static string? Flag(string text)
    {
        var t = text.Trim().ToUpperInvariant();
        // a life bar over a line eats its end: "CORRUPltu"
        if (t.StartsWith("TWICE CORRUP", StringComparison.Ordinal)) return "Twice Corrupted";
        if (t.StartsWith("CORRUP", StringComparison.Ordinal)) return "Corrupted";
        if (t.StartsWith("MIRRORED", StringComparison.Ordinal)) return "Mirrored";
        if (t.StartsWith("UNIDENTIFIED", StringComparison.Ordinal)) return "Unidentified";
        if (t is "CONTRABAND" or "SPLIT") return "";
        if (t.EndsWith(" ITEM", StringComparison.Ordinal) && t.Split(' ').Length <= 4) return Title(text);
        return null;
    }

    /// <summary>"REQUIRES LEVEL 70, 139 STR, 65 DEX" → "Level: 70", "Str: 139", "Dex: 65".</summary>
    static IEnumerable<string> Requirements(string text)
    {
        var level = RequiresRx().Match(text);
        if (level.Success) yield return "Level: " + level.Groups[1].Value;
        foreach (Match m in AttrRx().Matches(text))
            yield return Title(m.Groups[2].Value) + ": " + m.Groups[1].Value;
    }

    static readonly string[] Props =
    [
        "Quality", "Armour", "Evasion Rating", "Energy Shield", "Ward", "Level", "Map Tier", "Chance to Block", "Physical Damage",
        "Elemental Damage", "Chaos Damage", "Critical Strike Chance", "Attacks per Second", "Weapon Range", "Stack Size", "Area Level",
        "Atlas Drops", "Item Quantity", "Item Rarity", "Monster Pack Size",
        "More Maps", "More Scarabs", "More Currency", "More Divination Cards", "Experience",
    ];

    static string Prop(string key) => Props.FirstOrDefault(p => p.Equals(key.Trim(), StringComparison.OrdinalIgnoreCase)) ?? Title(key);

    /// <summary>The class line a weapon's tooltip shows ("TWO HANDED AXE") → its Item Class ("Two Hand Axes").</summary>
    static string? WeaponClass(string text) => text.Trim().ToUpperInvariant() switch
    {
        "ONE HANDED AXE" => "One Hand Axes",
        "ONE HANDED MACE" => "One Hand Maces",
        "ONE HANDED SWORD" => "One Hand Swords",
        "THRUSTING ONE HANDED SWORD" => "Thrusting One Hand Swords",
        "TWO HANDED AXE" => "Two Hand Axes",
        "TWO HANDED MACE" => "Two Hand Maces",
        "TWO HANDED SWORD" => "Two Hand Swords",
        "BOW" => "Bows",
        "CLAW" => "Claws",
        "DAGGER" => "Daggers",
        "RUNE DAGGER" => "Rune Daggers",
        "SCEPTRE" => "Sceptres",
        "STAFF" => "Staves",
        "WARSTAFF" => "Warstaves",
        "WAND" => "Wands",
        _ => null,
    };

    /// <summary>Items without a class line, by the base's last word: jewellery, jewels, flasks, quivers, heist gear.</summary>
    static string? ClassOfBase(string baseText)
    {
        var last = baseText.Trim().Split(' ').LastOrDefault()?.ToUpperInvariant() ?? "";
        return last switch
        {
            "RING" => "Rings",
            "AMULET" or "TALISMAN" => "Amulets",
            "BELT" or "SASH" or "VISE" => "Belts",
            "JEWEL" => baseText.Contains("Eye", StringComparison.OrdinalIgnoreCase) ? "Abyss Jewels" : "Jewels",
            "FLASK" => baseText.Contains("Life", StringComparison.OrdinalIgnoreCase) ? "Life Flasks"
                : baseText.Contains("Mana", StringComparison.OrdinalIgnoreCase) ? "Mana Flasks"
                : baseText.Contains("Hybrid", StringComparison.OrdinalIgnoreCase) ? "Hybrid Flasks" : "Utility Flasks",
            "QUIVER" => "Quivers",
            "TRINKET" => "Trinkets",
            _ => null,
        };
    }

    /// <summary>"CHIMERIC ETCHER" → "Chimeric Etcher"; "THIEF'S" keeps its small "s".</summary>
    static string Title(string s)
    {
        var t = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(s.Trim().ToLowerInvariant());
        return ApostropheRx().Replace(t, m => m.Value.ToLowerInvariant());
    }

    /// <summary>
    /// A mod line as the stats are looked up: Alt's roll ranges out ("27(26-30)%"), and the marks an icon is read as
    /// ("LEVEL 1 •OARROW NOVA" by a gem's icon): the nearest stat then forgives the letter left over.
    /// </summary>
    static string ModText(string text) => Regex.Replace(NoiseRx().Replace(RangeRx().Replace(text, ""), ""), @"\s+", " ").Trim();

    [GeneratedRegex(@"^[^:]+:\s*[+\-]?\d[\d.,%\- ]*(?:METRES)?$", RegexOptions.IgnoreCase)] private static partial Regex NumberPropRx();
    [GeneratedRegex(@"UNSCALABLE\s+VALUE", RegexOptions.IgnoreCase)] private static partial Regex UnscalableRx();
    [GeneratedRegex(@"[^\p{L}\p{N}\s%+\-.,'():/]")] private static partial Regex NoiseRx();
    [GeneratedRegex(@"^ITEM\s+LEVEL\s*:\s*(\d+)", RegexOptions.IgnoreCase)] private static partial Regex ItemLevelRx();
    /// <summary>The roll's range Alt shows: "27(26-30)%".</summary>
    [GeneratedRegex(@"\(\s*\d+(?:\.\d+)?\s*-\s*\d*(?:\.\d+)?\s*\)")] private static partial Regex RangeRx();
    [GeneratedRegex(@"^REQUIRES[\s-]+LEVEL\s+(\d+)", RegexOptions.IgnoreCase)] private static partial Regex RequiresRx();
    [GeneratedRegex(@"(\d+)\s+(STR|DEX|INT)\b", RegexOptions.IgnoreCase)] private static partial Regex AttrRx();
    [GeneratedRegex(@"^([A-Za-z][A-Za-z ]+?)\s*:\s*(.+)$")] private static partial Regex PropRx();
    [GeneratedRegex(@"'S\b")] private static partial Regex ApostropheRx();
}
