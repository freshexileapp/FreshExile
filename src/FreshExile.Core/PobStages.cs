using System.Globalization;
using System.Xml.Linq;

namespace FreshExile.Core;

/// <summary>
/// A guide put together from snapshots of a build that keeps changing (a streamer's live PoB): every snapshot's current
/// state (the tree, gem set and item set PoB has open) becomes one more stage, titled by the character's level
/// ("Ур. 38", which the level switch reads). The result is an ordinary PoB XML, marked so the next snapshot appends to it.
/// </summary>
public static class PobStages
{
    const string Mark = "levelingStages";

    /// <summary><see cref="Guardian"/>: no new stage, only the Animate Guardian's gear changed.</summary>
    public enum Outcome { Started, Appended, Unchanged, Guardian }

    /// <summary>A guide made of snapshots (the next one is appended to it rather than starting anew).</summary>
    public static bool IsChain(string? xml)
    {
        if (string.IsNullOrEmpty(xml)) return false;
        try { return XDocument.Parse(xml).Root?.Attribute(Mark) != null; }
        catch (System.Xml.XmlException) { return false; }
    }

    /// <summary>
    /// Adds the snapshot's current state to <paramref name="chainXml"/> as the last stage. Starts a new guide when there is
    /// none or it is of another class; leaves it as it is when nothing changed since the last stage.
    /// </summary>
    public static (string Xml, Outcome Outcome, string Title) Append(string? chainXml, string snapshotXml)
    {
        var snap = Load(snapshotXml);
        var piece = Current(snap);

        XDocument? chain = null;
        if (IsChain(chainXml))
        {
            chain = Load(chainXml!);
            var cls = (string?)chain.Root!.Element("Build")?.Attribute("className");
            if (cls != (string?)snap.Root!.Element("Build")?.Attribute("className")) chain = null;
        }

        if (chain == null)
        {
            var doc = new XDocument(new XElement(snap.Root!));
            var root = doc.Root!;
            root.SetAttributeValue(Mark, "1");
            var title = Title(piece.Level, new HashSet<string>());
            root.Element("Tree")?.Remove();
            root.Element("Skills")?.Remove();
            root.Element("Items")?.Remove();
            root.Add(new XElement("Tree", new XAttribute("activeSpec", 1)));
            root.Add(new XElement("Skills", new XAttribute("activeSkillSet", 1)));
            root.Add(new XElement("Items", new XAttribute("activeItemSet", 1)));
            Add(root, piece, title);
            return (doc.ToString(SaveOptions.DisableFormatting), Outcome.Started, title);
        }

        var r = chain.Root!;
        var last = r.Element("Tree")?.Elements("Spec").LastOrDefault();
        var lastSkills = r.Element("Skills")?.Elements("SkillSet").LastOrDefault();
        if (last != null && Same(last, piece.Spec) && SameSkills(lastSkills, piece.Skills))
        {
            var lastTitle = (string?)last.Attribute("title") ?? "";
            if (!SetGuardian(r, piece)) return (chainXml!, Outcome.Unchanged, lastTitle);
            return (chain.ToString(SaveOptions.DisableFormatting), Outcome.Guardian, lastTitle);
        }

        var titles = r.Element("Tree")?.Elements("Spec").Select(s => (string?)s.Attribute("title") ?? "").ToHashSet() ?? [];
        var newTitle = Title(piece.Level, titles);
        Add(r, piece, newTitle);
        // the build's own level and the open sets follow the newest stage
        r.Element("Build")?.SetAttributeValue("level", piece.Level);
        var n = r.Element("Tree")!.Elements("Spec").Count();
        r.Element("Tree")!.SetAttributeValue("activeSpec", n);
        r.Element("Skills")!.SetAttributeValue("activeSkillSet", r.Element("Skills")!.Elements("SkillSet").Last().Attribute("id")!.Value);
        return (chain.ToString(SaveOptions.DisableFormatting), Outcome.Appended, newTitle);
    }

    /// <summary>A snapshot's open state; <see cref="Guardian"/> is the item set its Animate Guardian wears, with its items.</summary>
    sealed record Piece(int Level, XElement Spec, List<XElement> Skills, XElement? ItemSet, List<XElement> Items)
    {
        public (XElement Set, List<XElement> Items)? Guardian { get; init; }
    }

    /// <summary>The title PoB's import gives the set the Animate Guardian is dressed from; the chain keeps one such set.</summary>
    public const string GuardianTitle = "Animate Guardian";

