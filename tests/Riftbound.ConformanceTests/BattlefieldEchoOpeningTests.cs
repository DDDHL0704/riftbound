using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class BattlefieldEchoOpeningTests
{
    private const string Strength = "SFD·034/221";

    [Fact]
    public async Task MaraiReducesTheEchoQuoteAsSoonAsThePlayerControlsTheBattlefield()
    {
        const string cardNo = "SFD·211/221";
        var (game, field, unit, spell) = await Open(cardNo);
        var play = new PlayCardCommand(spell, Strength, [unit],
            OptionalCosts: ["ECHO"], RepeatChoices: [new("", [unit])]);
        Assert.Equal(4, (await game.Quote("P1", play)).Cost!.Mana);

        await game.MoveToUncontrolledBattlefield(unit, field);
        await game.PassResponses();
        Assert.Equal("P1", game.State.BattlefieldStates[field].ControllerId);
        await TapRunes(game);
        await PlayAndCheck(game, play, unit, mana: 3, repeats: 2);
        await game.ReplayWithColdRestarts();
    }

    [Fact]
    public async Task PiltoverUniversityAddsOneIndependentEchoToTheNextSpellAfterHolding()
    {
        const string cardNo = "UNL-216/219";
        var (game, field, unit, spell) = await Open(cardNo);
        var printedEcho = new PlayCardCommand(spell, Strength, [unit],
            OptionalCosts: ["ECHO"], RepeatChoices: [new("", [unit])]);

        await game.MoveToUncontrolledBattlefield(unit, field);
        await game.PassResponses();
        Assert.DoesNotContain(game.State.UntilEndOfTurnEffects, effect => EchoCostRules.IsGrant(effect, "P1"));
        await game.Round();
        Assert.Equal(field, Assert.Single(game.State.StackItems, item => item.HeldContext?.Kind == "NEXT_ECHO").SourceObjectId);
        Assert.DoesNotContain(game.State.UntilEndOfTurnEffects, effect => EchoCostRules.IsGrant(effect, "P1"));

        await game.PassResponses();
        Assert.Single(game.State.UntilEndOfTurnEffects, effect => EchoCostRules.IsGrant(effect, "P1"));
        await TapRunes(game);
        Assert.Equal(4, (await game.Quote("P1", printedEcho)).Cost!.Mana);
        var bothEchoes = printedEcho with
        {
            OptionalCosts = ["ECHO", "ECHO:GRANTED:1"],
            RepeatChoices = [new("", [unit]), new("", [unit])]
        };
        await PlayAndCheck(game, bothEchoes, unit, mana: 6, repeats: 3);
        Assert.DoesNotContain(game.State.UntilEndOfTurnEffects, effect => EchoCostRules.IsGrant(effect, "P1"));
        await game.Replay();
    }

    private static async Task<(BattlefieldOpening Game, string Field, string Unit, string Spell)> Open(string cardNo)
    {
        var game = await BattlefieldOpening.Start($"echo-field-opening-{cardNo}", "OGN·294/298", cardNo,
            p1Roles: ("SFD·193/221", "SFD·054/221"),
            p1MainCards: [Strength, Strength, Strength]);
        var field = game.Battlefield("P2", cardNo);
        var unit = await game.PlayUnitToBase();
        await game.Round();
        for (var turn = 0; turn < 30; turn++)
        {
            var spell = game.State.PlayerZones["P1"].Hand.FirstOrDefault(id => game.State.CardObjects[id].CardNo == Strength);
            if (spell is not null)
                return (game, field, unit, spell);
            await game.Round();
        }

        throw new InvalidOperationException("The opening did not draw the registered spell.");
    }

    private static async Task TapRunes(BattlefieldOpening game)
    {
        var candidate = Assert.Single(game.PromptFor("P1").Candidates!, c => c.Action == CommandTypes.TapRune && c.Enabled);
        foreach (var rune in candidate.Sources!)
            await game.Act("P1", new TapRuneCommand(rune.Id));
    }

    private static async Task PlayAndCheck(BattlefieldOpening game, PlayCardCommand play, string unit, int mana, int repeats)
    {
        var before = game.State.RunePools["P1"].Mana;
        var power = game.State.CardObjects[unit].Power;
        var quote = await game.Quote("P1", play);
        Assert.True(quote.CanPay, quote.Message);
        Assert.Equal(mana, quote.Cost!.Mana);
        await game.Act("P1", play);
        Assert.Equal(before - mana, game.State.RunePools["P1"].Mana);
        Assert.Equal(repeats, Assert.Single(game.State.StackItems).EffectRepeatCount);
        Assert.Equal(power, game.State.CardObjects[unit].Power);
        await game.PassResponses();
        Assert.Equal(power + 2 * repeats, game.State.CardObjects[unit].Power);
    }
}
