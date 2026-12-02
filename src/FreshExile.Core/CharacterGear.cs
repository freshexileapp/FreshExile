using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FreshExile.Core;

/// <summary>An item the character wears, from its public profile: the PoB slot, the item as PoB reads it, its art.</summary>
public sealed record CharacterItem(string Slot, string PobText, PobItem Item, string? IconUrl);

/// <summary>The character's worn items from the profile's "get-items" answer, turned into PoB's item text.</summary>
public static partial class CharacterGear
{
    /// <summary>The profile's inventory id (and a flask's position) → PoB's slot; null for what PoB does not wear (the swap set, the stash).</summary>
    public static string? SlotOf(string inventoryId, int x) => inventoryId switch
    {
        "Weapon" => "Weapon 1",
        "Offhand" => "Weapon 2",
        "Helm" => "Helmet",
        "BodyArmour" => "Body Armour",
        "Gloves" => "Gloves",
        "Boots" => "Boots",
        "Amulet" => "Amulet",
        "Ring" => "Ring 1",
        "Ring2" => "Ring 2",
        "Ring3" => "Ring 3",
        "Belt" => "Belt",
        "Flask" when x is >= 0 and < 5 => "Flask " + (x + 1).ToString(CultureInfo.InvariantCulture),
        "VisceraHead" => "Head",
        "VisceraBody" => "Body",
        "VisceraArm" => "Arm",
        "VisceraLeg" => "Leg",
        // a tree jewel by its socket's position: the worker finds the socket ("J3" → the tree's fourth jewel socket)
        "PassiveJewels" when x >= 0 => "J" + x.ToString(CultureInfo.InvariantCulture),
        _ => null,
    };

    /// <summary>
    /// The jewels of a "get-passive-skills" answer ("J&lt;x&gt;" by socket position), cluster jewels left out: the tree
    /// behind them is the stage's on both sides.
    /// </summary>
    public static List<CharacterItem> ReadJewels(JsonElement passives) =>
        Read(passives).Where(j => !j.Item.BaseType.Contains("Cluster Jewel", StringComparison.Ordinal)).ToList();

    /// <summary>The worn items of a "get-items" answer; one that does not read is left out.</summary>
    public static List<CharacterItem> Read(JsonElement root)
    {
        var list = new List<CharacterItem>();
        if (!root.TryGetProperty("items", out var arr) || arr.ValueKind != JsonValueKind.Array) return list;
        var id = 1;
        foreach (var item in arr.EnumerateArray())
        {
            var inv = Str(item, "inventoryId") ?? "";
            var x = item.TryGetProperty("x", out var xe) && xe.ValueKind == JsonValueKind.Number ? xe.GetInt32() : 0;
            if (SlotOf(inv, x) is not { } slot) continue;
            var text = PobText(item);
            if (PobItems.ParseItem(id++, text) is not { } parsed) continue;
            list.Add(new CharacterItem(slot, text, parsed, Str(item, "icon")));
        }
        return list;
    }

    static readonly string[] Rarities = ["Normal", "Magic", "Rare", "Unique"];

    static readonly (string Key, string Line)[] Influences =
    [
        ("shaper", "Shaper"), ("elder", "Elder"), ("crusader", "Crusader"), ("redeemer", "Redeemer"),
        ("hunter", "Hunter"), ("warlord", "Warlord"), ("searing", "Searing Exarch"), ("tangled", "Eater of Worlds"),
    ];

    /// <summary>The item the way PoB's own import writes it: rarity, name, base, properties, then the mods by kind.</summary>
    public static string PobText(JsonElement item)
    {
        var sb = new StringBuilder();
        void Add(string s) => sb.Append(s).Append('\n');
        var frame = item.TryGetProperty("frameType", out var f) && f.ValueKind == JsonValueKind.Number ? f.GetInt32() : 2;
        Add("Rarity: " + (frame is >= 0 and <= 3 ? Rarities[frame] : frame == 9 ? "Relic" : "Rare").ToUpperInvariant().Replace("RELIC", "UNIQUE"));
        if (Str(item, "name") is { Length: > 0 } name) Add(Clean(name));
        Add(Clean(Str(item, "typeLine") ?? Str(item, "baseType") ?? ""));
        if (item.TryGetProperty("properties", out var props) && props.ValueKind == JsonValueKind.Array)
            foreach (var p in props.EnumerateArray())
            {
                var pn = Clean(Str(p, "name") ?? "");
                if (pn.Length == 0 || pn.Contains('{')) continue; // "{0} per second": a templated line PoB does not read
                if (p.TryGetProperty("values", out var v) && v.ValueKind == JsonValueKind.Array && v.GetArrayLength() > 0
                    && v[0].ValueKind == JsonValueKind.Array && v[0].GetArrayLength() > 0 && v[0][0].ValueKind == JsonValueKind.String)
                    Add(pn + ": " + v[0][0].GetString());
                // a line without a value ("Warstaff", "Two Handed Sword") is the item's class: PoB would take it for a mod
            }
        if (item.TryGetProperty("ilvl", out var il) && il.ValueKind == JsonValueKind.Number) Add("Item Level: " + il.GetInt32().ToString(CultureInfo.InvariantCulture));
        if (item.TryGetProperty("sockets", out var so) && so.ValueKind == JsonValueKind.Array)
        {
            // sockets of one group joined by "-", the groups by " "
            var parts = new StringBuilder();
            var group = -1;
            foreach (var s in so.EnumerateArray())
            {
                var g = s.TryGetProperty("group", out var ge) && ge.ValueKind == JsonValueKind.Number ? ge.GetInt32() : 0;
                if (parts.Length > 0) parts.Append(g == group ? '-' : ' ');
                group = g;
                parts.Append(Str(s, "sColour") ?? "W");
            }
            Add("Sockets: " + parts);
        }
        var enchant = Mods(item, "enchantMods");
        var scourge = Mods(item, "scourgeMods");
        var implicits = Mods(item, "implicitMods");
        Add("Implicits: " + (enchant.Count + scourge.Count + implicits.Count).ToString(CultureInfo.InvariantCulture));
        foreach (var m in enchant) Add("{enchant}" + m);
        foreach (var m in scourge) Add("{scourge}" + m);
        foreach (var m in implicits) Add(m);
        foreach (var m in Mods(item, "fracturedMods")) Add("{fractured}" + m);
        foreach (var m in Mods(item, "explicitMods")) Add(m);
        foreach (var m in Mods(item, "craftedMods")) Add("{crafted}" + m);
        var inf = item.TryGetProperty("influences", out var ie) && ie.ValueKind == JsonValueKind.Object ? ie : default;
        foreach (var (key, line) in Influences)
            if ((inf.ValueKind == JsonValueKind.Object && inf.TryGetProperty(key, out var on) && on.ValueKind == JsonValueKind.True)
                || (item.TryGetProperty(key, out var top) && top.ValueKind == JsonValueKind.True))
                Add(line + " Item");
        if (Flag(item, "fractured")) Add("Fractured Item");
        if (Flag(item, "synthesised")) Add("Synthesised Item");
        if (Flag(item, "duplicated")) Add("Mirrored");
        if (Flag(item, "corrupted")) Add("Corrupted");
        return sb.ToString().TrimEnd('\n');
    }