    static bool IsGuardianGem(XElement gem) =>
        ((string?)gem.Attribute("nameSpec"))?.StartsWith("Animate Guardian", StringComparison.Ordinal) == true;

    static XDocument Load(string xml)
    {
        try
        {
            var doc = XDocument.Parse(xml);
            if (doc.Root == null) throw new PobFormatException(Loc.T("Пустой билд"));
            return doc;
        }
        catch (System.Xml.XmlException) { throw new PobFormatException(Loc.T("Билд не читается (битый XML)")); }
    }

    /// <summary>What PoB has open: the active tree, gem set and item set, with the items that set uses.</summary>
    static Piece Current(XDocument doc)
    {
        var root = doc.Root!;
        var level = int.TryParse((string?)root.Element("Build")?.Attribute("level"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var l) ? l : 1;

        var tree = root.Element("Tree");
        var specs = tree?.Elements("Spec").ToList() ?? [];
        if (specs.Count == 0) throw new PobFormatException(Loc.T("В билде нет дерева"));
        var si = int.TryParse((string?)tree!.Attribute("activeSpec"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var a) ? a - 1 : specs.Count - 1;
        var spec = new XElement(specs[Math.Clamp(si, 0, specs.Count - 1)]);

        var skillsEl = root.Element("Skills");
        List<XElement> skills;
        var sets = skillsEl?.Elements("SkillSet").ToList() ?? [];
        if (sets.Count == 0) skills = skillsEl?.Elements("Skill").Select(s => new XElement(s)).ToList() ?? [];
        else
        {
            var id = (string?)skillsEl!.Attribute("activeSkillSet");
            var set = sets.FirstOrDefault(s => (string?)s.Attribute("id") == id) ?? sets[^1];
            skills = set.Elements("Skill").Select(s => new XElement(s)).ToList();
        }

        var itemsEl = root.Element("Items");
        var itemSets = itemsEl?.Elements("ItemSet").ToList() ?? [];
        XElement? itemSet = null;
        var items = new List<XElement>();
        if (itemSets.Count > 0)
        {
            var id = (string?)itemsEl!.Attribute("activeItemSet");
            itemSet = new XElement(itemSets.FirstOrDefault(s => (string?)s.Attribute("id") == id) ?? itemSets[^1]);
            var used = itemSet.Elements("Slot").Select(s => (string?)s.Attribute("itemId"))
                .Concat(spec.Descendants("Socket").Select(s => (string?)s.Attribute("itemId")))
                .Where(x => !string.IsNullOrEmpty(x) && x != "0").ToHashSet();
            items = itemsEl.Elements("Item").Where(i => used.Contains((string?)i.Attribute("id"))).Select(i => new XElement(i)).ToList();
        }

        // the Animate Guardian's gear is a set of its own, named on the gem (else by the title PoB's import gives it)
        (XElement, List<XElement>)? guardian = null;
        var gem = skills.SelectMany(x => x.Elements("Gem")).FirstOrDefault(IsGuardianGem);
        if (gem != null && itemSets.Count > 0)
        {
            var wanted = (string?)gem.Attribute("skillMinionItemSet");
            var g = itemSets.FirstOrDefault(s => wanted != null && (string?)s.Attribute("id") == wanted && (string?)s.Attribute("id") != (string?)itemSet?.Attribute("id"))
                    ?? itemSets.FirstOrDefault(s => (string?)s.Attribute("title") == GuardianTitle);
            if (g != null)
            {
                var ids = g.Elements("Slot").Select(s => (string?)s.Attribute("itemId")).Where(x => !string.IsNullOrEmpty(x) && x != "0").ToHashSet();
                guardian = (new XElement(g), itemsEl!.Elements("Item").Where(i => ids.Contains((string?)i.Attribute("id"))).Select(i => new XElement(i)).ToList());
            }
        }
        return new Piece(level, spec, skills, itemSet, items) { Guardian = guardian };
    }

    /// <summary>Appends one stage: its tree, its gem set and its item set, all under one title, item ids moved past the existing ones.</summary>
    static void Add(XElement root, Piece p, string title)
    {
        var tree = root.Element("Tree")!;
        var skills = root.Element("Skills")!;
        var items = root.Element("Items")!;

        var offset = items.Elements("Item").Select(i => int.TryParse((string?)i.Attribute("id"), out var v) ? v : 0).DefaultIfEmpty(0).Max();
        string Move(string? id) => int.TryParse(id, out var v) && v > 0 ? (v + offset).ToString(CultureInfo.InvariantCulture) : id ?? "0";

        var spec = new XElement(p.Spec);
        spec.SetAttributeValue("title", title);
        foreach (var s in spec.Descendants("Socket")) s.SetAttributeValue("itemId", Move((string?)s.Attribute("itemId")));
        tree.Add(spec);

        var n = NextId(skills.Elements("SkillSet"));
        skills.Add(new XElement("SkillSet", new XAttribute("id", n), new XAttribute("title", title), p.Skills.Select(s => new XElement(s))));

        foreach (var i in p.Items)
        {
            var e = new XElement(i);
            e.SetAttributeValue("id", Move((string?)i.Attribute("id")));
            // items go before the sets, as PoB writes them
            var firstSet = items.Elements("ItemSet").FirstOrDefault();
            if (firstSet != null) firstSet.AddBeforeSelf(e); else items.Add(e);
        }
        var set = p.ItemSet != null ? new XElement(p.ItemSet) : new XElement("ItemSet");
        var setId = NextId(items.Elements("ItemSet"));
        set.SetAttributeValue("id", setId);
        set.SetAttributeValue("title", title);
        foreach (var s in set.Elements("Slot")) s.SetAttributeValue("itemId", Move((string?)s.Attribute("itemId")));
        items.Add(set);
        // the open sets follow the newest stage
        items.SetAttributeValue("activeItemSet", setId);
        SetGuardian(root, p);
    }

    /// <summary>
    /// The guide made of snapshots without its stage <paramref name="index"/>: its tree, gem set and item set, and the items
    /// no other stage wears. Null when it is not such a guide, or the stage is its only one.
    /// </summary>
    public static string? Remove(string chainXml, int index)
    {
        if (!IsChain(chainXml)) return null;
        var r = Load(chainXml).Root!;
        var tree = r.Element("Tree");
        var specs = tree?.Elements("Spec").ToList() ?? [];
        if (specs.Count < 2 || index < 0 || index >= specs.Count) return null;
        var title = (string?)specs[index].Attribute("title");
        specs[index].Remove();
        tree!.SetAttributeValue("activeSpec", specs.Count - 1);

        if (r.Element("Skills") is { } skills)
        {
            skills.Elements("SkillSet").ElementAtOrDefault(index)?.Remove();
            if (skills.Elements("SkillSet").LastOrDefault()?.Attribute("id")?.Value is { } last) skills.SetAttributeValue("activeSkillSet", last);
        }

        if (r.Element("Items") is { } items)
        {
            // a stage's item set carries its title (the guardian's set is no stage's)
            var stageSets = items.Elements("ItemSet").Where(s => (string?)s.Attribute("title") != GuardianTitle).ToList();
            var gone = stageSets.FirstOrDefault(s => (string?)s.Attribute("title") == title) ?? stageSets.ElementAtOrDefault(index);
            gone?.Remove();
            var used = items.Elements("ItemSet").SelectMany(s => s.Elements("Slot")).Select(s => (string?)s.Attribute("itemId"))
                .Concat(tree.Descendants("Socket").Select(s => (string?)s.Attribute("itemId")))
                .Where(x => !string.IsNullOrEmpty(x) && x != "0").ToHashSet();
            foreach (var i in items.Elements("Item").Where(i => !used.Contains((string?)i.Attribute("id"))).ToList()) i.Remove();
            if (items.Elements("ItemSet").LastOrDefault(s => (string?)s.Attribute("title") != GuardianTitle)?.Attribute("id")?.Value is { } lastSet)
                items.SetAttributeValue("activeItemSet", lastSet);
        }

        // the build's own level follows the newest stage, as on append
        if (int.TryParse(((string?)tree.Elements("Spec").Last().Attribute("title"))?.Split(' ', '(').Skip(1).FirstOrDefault()?.Trim(),
                NumberStyles.Integer, CultureInfo.InvariantCulture, out var level))
            r.Element("Build")?.SetAttributeValue("level", level);
        return r.Document!.ToString(SaveOptions.DisableFormatting);
    }

    static int NextId(IEnumerable<XElement> elements) =>
        elements.Select(e => int.TryParse((string?)e.Attribute("id"), out var v) ? v : 0).DefaultIfEmpty(0).Max() + 1;

    /// <summary>
    /// The chain's Animate Guardian set made the snapshot's (its items copied in under new ids), and every Animate
    /// Guardian gem of every stage dressed from it. False when the snapshot has no such set or it is the same already.
    /// </summary>
    static bool SetGuardian(XElement root, Piece p)
    {
        if (p.Guardian is not { } guardian) return false;
        var (set, guardianItems) = guardian;
        var items = root.Element("Items")!;
        var old = items.Elements("ItemSet").FirstOrDefault(s => (string?)s.Attribute("title") == GuardianTitle);
        if (old != null && SameGear(old, items.Elements("Item"), set, guardianItems)) return false;

        string? id = null;
        if (old != null)
        {
            id = (string?)old.Attribute("id");
            // its items are its own: no stage wears them
            var oldIds = old.Elements("Slot").Select(s => (string?)s.Attribute("itemId")).ToHashSet();
            foreach (var i in items.Elements("Item").Where(i => oldIds.Contains((string?)i.Attribute("id"))).ToList()) i.Remove();
            old.Remove();
        }
        id ??= NextId(items.Elements("ItemSet")).ToString(CultureInfo.InvariantCulture);

        var next = NextId(items.Elements("Item"));
        var moved = new Dictionary<string, string>();
        foreach (var i in guardianItems)
        {
            var e = new XElement(i);
            var newId = (next++).ToString(CultureInfo.InvariantCulture);
            moved[(string?)i.Attribute("id") ?? ""] = newId;
            e.SetAttributeValue("id", newId);
            var firstSet = items.Elements("ItemSet").FirstOrDefault();
            if (firstSet != null) firstSet.AddBeforeSelf(e); else items.Add(e);
        }
        var copy = new XElement(set);
        copy.SetAttributeValue("id", id);
        copy.SetAttributeValue("title", GuardianTitle);
        foreach (var s in copy.Elements("Slot"))
            s.SetAttributeValue("itemId", moved.GetValueOrDefault((string?)s.Attribute("itemId") ?? "", "0"));
        items.Add(copy);

        foreach (var gem in root.Element("Skills")!.Descendants("Gem").Where(IsGuardianGem))
        {
            gem.SetAttributeValue("skillMinionItemSet", id);
            gem.SetAttributeValue("skillMinionItemSetCalcs", id);
        }
        return true;
    }

    /// <summary>The same items in the same slots: the items' own texts compared, ids aside.</summary>
    static bool SameGear(XElement a, IEnumerable<XElement> aItems, XElement b, IEnumerable<XElement> bItems)
    {
        static Dictionary<string, string> Worn(XElement set, IEnumerable<XElement> items)
        {
            var byId = items.GroupBy(i => (string?)i.Attribute("id") ?? "")
                .ToDictionary(g => g.Key, g => string.Concat(g.First().Nodes().OfType<XText>().Select(t => t.Value)).Replace("\r", "").Trim());
            return set.Elements("Slot").Where(s => (string?)s.Attribute("itemId") is { } x && x != "0")
                .GroupBy(s => (string?)s.Attribute("name") ?? "")
                .ToDictionary(g => g.Key, g => byId.GetValueOrDefault((string?)g.First().Attribute("itemId") ?? "", ""));
        }
        var x = Worn(a, aItems);
        var y = Worn(b, bItems);
        return x.Count == y.Count && x.All(kv => y.TryGetValue(kv.Key, out var v) && v == kv.Value);
    }

    static string Title(int level, ISet<string> taken)
    {
        var t = Loc.T($"Ур. {level}");
        if (!taken.Contains(t)) return t;
        for (var k = 2; ; k++)
            if (!taken.Contains($"{t} ({k})")) return $"{t} ({k})";
    }

    static bool Same(XElement a, XElement b) =>
        Nodes(a).SetEquals(Nodes(b)) && (string?)a.Attribute("masteryEffects") == (string?)b.Attribute("masteryEffects");

    static HashSet<string> Nodes(XElement spec) =>
        ((string?)spec.Attribute("nodes") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet();

    static bool SameSkills(XElement? set, List<XElement> skills)
    {
        static string Gems(IEnumerable<XElement> s) => string.Join("|", s.SelectMany(x => x.Elements("Gem"))
            .Select(g => $"{(string?)g.Attribute("nameSpec")}:{(string?)g.Attribute("level")}:{(string?)g.Attribute("enabled")}"));
        return set != null && Gems(set.Elements("Skill")) == Gems(skills);
    }
}
