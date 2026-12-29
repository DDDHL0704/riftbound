using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class AscensionAltarOpeningTests
{
    [Theory]
    [InlineData("REDUCE_MANA", 1, 1)]
    [InlineData("REDUCE_POWER:red", 2, 0)]
    public async Task EmpowerLetsThePlayerChooseWhichResourceToReduceAtTheAltar(string reduction, int mana, int power)
    {
        const string unitCard = "VEN·014", altar = "VEN·163";
        const string printed = "EMPOWER:0:0";
        var game = await BattlefieldOpening.Start($"ascension-altar-opening-{reduction}", altar, "OGN·276/298",
            p1MainCards: [unitCard, unitCard, unitCard]);
        for (var round = 0; round < 33 && (InHand() is null || Runes().Length < 8); round++)
            await game.Round();

        var unit = Assert.IsType<string>(InHand());
        var costs = Runes().Where(rune => !rune.IsExhausted).Take(2)
            .Select(rune => $"TAP_RUNE:{rune.ObjectId}").ToArray();
        var play = new PlayCardCommand(unit, unitCard, [], OptionalCosts: costs, Destination: "BASE");
        var quote = await game.Quote("P1", play);
        Assert.True(quote.CanPay, quote.Message);
        await game.Act("P1", play);
        await game.PassResponses();
        await game.Round();

        var tap = Assert.Single(game.PromptFor("P1").Candidates!,
            candidate => candidate.Enabled && candidate.Action == CommandTypes.TapRune);
        foreach (var rune in tap.Sources!.Take(2))
            await game.Act("P1", new TapRuneCommand(rune.Id));
        var redRune = Runes().First(rune => rune.Tags.Contains("COLOR:red", StringComparer.OrdinalIgnoreCase));
        await game.Act("P1", new RecycleRuneCommand(redRune.ObjectId));
        Assert.Equal(new[] { printed }, EmpowerChoices());

        var field = game.Battlefield("P1", altar);
        await game.MoveToUncontrolledBattlefield(unit, field);
        await game.PassResponses();
        Assert.Equal(new[] { printed + ":REDUCE_MANA", printed + ":REDUCE_POWER:red" }, EmpowerChoices());

        var pool = game.State.RunePools["P1"];
        await game.Act("P1", new ActivateAbilityCommand(unit, printed + ":" + reduction, []));
        Assert.Equal(pool.Mana - mana, game.State.RunePools["P1"].Mana);
        Assert.Equal(pool.TotalPower - power, game.State.RunePools["P1"].TotalPower);
        var captured = Assert.Single(game.State.StackItems).EmpowerActivation!;
        Assert.Equal(field, captured.BattlefieldReduction?.Battlefield.ObjectId);
        Assert.Equal(mana, captured.PaidMana);
        Assert.False(game.State.CardObjects[unit].IsEmpowered);
        await game.RestoreFromJournal();
        await game.PassResponses();
        Assert.True(game.State.CardObjects[unit].IsEmpowered);
        Assert.Contains("强攻3", game.State.CardObjects[unit].Tags);
        await game.ReplayWithColdRestarts();

        string? InHand() => game.State.PlayerZones["P1"].Hand.FirstOrDefault(id => game.State.CardObjects[id].CardNo == unitCard);

        CardObjectState[] Runes() => game.State.PlayerZones["P1"].Base.Select(id => game.State.CardObjects[id])
            .Where(card => card.Tags.Contains(CardObjectTags.RuneCard)).ToArray();

        string[] EmpowerChoices() => (game.PromptFor("P1").Candidates ?? [])
            .Where(candidate => candidate.Action == CommandTypes.ActivateAbility && candidate.Enabled)
            .SelectMany(candidate => candidate.Metadata?.GetValueOrDefault("sourceRequirements")
                as IEnumerable<IReadOnlyDictionary<string, object?>> ?? [])
            .Where(requirement => Equals(unit, requirement.GetValueOrDefault("sourceObjectId")))
            .Select(requirement => Assert.IsType<string>(requirement["abilityId"]))
            .Where(ability => ability.StartsWith(printed, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal).ToArray();
    }
}
