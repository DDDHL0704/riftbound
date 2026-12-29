using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

// CN 479.1.b / 479.3.c: 斯弗尔尚歌 gives its host a second copy of the host's own skill, so what that skill does for
// other units and for costs counts twice (479.4.a, 807.2).
public sealed class CopiedAuraTests
{
    private const string Mech = "SFD·075/221"; // 3 might, and +1 once its skill for using an equipment resolves

    private static async Task<Driver> Sung(string unit, Func<MatchState, MatchState>? change = null, string? field = null)
    {
        var state = Put(Put(Create("OGN·278/298"), "HOST", unit, "P1", field is null ? "BASE" : "BATTLEFIELD", field),
            "SONG", "SFD·059/221", "P1", "BASE");
        var game = new Driver(change?.Invoke(state) ?? state);
        await game.Act("P1", new AssembleEquipmentCommand("SONG", "HOST", ["ASSEMBLE_GREEN"]));
        await game.Top();
        Assert.Equal("HOST", game.State.CardObjects["SONG"].AttachedToObjectId);
        return game;
    }

    private static async Task<Driver> CopiedThenChanged(string unit, string spell, bool detach)
    {
        var game = await Sung(unit, state =>
        {
            state = RadUnitEffectTestFixture.Place(state, "ALLY", "P1", "BATTLEFIELD", "BF");
            state = RadUnitEffectTestFixture.Place(state, "ENEMY", "P2", "BATTLEFIELD", "OTHER");
            state = Put(state, "GLASSES", "VEN·137", "P1", "BASE");
            state = Put(state, "RECALL", "SFD·135/221", "P1", "HAND");
            state = Put(state, "READY", "UNL-009/219", "P1", "HAND");
            return Put(state, "SPELL", spell, "P1", "HAND");
        }, "BF");
        await game.Act("P1", new AssembleEquipmentCommand("GLASSES", "HOST", ["ASSEMBLE_YELLOW"]));
        await game.Top();
        await game.Act("P1", new PayCostCommand(game.State.PendingRuleChoice!.Request.Id, "RULE_REPLACEMENT", ["COPY:ALLY"]));
        Assert.Equal(unit, game.State.CardObjects["SONG"].AttachedRuleText!.CardNo);
        if (detach)
        {
            await game.Act("P1", new PlayCardCommand("RECALL", "SFD·135/221", ["SONG"]));
            await game.Top();
            Assert.Contains("SONG", game.State.PlayerZones["P1"].Hand);
        }
        Assert.Equal("OGN·219/298", game.State.CardObjects["HOST"].CardNo);
        return game;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MovementImmunityUsesTheChangedHostsMovesWhileTheGrantRemains(bool detach)
    {
        var game = await CopiedThenChanged("OGN·189/298", "OGS·003/024", detach);
        await game.Act("P1", new MoveUnitCommand("HOST", "BATTLEFIELD", "BASE", []));
        await game.Act("P1", new PlayCardCommand("READY", "UNL-009/219", ["HOST"]));
        await game.Top();
        await game.Act("P1", new MoveUnitCommand("HOST", "BASE", "BATTLEFIELD:BF", []));
        Assert.Equal(2, game.State.CardObjects["HOST"].MovementCountThisTurn);
        await game.Act("P1", new PlayCardCommand("SPELL", "OGS·003/024", ["HOST"]));
        await game.Top();
        Assert.Equal(detach ? 2 : 0, game.State.CardObjects["HOST"].Damage);
        await game.Replay();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LethalDamageUsesTheRemainingTextOfTheControllersUnit(bool detach)
    {
        var game = await CopiedThenChanged("UNL-118/219", "OGS·003/024", detach);
        await game.Act("P1", new PlayCardCommand("SPELL", "OGS·003/024", ["ENEMY"]));
        await game.Top();
        Assert.Equal(!detach, game.State.PlayerZones["P2"].Graveyard.Contains("ENEMY"));
        if (detach) Assert.True(game.State.CardObjects["ENEMY"].Damage > 0);
        await game.Replay();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EphemeralChecksTheTextStillGrantedHereAtTheNextBeginning(bool detach)
    {
        var game = await CopiedThenChanged("UNL-090/219", "OGN·069/298", detach);
        await game.Act("P1", new PlayCardCommand("SPELL", "OGN·069/298", ["ALLY"]));
        await game.Top();
        Assert.Contains(CardObjectTags.Ephemeral, game.State.CardObjects["ALLY"].Tags);
        await game.Act("P1", new EndTurnCommand());
        await game.Act("P2", new EndTurnCommand());
        Assert.Equal(detach, game.State.StackItems.Any(i => i.EphemeralStart is not null && i.SourceObjectId == "ALLY"));
        if (detach) await game.Top();
        Assert.Equal(detach, game.State.PlayerZones["P1"].Graveyard.Contains("ALLY"));
        await game.Replay();
    }

    private static int Might(Driver game, string id)
        => CurrentPowerTargetTests.Snapshot(game.State).GetProperty("players").GetProperty("P1")
            .GetProperty("objects").GetProperty(id).GetProperty("effectivePower").GetInt32();

    private static async Task Pays(Driver game, PlayCardCommand play, int mana)
    {
        Assert.Equal(mana, new CoreRuleEngine().PreviewPlayCard(game.State, "P1", PlayCostPreviewTests.Request(game.State, play)).Cost!.Mana);
        var before = game.State.RunePools["P1"].Mana;
        await game.PlayQuoted("P1", play);
        Assert.Equal(before - mana, game.State.RunePools["P1"].Mana);
        await game.Replay();
    }

    [Theory]
    [InlineData("OGN·055/298", false, 6, 4)]
    [InlineData("OGN·055/298", true, 2, 2)]
    [InlineData("UNL-154/219", true, 7, 5)]
    [InlineData("UNL-154/219", false, 3, 3)]
    public async Task EachBattleConditionUsesTheLiveFormationAndLosesOnlyTheDetachedText(
        string unit, bool together, int attached, int detached)
    {
        var game = await Sung(unit, s => RadUnitEffectTestFixture.Place(
            Put(s, "RECALL", "SFD·135/221", "P1", "HAND"), "ENEMY", "P2", "BATTLEFIELD", "OTHER"));
        await game.Act("P1", new MoveUnitCommand("HOST", "BASE", "BATTLEFIELD:OTHER", [],
            SourceObjectIds: together ? ["HOST", "ALLY"] : ["HOST"]));
        Check(attached);
        await game.PlayQuoted("P1", new("RECALL", "SFD·135/221", ["SONG"]));
        await game.Top();
        Assert.Contains("SONG", game.State.PlayerZones["P1"].Hand);
        Check(detached);
        await game.Replay();

        void Check(int expected)
        {
            var battle = game.State.BattleState;
            Assert.Equal(expected, Might(game, "HOST"));
            Assert.Equal(expected, ResolutionResult.BattleDamagePoolFor(game.State, battle)["HOST"]);
            Assert.Equal(expected, ResolutionResult.BattleLethalDamageThresholdFor(game.State, battle)["HOST"]);
        }
    }

    [Fact]
    public async Task BothCopiesOfTheLoneDefenderBonusCountBeforeCombatDamage()
    {
        var game = await Sung("OGN·055/298", field: "BF");
        await game.Act("P1", new EndTurnCommand());
        await game.Act("P2", new MoveUnitCommand("ENEMY", "BASE", "BATTLEFIELD:BF", []));
        Assert.Equal(6, Might(game, "HOST"));
        Assert.Equal(6, ResolutionResult.BattleDamagePoolFor(game.State, game.State.BattleState)["HOST"]);
        await game.Replay();
    }

    [Theory]
    [InlineData("OGN·131/298", 1)] // costs 5
    [InlineData("OGN·192/298", 3)] // costs 7
    public async Task BothCopiesOfTheDragonCallerReduceADragon(string dragon, int mana)
        => await Pays(await Sung("OGN·140/298", state => Put(state, "DRAGON", dragon, "P1", "HAND")), new("DRAGON", dragon, []), mana);

    [Fact]
    public async Task BothCopiesOfTheApprenticeReduceASpell()
        => await Pays(await Sung("OGN·084/298", state => Put(state, "SPELL", "OGN·229/298", "P1", "HAND"), "BF"),
            new("SPELL", "OGN·229/298", ["ENEMY"]), 2); // costs 4

    [Fact]
    public async Task BothCopiesOfTheCaptainGiveAssaultToTheUnitBesideHim()
    {
        // 卢锡安 deals damage equal to his Assault: one of his own and two from the captain.
        var game = await Sung("OGN·015/298", state => RadUnitEffectTestFixture.Place(Put(Put(Put(state, "LUCIAN", "SFD·028/221", "P1", "HAND"),
            "READY", "OGN·146/298", "P1", "HAND"), "OTHER", "OGN·278/298", "P2", "BATTLEFIELD", "OTHER"), "ENEMY", "P2", "BATTLEFIELD", "OTHER"));
        await game.PlayQuoted("P1", new("LUCIAN", "SFD·028/221", []));
        await game.PlayQuoted("P1", new("READY", "OGN·146/298", ["LUCIAN"]));
        await game.Top();
        await game.Act("P1", new MoveUnitCommand("LUCIAN", "BASE", "BATTLEFIELD:OTHER", [], ["LUCIAN", "HOST"]));
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["ENEMY"]));
        await game.Top();
        Assert.Equal(3, game.State.CardObjects["ENEMY"].Damage);
        await game.Replay();
    }

    [Theory]
    [InlineData("OGS·013/024", "ALLY", 6)]
    [InlineData("OGN·243/298", "ALLY", 6)]
    [InlineData("SFD·089/221", "MECH", 5)] // This one counts himself too.
    [InlineData("SFD·089/221", "HOST", 6)]
    public async Task BothCopiesOfAMightAuraCount(string leader, string unit, int might)
    {
        var game = await Sung(leader, state => Put(state, "MECH", Mech, "P1", "BASE"));
        Assert.Equal(might, Might(game, unit));
        Assert.Equal(2, game.State.ContinuousEffects.Count(effect => effect.SourceObjectId == "HOST" && effect.TargetObjectId == unit
            && effect.PowerDelta == 1));
        await game.Replay();
    }

    [Fact]
    public async Task BothCopiesOfAGrantedWardAreCharged()
    {
        var game = await Sung("SFD·071/221", state => Put(Put(state, "MECH", Mech, "P1", "BASE"), "MOONFALL", "UNL-063/219", "P2", "HAND"));
        Assert.Equal("MECH", Assert.Single(game.State.StackItems).SourceObjectId); // The assembly set its skill off.
        await game.Act("P1", new PassPriorityCommand());
        var before = game.State.RunePools["P2"].TotalPower;
        await game.PlayQuoted("P2", new("MOONFALL", "UNL-063/219", ["MECH"]));
        Assert.Equal(before - 2, game.State.RunePools["P2"].TotalPower); // The spell itself costs mana only.
        await game.Replay();
    }

    [Fact]
    public async Task TheSnapshotListsBothCopiesOfAGrantedAssault()
    {
        var game = await Sung("SFD·026/221", state => Put(state, "MECH", Mech, "P1", "BASE"));
        var listed = game.State.ContinuousEffects.Where(effect => effect.SourceObjectId == "HOST" && effect.TargetObjectId == "MECH").ToArray();
        Assert.Equal(2, listed.Length);
        Assert.Equal(2, listed.Select(effect => effect.EffectId).Distinct().Count());
        await game.Replay();
    }

    private static async Task<Driver> ShieldedSergeant(Func<MatchState, MatchState> setup)
    {
        var game = await Sung("SFD·068/221", s => setup(Put(Put(s, "SHIELD", "SFD·033/221", "P1", "BASE"),
            "GLASSES", "VEN·137", "P1", "BASE")));
        await game.Act("P1", new AssembleEquipmentCommand("SHIELD", "HOST", ["ASSEMBLE_GREEN"]));
        await game.Top();
        Assert.Equal(5, Might(game, "HOST")); // 两份文字都指向盾印刷的 +1。
        await game.Act("P1", new AssembleEquipmentCommand("GLASSES", "HOST", ["ASSEMBLE_YELLOW"]));
        await game.Top();
        await game.Act("P1", new PayCostCommand(game.State.PendingRuleChoice!.Request.Id, "RULE_REPLACEMENT", ["COPY:ALLY"]));
        Assert.Equal("OGN·219/298", game.State.CardObjects["HOST"].CardNo);
        Assert.Equal(Might(game, "ALLY") + 2, Might(game, "HOST"));
        return game;
    }

    [Fact]
    public async Task TheArmamentBonusStaysDoubleUntilTheLastCopyOfTheTextLeaves()
    {
        var game = await ShieldedSergeant(s => Put(s, "RECALL", "SFD·135/221", "P1", "HAND"));
        const string shield = "ARMAMENT_MIGHT:SHIELD:HOST";
        Assert.Equal(2, Assert.Single(game.State.ContinuousEffects, e => e.EffectId == shield).PowerDelta);
        Assert.Equal(2, Assert.Single(CoreRuleEngine.PublicContinuousEffects(game.State, "P2"), e => e.EffectId == shield).PowerDelta);
        await game.PlayQuoted("P1", new("RECALL", "SFD·135/221", ["SONG"]));
        await game.Top();
        Assert.Equal("HOST", game.State.CardObjects["SHIELD"].AttachedToObjectId);
        Assert.Equal(Might(game, "ALLY") + 1, Might(game, "HOST"));
        await game.Replay();
    }

    [Fact]
    public async Task LeonaUsesTheSameShieldBonusAsTheStoredAndVisibleMightBreakdowns()
    {
        var game = await ShieldedSergeant(s => Put(Put(s, "LEONA", "OGN·079/298", "P2", "BATTLEFIELD", "OTHER"),
            "STUN", "OGN·050/298", "P2", "HAND"));
        await game.Act("P1", new MoveUnitCommand("HOST", "BASE", "BATTLEFIELD:OTHER", []));
        Assert.Equal(6, Might(game, "HOST"));
        await game.Act("P1", new PassFocusCommand());
        await game.PlayQuoted("P2", new("STUN", "OGN·050/298", ["HOST"]));
        await game.Top();
        Assert.Contains("STUNNED", game.State.CardObjects["HOST"].UntilEndOfTurnEffects);
        Assert.Equal(1, Might(game, "HOST"));
        Check(game.State.ContinuousEffects);
        Check(CoreRuleEngine.PublicContinuousEffects(game.State, "P1"));
        Check(CoreRuleEngine.PublicContinuousEffects(game.State, "P2"));
        await game.ColdCheckpoint();
        await game.Replay();

        void Check(IReadOnlyList<ContinuousEffectState> effects)
        {
            var rows = effects.Where(e => e.TargetObjectId == "HOST").ToArray();
            Assert.Equal(2, Assert.Single(rows, e => e.SourceObjectId == "SHIELD" && e.PowerDelta != 0).PowerDelta);
            Assert.Equal(-5, Assert.Single(rows, e => e.SourceObjectId == "LEONA" && e.PowerDelta != 0).PowerDelta);
            Assert.Equal(Might(game, "HOST"), game.State.CardObjects["HOST"].Power + rows.Sum(e => e.PowerDelta));
        }
    }

    // Ornn's might grows with every friendly equipment. That is his own skill, so another unit's face does not have it.
    [Fact]
    public async Task OrnnLeavesHisEquipmentBonusBehindWhileHeIsAnotherUnit()
    {
        var state = Put(Put(Put(Put(Create("OGN·278/298"), "ORNN", "SFD·085/221", "P1", "BASE"), "GLASSES", "VEN·137", "P1", "BASE"),
            "SENTINEL", "OGN·096/298", "P1", "BASE"), "DETACH", "SFD·011/221", "P1", "HAND");
        Assert.True(BoonRules.TryGrant(state.CardObjects["ORNN"], state.PlayerZones, state.CardObjects, out var ornn));
        var game = new Driver(state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) { ["ORNN"] = ornn } });
        await game.Act("P1", new AssembleEquipmentCommand("GLASSES", "ORNN", ["ASSEMBLE_YELLOW"]));
        Assert.Equal(6, Might(game, "ORNN")); // 4, a boon and one equipment
        await game.Top();
        await game.Act("P1", new PayCostCommand(game.State.PendingRuleChoice!.Request.Id, "RULE_REPLACEMENT", ["COPY:SENTINEL"]));
        Assert.Equal("OGN·096/298", game.State.CardObjects["ORNN"].CardNo);
        Assert.Equal(2, Might(game, "ORNN")); // 1 and the boon
        await game.PlayQuoted("P1", new("DETACH", "SFD·011/221", ["ORNN", "GLASSES"]));
        await game.Top();
        Assert.Equal("SFD·085/221", game.State.CardObjects["ORNN"].CardNo);
        Assert.Equal(6, Might(game, "ORNN"));
        await game.Replay();
    }
}
