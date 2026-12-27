using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

// CN 383.3.a.2: a trigger that is given up, or that has nothing to choose, never triggered. The battlefield its spell left contested
// (323.7) then gets its duel at once, exactly as in the same game without the card that triggered.
public sealed class DeclinedTriggerContestTests
{
    private const string Shade = "RAD·102/167", Quake = "RAD·084/167", Thunder = "OGN·250/298", Takeover = "SFD·202/221";
    private const string Hall = "UNL-205/219", Jhin = "UNL-181/219", Pirate = "OGN·130/298", Diana = "UNL-079/219", Altar = "SFD·169/221", Sorrow = "RAD·126/167";

    [Theory]
    // The hall has none of the player's units, so its trigger goes away by itself.
    [InlineData("EMPTY_HALL", Shade, 0)] [InlineData("EMPTY_HALL", Quake, 1)] [InlineData("EMPTY_HALL", Takeover, 1)]
    // The player chooses no unit in the hall, or does not banish the spell.
    [InlineData("HALL", Shade, 0)] [InlineData("HALL", Quake, 1)] [InlineData("HALL", Takeover, 2)]
    [InlineData("JHIN", Quake, 1)] [InlineData("JHIN", Thunder, 1)] [InlineData("JHIN", Takeover, 1)] [InlineData("JHIN", Takeover, 2)]
    // The spell also kills a unit over an empty hall, and the opponent gives up what that set off: a cost not paid, a target not chosen.
    [InlineData("ALTAR", Thunder, 1)] [InlineData("SORROW", Thunder, 1)]
    // Diana asks for a payment when a duel starts where she is.
    [InlineData("EMPTY_HALL", Shade, 0, Diana)] [InlineData("HALL", Quake, 1, Diana)] [InlineData("JHIN", Thunder, 1, Diana)]
    [InlineData("SORROW", Thunder, 1, Diana)]
    public async Task TheDuelStartsAsIfTheTriggerWereNotThere(string source, string spell, int defenders, string mover = Pirate)
    {
        var plain = new Driver(Position(source, spell, defenders, present: false, mover));
        await Cast(plain, spell);
        Assert.True(plain.State.SpellDuelState.IsActive);

        var game = new Driver(Position(source, spell, defenders, present: true, mover));
        await Cast(game, spell);
        if (source == "EMPTY_HALL")
            Assert.Contains(game.Events(), e => e.Event.Kind == "TRIGGER_NOT_CONFIRMED");
        else
        {
            Assert.Equal(source is "HALL" or "JHIN" ? "P1" : "P2", game.State.PendingCardChoice!.PlayerId);
            await Choose(game);
        }

        // The driver has saved, read back and replayed both games after every command.
        Assert.Equal(View(plain), View(game));
        foreach (var kind in new[] { "BATTLEFIELD_CONTESTED", "SPELL_DUEL_STARTED" })
            Assert.Equal("P1", Assert.Single(game.Events(), e => e.Event.Kind == kind).Event.Payload["causedByPlayerId"]);
        if (mover == Diana)
        {
            Assert.Equal(("MOVER", "P1"), (Assert.Single(game.State.StackItems).SourceObjectId, game.State.PendingPayment!.PlayerId));
            await game.Act("P1", new PayCostCommand(game.State.PendingPayment.PaymentId, game.State.PendingPayment.PaymentWindow, ["DECLINE"]));
            Assert.Equal((null, "P1"), (game.State.PendingPayment, game.State.FocusPlayerId));
        }
        await Finish(plain); await Finish(game);
        if (mover == Diana)
            Assert.Single(game.Events(), e => e.Event.Kind == "TRIGGER_QUEUED" && Equals(e.Event.Payload["sourceObjectId"], "MOVER"));
        Assert.Equal(View(plain), View(game));
        Assert.Equal(FromTheDuel(plain), FromTheDuel(game));
        await game.Act("P1", new EndTurnCommand());
        await Finish(game);
        Assert.Equal("P2", game.State.TurnPlayerId);
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task TheDuelWaitsForTheTriggerThatIsStillThere(bool hallFirst)
    {
        var game = new Driver(Position("HALL_AND_JHIN", Thunder, 1, present: true));
        await Cast(game, Thunder);
        Assert.True(ResolutionResult.HasOpenOrderTriggersWindow(game.State));
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: game.State.TriggerQueue
            .OrderBy(t => (t.SourceObjectId == "BF") == hallFirst ? 0 : 1).Select(t => t.TriggerId).ToArray()));

