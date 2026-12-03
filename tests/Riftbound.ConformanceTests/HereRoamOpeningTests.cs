using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class HereRoamOpeningTests
{
    private const string Beast = "UNL-126/219";
    private const string Envoy = "UNL-092/219";
    private const string Home = "OGN·276/298";
    private const string Away = "OGN·296/298";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExperiencePaymentGrantsRoamAtTheSourcesCurrentLocation(bool atBattlefield)
    {
        var game = await BattlefieldOpening.Start($"experience-here-opening-{atBattlefield}", Home, Away,
            p1Roles: ("UNL-201/219", "UNL-119/219"), p1MainCards: [Beast, Beast, Beast, Envoy, Envoy, Envoy]);
        for (var round = 0; round < 30 && (Hand(game, Beast).Length == 0 || Hand(game, Envoy).Length < 3
            || ReadyRunes(game).Count < 6); round++)
            await game.Round();

        var source = Assert.IsType<string>(Hand(game, Beast).FirstOrDefault());
        var envoys = Hand(game, Envoy);
        Assert.Equal(3, envoys.Length);
        foreach (var envoy in envoys)
            await PlayToBase(game, envoy, Envoy, 2);

        Assert.Equal(3, game.State.PlayerExperience["P1"]);
        await game.Round();
        await PlayToBase(game, source, Beast, 6);
        await game.Round();

        var home = game.Battlefield("P1", Home);
        var fieldAlly = envoys[0];
        await game.MoveToUncontrolledBattlefield(fieldAlly, home);
        if (atBattlefield)
            await game.Act("P1", new MoveUnitCommand(source, "BASE", $"BATTLEFIELD:{home}"));

        var activity = Assert.Single(game.PromptFor("P1").Candidates!, candidate =>
            candidate.Enabled && candidate.Action == CommandTypes.ActivateAbility);
        var requirements = Assert.IsAssignableFrom<IEnumerable<IReadOnlyDictionary<string, object?>>>(
            activity.Metadata!["sourceRequirements"]);
        var requirement = Assert.Single(requirements, entry => Equals(entry["sourceObjectId"], source));
        Assert.Equal(3, requirement["experienceCost"]);
        var abilityId = Assert.IsType<string>(requirement["abilityId"]);
        var runes = game.State.RunePools["P1"];
        var exhausted = game.State.CardObjects[source].IsExhausted;

        await game.Act("P1", new ActivateAbilityCommand(source, abilityId, []));
        Assert.Equal(0, game.State.PlayerExperience["P1"]);
        Assert.Equal(runes, game.State.RunePools["P1"]);
        Assert.Equal(exhausted, game.State.CardObjects[source].IsExhausted);
        Assert.Empty(Assert.Single(game.State.StackItems).TargetObjectIds);
        Assert.False(HasGrantedRoam(game, source));
        await game.PassResponses();

        Assert.True(HasGrantedRoam(game, source));
        Assert.Equal(atBattlefield, HasGrantedRoam(game, fieldAlly));
        Assert.All(envoys.Skip(1), ally => Assert.Equal(!atBattlefield, HasGrantedRoam(game, ally)));

        await game.Act("P1", new EndTurnCommand());
        Assert.All(envoys.Append(source), unit => Assert.False(HasGrantedRoam(game, unit)));
        await game.Replay();
    }

    private static bool HasGrantedRoam(BattlefieldOpening game, string unit) =>
        game.State.CardObjects[unit].UntilEndOfTurnEffects.Contains("ROAM");

    private static string[] Hand(BattlefieldOpening game, string cardNo) =>
        game.State.PlayerZones["P1"].Hand.Where(id => game.State.CardObjects[id].CardNo == cardNo).ToArray();

    private static IReadOnlyList<ActionPromptChoiceDto> ReadyRunes(BattlefieldOpening game) =>
        game.PromptFor("P1").Candidates!
            .SingleOrDefault(candidate => candidate.Enabled && candidate.Action == CommandTypes.TapRune)?.Sources ?? [];

    private static async Task PlayToBase(BattlefieldOpening game, string source, string cardNo, int mana)
    {
        var taps = ReadyRunes(game).Take(mana).Select(rune => $"TAP_RUNE:{rune.Id}").ToArray();
        var command = new PlayCardCommand(source, cardNo, [], Destination: "BASE", OptionalCosts: taps);
        var quote = await game.Quote("P1", command);
        Assert.True(quote.CanPay, quote.Message);
        await game.Act("P1", command);
        await game.PassResponses();
    }
}
