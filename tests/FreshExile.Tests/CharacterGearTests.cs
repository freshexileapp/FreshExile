using System.Text.Json;
using FreshExile.Core;
using Xunit;

namespace FreshExile.Tests;

public class CharacterGearTests
{
    // a profile's "get-items" answer, made up: a rare staff, a unique ring, a flask, and the swap weapon left out
    const string Profile = """
        {"items":[
          {"inventoryId":"Weapon","frameType":2,"name":"Gloom Roar","typeLine":"Judgement Staff","ilvl":85,
           "properties":[{"name":"Warstaff","values":[]},{"name":"Quality","values":[["+20%",1]]}],
           "sockets":[{"group":0,"sColour":"R"},{"group":0,"sColour":"G"},{"group":1,"sColour":"B"}],
           "implicitMods":["+25% Chance to Block Attack Damage"],
           "explicitMods":["26% increased Attack Speed","10% chance to [Freeze|Freeze], [Shock] and [Ignite]"],
           "craftedMods":["+23 to Strength and Intelligence"],"fractured":true,"searing":true},
          {"inventoryId":"Ring2","frameType":3,"name":"The Taming","typeLine":"Prismatic Ring","icon":"https://web.poecdn.com/x.png",
           "implicitMods":["+10% to all Elemental Resistances"],"explicitMods":["+29% to all Elemental Resistances"]},
          {"inventoryId":"Flask","x":2,"frameType":1,"typeLine":"Bottomless Quicksilver Flask of the Hare",
           "enchantMods":["Used when Charges reach full"],"explicitMods":["39% increased Charge Recovery"]},
          {"inventoryId":"Weapon2","frameType":2,"name":"Swap","typeLine":"Imperial Claw"}
        ]}
        """;

    [Fact]
    public void Worn_items_come_in_pob_slots_with_their_mods_as_pob_reads_them()
    {
        var gear = CharacterGear.Read(JsonDocument.Parse(Profile).RootElement);

        Assert.Equal(["Weapon 1", "Ring 2", "Flask 3"], gear.Select(g => g.Slot));
        var staff = gear[0];
        Assert.Equal("Gloom Roar", staff.Item.Name);
        Assert.Equal("Judgement Staff", staff.Item.BaseType);
        // the item class line is not a mod, the site's markup is gone, the crafted line is tagged
        Assert.DoesNotContain("Warstaff", staff.PobText);
        Assert.Contains("10% chance to Freeze, Shock and Ignite", staff.PobText);
        Assert.Contains("{crafted}+23 to Strength and Intelligence", staff.PobText);
        Assert.Contains("Sockets: R-G B", staff.PobText);
        Assert.Contains("Searing Exarch Item", staff.PobText);
        Assert.Contains("Implicits: 1", staff.PobText);

        Assert.Equal(ItemRarity.Unique, gear[1].Item.Rarity);
        Assert.Equal("https://web.poecdn.com/x.png", gear[1].IconUrl);
        Assert.Contains("{enchant}Used when Charges reach full", gear[2].PobText);
    }

    [Fact]
    public void The_gap_answer_gives_each_items_gain_over_the_characters_gear()
    {
        var gap = PobGap.Parse("goal\t9.7e6\t221000|me\t8e6\t200000|Weapon 1\tWeapon 1\t9.2e6\t200000|Ring 1\tRing 2\t8e6\t210000")!;

        Assert.Equal(9.7e6, gap.GoalDps);
        Assert.Equal(8e6, gap.Dps);
        var weapon = gap.Gain(gap.For("Weapon 1")!);
        Assert.Equal(0.15, weapon.Dps, 3);
        Assert.Equal(0, weapon.Ehp, 3);
        Assert.Equal("Ring 2", gap.For("Ring 1")!.Used);
        Assert.Equal(0.05, gap.Gain(gap.For("Ring 1")!).Ehp, 3);
        Assert.Null(PobGap.Parse("base\t1\t2"));
    }
}