        // One is accepted and the other given up. Nothing starts while the accepted one waits on the chain.
        while (game.State.PendingCardChoice is { } choice)
        {
            await Choose(game, choice.SourceObjectId == "BF" ? ["GUARD"] : []);
            Assert.False(game.State.SpellDuelState.IsActive);
        }
        Assert.Equal("BF", Assert.Single(game.State.StackItems).SourceObjectId);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "SPELL_DUEL_STARTED");
        await game.Top();
        Assert.Contains("SPELL", game.State.PlayerZones["P1"].Graveyard);
        await Finish(game);
        Assert.Single(game.Events(), e => e.Event.Kind == "SPELL_DUEL_STARTED");
        // The spell and the attack trigger together kill the defender.
        Assert.Contains("DEFENDER0", game.State.PlayerZones["P2"].Graveyard);
        Assert.Equal("P1", game.State.BattlefieldStates["OTHER"].ControllerId);
    }

    private static MatchState Position(string source, string spell, int defenders, bool present, string mover = Pirate)
    {
        const string plainField = "OGN·296/298", plainUnit = "OGN·210/298";
        var guarded = source is "HALL" or "HALL_AND_JHIN";
        var state = RadGearTestPosition.Create(source != "JHIN" && present ? Hall : plainField);
        // The pirate deals damage when it attacks: the battle has to set that off as well.
        state = RadGearTestPosition.Put(state, "MOVER", mover, "P1", "BASE");
        if (guarded) state = RadGearTestPosition.Put(state, "GUARD", "OGN·219/298", "P1", "BATTLEFIELD", "BF");
        if (source is "JHIN" or "HALL_AND_JHIN" && present) state = RadGearTestPosition.Put(state, "JHIN", Jhin, "P1", "LEGEND");
        if (source == "ALTAR" && present) state = RadGearTestPosition.Put(state, "ALTAR", Altar, "P2", "BASE");
        for (var i = 0; i < defenders; i++)
            state = RadGearTestPosition.Put(state, "DEFENDER" + i, source switch {
                "ALTAR" => plainUnit, "SORROW" => present ? Sorrow : plainUnit, _ => "OGN·219/298" }, "P2", "BATTLEFIELD", "OTHER");
        state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["BF"] = state.CardObjects["BF"] with { ControllerId = guarded ? "P1" : null },
            ["OTHER"] = state.CardObjects["OTHER"] with { ControllerId = defenders > 0 ? "P2" : null } } };
        return AttackDamageDistributionTests.Spell(state, "SPELL", spell, "P1");
    }

    private static async Task Cast(Driver game, string spell)
    {
        await game.PlayQuoted("P1", spell switch {
            Shade => new PlayCardCommand("SPELL", spell, ["MOVER"], Mode: "MOVE_TO_OPEN_BATTLEFIELD", Destination: "BATTLEFIELD:OTHER"),
            Takeover => new PlayCardCommand("SPELL", spell, ["DEFENDER0"]),
            _ => new PlayCardCommand("SPELL", spell, ["MOVER", "OTHER"]) });
        await game.Top();
    }

    private static Task Choose(Driver game, params string[] chosen)
    {
        var choice = game.State.PendingCardChoice!;
        Assert.Equal(0, choice.RequiredCount);
        return game.Act(choice.PlayerId, new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, chosen));
    }

    // Everybody passes, fights, takes what has to be taken and pays for nothing, until the duel and its battle are over.
    private static async Task Finish(Driver game)
    {
        for (var step = 0; game.State.TimingState != TimingStates.NeutralOpen || game.State.StackItems.Count > 0 || game.State.BattleState.IsActive; step++)
        {
            Assert.True(step < 30, "The duel does not come to an end.");
            var state = game.State;
            var prompts = state.Seats.Keys.Select(player => (Player: player, Prompt: game.PromptFor(player))).ToArray();
            Assert.Contains(prompts, p => p.Prompt.EnabledActions().Any(a => a != CommandTypes.Surrender));
            var battle = state.BattleState;
            if (state.PendingCardChoice is { } choice)
                await game.Act(choice.PlayerId, new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow,
                    choice.LegalObjectIds.Take(choice.RequiredCount).ToArray()));
            else if (state.PendingPayment is { } payment)
                await game.Act(payment.PlayerId, new PayCostCommand(payment.PaymentId, payment.PaymentWindow, ["DECLINE"]));
            else if (prompts.FirstOrDefault(p => p.Prompt.EnabledActions().Contains(CommandTypes.AssignCombatDamage)) is { Player: { } player, Prompt: { } damage })
                await game.Act(player, new AssignCombatDamageCommand(battle.BattleId!, battle.BattlefieldObjectId!, CombatTestDriver.Assignments(damage)));
            else if (state.PriorityPlayerId is { } priority) await game.Act(priority, new PassPriorityCommand());
            else if (state.FocusPlayerId is { } focus) await game.Act(focus, new PassFocusCommand());
            else await game.Act("P1", new DeclareBattleCommand(battle.BattlefieldObjectId!, battle.AttackerObjectIds, battle.DefenderObjectIds, ["COMBAT_ASSIGNMENT"]));
        }
    }

    // What both games must share. The card that triggered, and the number of the step, may differ.
    private static string View(Driver game)
    {
        var state = game.State;
        return JsonSerializer.Serialize(new
        {
            state.TimingState, state.ActivePlayerId, state.FocusPlayerId, state.PriorityPlayerId,
            Scores = state.PlayerScores.OrderBy(p => p.Key),
            Fields = state.BattlefieldStates.Values.OrderBy(f => f.BattlefieldObjectId)
                .Select(f => new { f.BattlefieldObjectId, f.ControllerId, f.Contested, Units = f.OccupantObjectIds.Order() }),
            Duel = state.SpellDuelState.BattlefieldObjectId,
            Stack = state.StackItems.Select(i => new { i.SourceObjectId, i.EffectKind, i.ControllerId }),
            Payment = state.PendingPayment?.PaymentWindow, Choice = state.PendingCardChoice?.ChoiceWindow,
            Units = state.CardObjects.Values.Where(c => c.ObjectId is not ("ALTAR" or "JHIN" or "BF")).OrderBy(c => c.ObjectId)
                .Select(c => new { c.ObjectId, c.ControllerId, c.IsExhausted, c.Damage, c.IsAttacking, c.IsDefending,
                    state.ObjectLocations[c.ObjectId].Zone, state.ObjectLocations[c.ObjectId].BattlefieldObjectId })
        });
    }

    // A change of control is written down at the end of its own step, which here is one step earlier.
    private static string[] FromTheDuel(Driver game)
        => game.Events().Select(e => e.Event.Kind).SkipWhile(kind => kind != "SPELL_DUEL_STARTED")
            .Where(kind => kind != "UNIT_CONTROL_EFFECT_CAPTURED").ToArray();
}
