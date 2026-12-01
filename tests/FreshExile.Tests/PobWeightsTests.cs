using System.Xml.Linq;
using Xunit;
using FreshExile.Core;

namespace FreshExile.Tests;

public class PobWeightsTests
{
    // a guide: two trees, a gem set and an item set per stage, saved in PoB on the last ones
    const string Guide = """
        <PathOfBuilding>
          <Build level="90" className="Templar" ascendClassName="Guardian"/>
          <Tree activeSpec="2">
            <Spec title="Act 5" nodes="1,2" treeVersion="3_26"/>
            <Spec title="Maps" nodes="1,2,3" treeVersion="3_26"/>
          </Tree>
          <Skills activeSkillSet="7">
            <SkillSet id="3" title="Act 5"><Skill label=""><Gem nameSpec="Smite" skillId="Smite" level="1" enabled="true"/></Skill></SkillSet>
            <SkillSet id="7" title="Maps"><Skill label=""><Gem nameSpec="Absolution" skillId="Absolution" level="1" enabled="true"/></Skill></SkillSet>
          </Skills>
          <Items activeItemSet="9">
            <Item id="1">Rarity: RARE
        Doom Hat
        Iron Hat</Item>
            <ItemSet id="4" title="Act 5"><Slot name="Helmet" itemId="1"/></ItemSet>
            <ItemSet id="9" title="Maps"><Slot name="Helmet" itemId="1"/></ItemSet>
          </Items>
        </PathOfBuilding>
        """;

    [Fact]
    public void The_stage_s_tree_gems_and_gear_are_made_active_for_PoB()
    {
        var build = BuildParser.Parse(Guide);
        var xml = XDocument.Parse(PobWeights.ForStage(Guide, build, build.Stages[0])).Root!;

        Assert.Equal("1", (string?)xml.Element("Tree")!.Attribute("activeSpec"));
        Assert.Equal("3", (string?)xml.Element("Skills")!.Attribute("activeSkillSet"));
        Assert.Equal("4", (string?)xml.Element("Items")!.Attribute("activeItemSet"));

        xml = XDocument.Parse(PobWeights.ForStage(Guide, build, build.Stages[1])).Root!;
        Assert.Equal("2", (string?)xml.Element("Tree")!.Attribute("activeSpec"));
        Assert.Equal("7", (string?)xml.Element("Skills")!.Attribute("activeSkillSet"));
        Assert.Equal("9", (string?)xml.Element("Items")!.Attribute("activeItemSet"));
    }

    [Fact]
    public void A_tree_without_its_own_gem_set_keeps_the_previous_one()
    {
        var xml = Guide.Replace("""<Spec title="Maps" nodes="1,2,3" treeVersion="3_26"/>""",
            """<Spec title="Act 8" nodes="1,2,3" treeVersion="3_26"/><Spec title="Maps" nodes="1,2,3,4" treeVersion="3_26"/>""");
        var build = BuildParser.Parse(xml);
        Assert.Equal([0, 0, 1], build.Stages.Select(s => s.SkillSetIndex ?? -1));
        Assert.Equal([0, 1, 2], build.Stages.Select(s => s.Tree!.Index));
    }

    [Fact]
    public void The_answer_gives_each_item_its_share_of_the_build()
    {
        var w = PobWeights.Parse("base\t1000\t200|Weapon 1\t0\t0\t150|Ring 2\t0\t430\t200|Flask 1\t0\t1000\t200|Belt\t0\t1100\t190|Jewel 26725\t26725\t980\t200")!;

        Assert.Equal(1000, w.Dps);
        var weapon = w.For("Weapon 1", null)!;
        Assert.Equal(1, weapon.Dps, 3);        // nothing left without it
        Assert.Equal(0.25, weapon.Ehp, 3);
        Assert.Equal(0.57, w.For("Ring 2", null)!.Dps, 3);
        Assert.True(w.For("Flask 1", null)!.IsNoise);
        Assert.Equal(-0.1, w.For("Belt", null)!.Dps, 3);   // the build hits harder without it
        Assert.Equal(0.02, w.For("Jewel", 26725)!.Dps, 3);  // a jewel by its socket
        Assert.Null(w.For("Gloves", null));
    }

    [Fact]
    public void A_broken_answer_is_no_weights()
    {
        Assert.Null(PobWeights.Parse(""));
        Assert.Null(PobWeights.Parse("Weapon 1\t0\t1\t2"));
        Assert.Empty(PobWeights.Parse("base\t1000\t200|garbage")!.Items);
    }

    [Theory]
    [InlineData(0.57, 0.04, "DPS 57% · EHP 4%")]
    [InlineData(1, 0, "DPS 100%")]
    [InlineData(0, 0.123, "EHP 12%")]
    [InlineData(0.003, 0.4, "EHP 40%")]
    [InlineData(-0.1, 0.05, "DPS −10% · EHP 5%")]
    [InlineData(0.012, 0, "DPS 1.2%")]
    public void The_label_names_what_the_item_carries(double dps, double ehp, string label) =>
        Assert.Equal(label, PobWeights.Label(new ItemWeight("Ring 1", 0, dps, ehp)));
}
