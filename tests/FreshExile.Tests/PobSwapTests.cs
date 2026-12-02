using FreshExile.Core;
using Xunit;

namespace FreshExile.Tests;

public class PobSwapTests
{
    [Fact]
    public void Each_item_gets_its_gain_over_the_build_and_one_without_a_place_gets_none()
    {
        var swap = PobSwap.Parse("base\t6e+06\t150000|Gloves\t6.9e+06\t174000|-|Jewel 49080\t6.18e+06\t147000", 3)!;

        Assert.Equal(6e6, swap.Dps);
        Assert.Equal("Gloves", swap.Items[0]!.Slot);
        Assert.Equal(0.15, swap.Items[0]!.Dps, 6);
        Assert.Equal(0.16, swap.Items[0]!.Ehp, 6);
        Assert.Null(swap.Items[1]);
        Assert.Equal("DPS +15% · EHP +16%", PobSwap.Label(swap.Items[0]!));
        Assert.Equal("DPS +3% · EHP −2%", PobSwap.Label(swap.Items[2]!));
    }

    [Fact]
    public void An_answer_for_another_count_of_items_is_not_taken()
    {
        Assert.Null(PobSwap.Parse("base\t1\t1|Gloves\t2\t2", 2));
        Assert.Null(PobSwap.Parse("error PoB did not load the build", 0));
    }

    [Fact]
    public void A_change_under_half_a_percent_says_nothing()
    {
        var g = new SwapGain("Ring 1", 0.004, -0.001);
        Assert.True(g.IsNoise);
        Assert.Equal("±0", PobSwap.Label(g));
        Assert.Equal("DPS +0.6%", PobSwap.Label(g with { Dps = 0.006 }));
    }

    [Theory]
    [InlineData("Gloves", true)]
    [InlineData("Rings", true)]
    [InlineData("Jewels", true)]
    [InlineData("Utility Flasks", true)]
    [InlineData("Two Hand Maces", true)]
    [InlineData("Maps", false)]
    [InlineData("Stackable Currency", false)]
    [InlineData("Skill Gems", false)]
    public void Only_what_PoB_can_wear_is_asked_about(string itemClass, bool fits) =>
        Assert.Equal(fits, PobSwap.Fits(new GameItem { ItemClass = itemClass }));
}