    static List<string> Mods(JsonElement item, string key) =>
        item.TryGetProperty(key, out var a) && a.ValueKind == JsonValueKind.Array
            ? a.EnumerateArray().Select(m => m.ValueKind == JsonValueKind.String ? m.GetString() : Str(m, "description"))
                // a line may hold two stats ("+10 to Strength\n+10 to Dexterity"): PoB reads one per line
                .Where(s => !string.IsNullOrEmpty(s)).SelectMany(s => Clean(s!).Split('\n')).Where(s => s.Length > 0).ToList()
            : [];

    static bool Flag(JsonElement e, string key) => e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.True;

    static string? Str(JsonElement e, string key) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>The site's markup out: "[Freeze|Freeze]" → "Freeze", "[Shock]" → "Shock", and the "&lt;&lt;set:MS&gt;&gt;" prefixes.</summary>
    static string Clean(string s) => Markup().Replace(SetTag().Replace(s, ""), m => m.Groups[2].Success ? m.Groups[2].Value : m.Groups[1].Value).Trim();

    [GeneratedRegex(@"\[([^\]\|]+)(?:\|([^\]]+))?\]")]
    private static partial Regex Markup();

    [GeneratedRegex(@"<<set:[A-Z]+>>")]
    private static partial Regex SetTag();
}

/// <summary>One of the stage's items put into the character's gear: the slot it went to and the build's numbers with it.</summary>
public sealed record GapSlot(string Slot, string Used, double Dps, double Ehp);

/// <summary>
/// The character's gear against the stage's, on the stage's tree, gems and config: the stage as written (the goal), the
/// same build dressed in the character's items (where the character is), and for each of the stage's items the latter
/// with that one item put in (what buying it gives).
/// </summary>
public sealed record PobGap(double GoalDps, double GoalEhp, double Dps, double Ehp, IReadOnlyList<GapSlot> Slots)
{
    /// <summary>Where each of the character's jewels was put: "J3" → "Jewel 26725".</summary>
    public IReadOnlyDictionary<string, string> Worn { get; init; } = new Dictionary<string, string>();

    public GapSlot? For(string slot) => Slots.FirstOrDefault(s => s.Slot == slot);

    /// <summary>What the item adds to the character: its share over where the character is now (0.12 = +12%).</summary>
    public SwapGain Gain(GapSlot s) => new(s.Used, Dps > 0 ? s.Dps / Dps - 1 : 0, Ehp > 0 ? s.Ehp / Ehp - 1 : 0);

    /// <summary>"goal⇥dps⇥ehp|me⇥dps⇥ehp|worn⇥J3⇥Jewel 26725|…|slot⇥used⇥dps⇥ehp|…"; null when it does not read.</summary>
    public static PobGap? Parse(string answer)
    {
        var lines = answer.Split('|', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length < 2) return null;
        if (lines[0].Split('\t') is not ["goal", var gd, var ge] || !Num(gd, out var gD) || !Num(ge, out var gE)) return null;
        if (lines[1].Split('\t') is not ["me", var md, var me] || !Num(md, out var mD) || !Num(me, out var mE)) return null;
        var slots = new List<GapSlot>();
        var worn = new Dictionary<string, string>();
        foreach (var l in lines.Skip(2))
            if (l.Split('\t') is ["worn", var key, var at]) worn[key] = at;
            else if (l.Split('\t') is [var slot, var used, var d, var e] && Num(d, out var dv) && Num(e, out var ev))
                slots.Add(new GapSlot(slot, used, dv, ev));
        return new PobGap(gD, gE, mD, mE, slots) { Worn = worn };
    }

    static bool Num(string s, out double v) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && double.IsFinite(v);
}
