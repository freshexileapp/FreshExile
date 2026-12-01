using System.Globalization;
using FreshExile.Core;
using Xunit;
using Xunit.Abstractions;

namespace FreshExile.Tests;

/// <summary>Item tooltips the game does not copy (a heist Curio Display), read off the screen.</summary>
public class TooltipTextTests(ITestOutputHelper output)
{
    static readonly string Dir = Path.Combine(AppContext.BaseDirectory, "TestData", "tooltip");

    static List<OcrLine> Ocr(string file) => File.ReadAllLines(Path.Combine(Dir, file))
        .Select(l => l.Split('\t'))
        .Select(p => new OcrLine(p[4], double.Parse(p[0], CultureInfo.InvariantCulture), double.Parse(p[1], CultureInfo.InvariantCulture),
            double.Parse(p[2], CultureInfo.InvariantCulture), double.Parse(p[3], CultureInfo.InvariantCulture)))
        .ToList();

    string Read(string name, Func<string, string?>? cased = null)
    {
        TooltipText.Trace = output.WriteLine;
        var text = TooltipText.Build(MercRecognizerTests.Load(Path.Combine(Dir, name + ".png")), Ocr(name + "-ocr.tsv"), cased);
        output.WriteLine(text);
        return text!;
    }

    [Fact]
    public void A_rare_weapon_reads_as_the_games_copy()
    {
        var item = GameItem.Parse(Read("apex-cleaver"))!;
        Assert.Equal(ItemRarity.Rare, item.Rarity);
        Assert.Equal("Two Hand Axes", item.ItemClass);
        Assert.Equal("Apex Cleaver", item.BaseType);
        Assert.Equal(70, item.RequiredLevel);
        Assert.Equal(0, item.ItemLevel);
        Assert.False(item.Corrupted);
        // the line in a section of its own over the explicits is the implicit
        Assert.Equal([ModKind.Implicit, ModKind.Explicit, ModKind.Explicit, ModKind.Explicit, ModKind.Explicit], item.Mods.Select(m => m.Kind));
        Assert.Equal("Adds 58 To 115 Cold Damage", item.Mods[1].Text);
    }

    [Fact]
    public void A_heist_trinket_half_under_a_life_bar_still_reads()
    {
        // the name is mostly under the boss's life bar, "Corrupted" under a monster's ("CORRUPltu")
        var item = GameItem.Parse(Read("thiefs-trinket"))!;
        Assert.Equal(ItemRarity.Rare, item.Rarity);
        Assert.Equal("Thief's Trinket", item.BaseType);
        Assert.True(item.Corrupted);
        Assert.Equal(3, item.Mods.Count);
        Assert.All(item.Mods, m => Assert.Equal(ModKind.Explicit, m.Kind));
    }

    [Fact]
    public void The_sites_letter_case_comes_back_with_the_numbers_kept()
    {
        var trade = TradeLink.FromData("Covens", """
            {"result":[{"id":"explicit","entries":[{"id":"explicit.stat_1","text":"Adds # to # Cold Damage"}]}]}
            """);
        Assert.Equal("Adds 58 to 115 Cold Damage", trade.Cased("ADDS 58 TO 115 COLD DAMAGE"));
        Assert.Null(trade.Cased("SOMETHING ELSE"));
        var item = GameItem.Parse(Read("apex-cleaver", trade.Cased))!;
        Assert.Equal("Adds 58 to 115 Cold Damage", item.Mods[1].Text);
    }

    [Fact]
    public void With_alt_held_the_affix_headers_tell_the_implicit_and_the_ranges_go()
    {
        // drawn from the OCR lines of a real capture: boxes in the lines' colours (the letters are not needed)
        var item = GameItem.Parse(Read("apex-cleaver-alt"))!;
        Assert.Equal("Apex Cleaver", item.BaseType);
        Assert.Equal("Chimeric Etcher", item.Name);
        Assert.Equal(85, item.ItemLevel);
        Assert.Equal(70, item.RequiredLevel);
        Assert.Equal([ModKind.Implicit, ModKind.Explicit, ModKind.Explicit, ModKind.Explicit, ModKind.Explicit], item.Mods.Select(m => m.Kind));
        Assert.Equal("Adds 58 To 115 Cold Damage", item.Mods[1].Text);
        Assert.Equal("+532 To Accuracy Rati Ng", item.Mods[4].Text);
        // the ground label and the game's own interface beside the tooltip are not its lines
        Assert.DoesNotContain(item.Mods, m => m.Text.Contains("Rage") || m.Text.Contains("Alchemy"));
        // a life bar over "Chance" and its value in blue: still not a mod
        Assert.DoesNotContain(item.Mods, m => m.Text.Contains("6.45"));
    }

    [Fact]
    public void With_alt_held_a_heist_trinket_keeps_every_mod_explicit()
    {
        var item = GameItem.Parse(Read("thiefs-trinket-alt"))!;
        Assert.Equal("Dire Desire", item.Name);
        Assert.Equal("Thief's Trinket", item.BaseType);
        Assert.Equal(86, item.ItemLevel);
        Assert.Equal(56, item.RequiredLevel);
        Assert.True(item.Corrupted);
        Assert.Equal(3, item.Mods.Count);
        Assert.All(item.Mods, m => Assert.Equal(ModKind.Explicit, m.Kind));
        Assert.StartsWith("27% Chance", item.Mods[0].Text);
    }

    [Fact]
    public void A_line_misread_by_a_word_still_finds_its_stat()
    {
        var trade = TradeLink.FromData("Covens", """
            {"result":[{"id":"explicit","entries":[
              {"id":"explicit.a","text":"#% chance to receive additional Blight items when opening a Reward Chest in a Heist"},
              {"id":"explicit.b","text":"+# to Accuracy Rating"},
              {"id":"explicit.c","text":"+# to Armour"},
              {"id":"explicit.d","text":"Socketed Gems are Supported by Level # Arrow Nova Support"}]}]}
            """);
        Assert.Equal("2% chance to receive additional Blight items when opening a Reward Chest in a Heist",
            trade.Cased("2% CHANCE TO RECEIVE ADDITIONAL BLIGHT ITEMS WHEN OV A REWARD CHEST IN A HEIST"));
        Assert.Equal("+532 to Accuracy Rating", trade.Cased("+532 TO ACCURACY RATI NG"));
        // a gem's icon read as "•O" in the middle of the line, Alt's "— UNSCALABLE VALUE" beside it
        var item = GameItem.Parse(Read("quill-rain-alt", trade.Cased))!;
        Assert.Equal(ItemRarity.Unique, item.Rarity);
        Assert.Equal("Short Bow", item.BaseType);
        Assert.Contains(item.Mods, m => m.Text == "Socketed Gems are Supported by Level 1 Arrow Nova Support");
        // too far from anything: not taken for another stat
        Assert.Null(trade.Cased("+50 TO MAXIMUM LIFE"));
    }

    [Fact]
    public void At_a_certain_chance_the_game_drops_it_and_the_site_still_lists_it()
    {
        var trade = TradeLink.FromData("Covens", """
            {"result":[{"id":"implicit","entries":[
              {"id":"implicit.stat_1907260000","text":"Hits with this Weapon have #% chance to ignore Enemy Physical Damage Reduction"}]}]}
            """);
        Assert.Equal("implicit.stat_1907260000", trade.StatId("implicit", "Hits with this Weapon ignore Enemy Physical Damage Reduction", true));
    }
}
