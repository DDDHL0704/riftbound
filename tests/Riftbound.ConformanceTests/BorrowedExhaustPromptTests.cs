using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class BorrowedExhaustPromptTests
{
    [Fact]
    public async Task MutationGardenSkillHasNoGlassesOriginOnEitherTheCopyOrItsBorrower()
    {
        var state = Put(Create("UNL-213/219"), "HOST", "OGN·001/298", "P1", "BATTLEFIELD", "BF");
        state = Put(state, "HEIMER", "OGN·111/298", "P1", "BASE");
        var game = new Driver(Put(state, "GLASSES", "VEN·137", "P1", "BASE"));
        await game.Act("P1", new AssembleEquipmentCommand("GLASSES", "HOST", ["ASSEMBLE_YELLOW"]));
        await game.Top();
        await game.Act("P1", new PayCostCommand(game.State.PendingRuleChoice!.Request.Id, "RULE_REPLACEMENT", ["COPY:ALLY"]));
        Assert.Equal("OGN·219/298", game.State.CardObjects["HOST"].CardNo);

        var rows = CommonCostTests.Requirements(game)
            .Where(r => ((string)r["abilityLabel"]!).Contains("获得 1 经验", StringComparison.Ordinal)).ToArray();
        foreach (var source in new[] { "HOST", "HEIMER" })
        {
            var row = Assert.Single(rows, r => Equals(r["sourceObjectId"], source));
            Assert.False(row.ContainsKey("copyEquipmentObjectId"));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BorrowedSkillsPreferTheSongThatCopiedHeimerdingersAbility(bool donorHasSong)
    {
        var state = Put(Create(), "HEIMER", "OGN·111/298", "P1", "BATTLEFIELD", "BF");
        state = Put(state, "DONOR", donorHasSong ? "OGN·068/298" : "UNL-045/219", "P1", "BASE");
        if (donorHasSong) state = Put(state, "MECH", "OGN·088/298", "P2", "BATTLEFIELD", "OTHER");
        string[] songs = donorHasSong ? ["SONG-A", "SONG-B", "DONOR-SONG"] : ["SONG-A", "SONG-B"];
        foreach (var id in songs) state = Put(state, id, "SFD·059/221", "P1", "BASE");
        var game = new Driver(state);
        foreach (var id in songs)
        {
            await game.Act("P1", new AssembleEquipmentCommand(id, id == "DONOR-SONG" ? "DONOR" : "HEIMER", ["ASSEMBLE_GREEN"]));
            await game.Top();
        }

        var rows = CommonCostTests.Requirements(game).Where(r => Equals(r["sourceObjectId"], "HEIMER")).ToArray();
        string?[] expected = donorHasSong
            ? [null, "DONOR-SONG", "SONG-A", "SONG-A", "SONG-B", "SONG-B"]
            : [null, "SONG-A", "SONG-B"];
        Assert.Equal(expected, rows.Select(r => (string?)r.GetValueOrDefault("copyEquipmentObjectId")).Order(StringComparer.Ordinal));
        Assert.Equal(expected.Length, rows.Select(r => r["abilityId"]).Distinct().Count());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SignpostOffersOnlyCostsThatCanPayForTheChosenMove(bool secondPayer)
    {
        const string prefix = CoreRuleEngine.ExhaustFriendlyUnitOptionalCostPrefix;
        var state = Put(Create(), "HOST", "OGN·111/298", "P1", "BATTLEFIELD", "BF");
        state = Put(state, "SIGN", "UNL-045/219", "P1", "BASE");
        if (secondPayer) state = Put(state, "GUARD", "OGN·219/298", "P1", "BATTLEFIELD", "BF");
        var game = new Driver(state);
        var row = Assert.Single(CommonCostTests.Requirements(game), r => Equals(r["sourceObjectId"], "HOST"));
        var targets = CommonCostTests.Targets(row);
        var pairs = Assert.IsAssignableFrom<IReadOnlyDictionary<string, string[]>>(row["additionalCostChoiceIdsByTargetObjectId"]);
        Assert.Equal(targets.Select(t => t.Id).Order(), pairs.Keys.Order());
        if (secondPayer)
        {
            Assert.Equal([prefix + "GUARD"], pairs["ALLY"]);
            Assert.Equal([prefix + "ALLY"], pairs["GUARD"]);
            Assert.Equal([prefix + "ALLY", prefix + "GUARD"], pairs["HOST"]);
        }
        else
        {
            Assert.Equal("HOST", Assert.Single(targets).Id);
            Assert.Equal([prefix + "ALLY"], pairs["HOST"]);
        }

        var target = Assert.Single(targets, t => t.Id == (secondPayer ? "ALLY" : "HOST")).Id;
        var cost = Assert.Single(pairs[target]);
        await game.Act("P1", new ActivateAbilityCommand("HOST", (string)row["abilityId"]!, [target], [cost]));
        await game.ColdCheckpoint();
        await game.Top();
        var payer = cost[prefix.Length..];
        Assert.True(game.State.CardObjects[payer].IsExhausted);
        Assert.Equal(game.State.ObjectLocations[payer], game.State.ObjectLocations[target]);
        await game.Replay();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("SONG-A")]
    [InlineData("SONG-B")]
    public async Task EachCaitlynSkillIdentifiesItsOwnSongAndStillUsesItsAbilityId(string? equipment)
    {
        var state = Put(Create(), "HOST", "OGN·068/298", "P1", "BATTLEFIELD", "BF");
        state = Put(state, "MECH", "OGN·088/298", "P2", "BATTLEFIELD", "OTHER");
        state = Put(state, "SONG-A", "SFD·059/221", "P1", "BASE");
        var game = new Driver(Put(state, "SONG-B", "SFD·059/221", "P1", "BASE"));
        foreach (var id in new[] { "SONG-A", "SONG-B" })
        {
            await game.Act("P1", new AssembleEquipmentCommand(id, "HOST", ["ASSEMBLE_GREEN"]));
            await game.Top();
        }

        var rows = CommonCostTests.Requirements(game).Where(r => Equals(r["sourceObjectId"], "HOST")).ToArray();
        Assert.Equal(3, rows.Length);
        Assert.Equal(3, rows.Select(r => r["abilityId"]).Distinct().Count());
        var row = Assert.Single(rows, r => Equals(r.GetValueOrDefault("copyEquipmentObjectId"), equipment));
        Assert.False(row.ContainsKey("abilityInstanceId"));
        var target = Assert.Single(CommonCostTests.Targets(row)).Id;
        await game.Act("P1", new ActivateAbilityCommand("HOST", (string)row["abilityId"]!, [target]));
        await game.ColdCheckpoint();
        var skill = Assert.Single(game.State.StackItems).BorrowedExhaust!;
        Assert.Equal(equipment, skill.Donor.Origin?.Equipment.ObjectId);
        await game.Top();
        // 凯特琳战力为 3，目标所在的虚空之门（OGN·296）使这次技能伤害再加 1。
        Assert.Equal(4, game.State.CardObjects["MECH"].Damage);
        await game.Replay();
    }
}
