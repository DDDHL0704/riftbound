using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class UnitLocationAuraOpeningTests
{
    [Theory]
    [InlineData("OGS·013/024", false)]
    [InlineData("OGN·243/298", false)]
    [InlineData("SFD·159/221", true)]
    [InlineData("OGN·015/298", false, CardCombatKeywordNames.Assault)]
    [InlineData("OGN·074/298", false, CardCombatKeywordNames.Steadfast)]
    [InlineData("UNL-041/219", false, CardResourceKeywordNames.Spellshield, true)]
    public async Task AHereAuraFollowsTheSourceBetweenBaseAndBattlefield(
        string cardNo, bool affectsSelf, string? keyword = null, bool battlefieldOnly = false)
    {
        const string poro = "OGN·210/298", fieldCard = "OGN·297/298";
        var (legend, champion, runeColor) = keyword switch
        {
            CardCombatKeywordNames.Assault => ("OGN·253/298", "OGN·243/298", "red"),
            CardCombatKeywordNames.Steadfast or CardResourceKeywordNames.Spellshield => ("OGN·261/298", "OGN·238/298", "green"),
            _ => ("UNL-203/219", "UNL-116/219", "yellow")
        };
        var game = await BattlefieldOpening.Start($"unit-location-aura-{cardNo}", fieldCard, "OGN·276/298",
            p1Roles: (legend, champion), p1MainCards: [cardNo, cardNo, cardNo, poro, poro, poro]);
        var field = game.Battlefield("P1", fieldCard);
        for (var round = 0; round < 33 && (InHand(cardNo) is null || InHand(poro) is null || Runes().Length < 8); round++)
            await game.Round();
        var source = Assert.IsType<string>(InHand(cardNo));
        var ally = Assert.IsType<string>(InHand(poro));
        // Play the source first so the unit used to check its aura does not
        // accidentally enable the source's optional entry conditions.
        await PlayToBase(source);
        await game.Round();
        await PlayToBase(ally);
        var target = affectsSelf ? source : ally;
        AssertAura(battlefieldOnly ? 0 : 1);
        await game.RestoreFromJournal();
        AssertAura(battlefieldOnly ? 0 : 1);
        await game.MoveToUncontrolledBattlefield(source, field);
        await game.PassResponses();
        AssertAura(0);

        await game.Round();
        await game.PassResponses();
        await game.Act("P1", new MoveUnitCommand(ally, "BASE", $"BATTLEFIELD:{field}", []));
        await game.PassResponses();
        AssertAura(1);
        await game.Replay();

        async Task PlayToBase(string id)
        {
            var play = new PlayCardCommand(id, game.State.CardObjects[id].CardNo!, [], Destination: "BASE");
            var printed = Assert.IsType<PlayCostBreakdownDto>((await game.Quote("P1", play)).Cost);
            var ready = Runes();
            var powerRune = printed.PrintedPower == 0 ? null
                : ready.First(rune => rune.Tags.Contains($"COLOR:{runeColor}", StringComparer.OrdinalIgnoreCase));
            var taps = ready.Where(rune => rune != powerRune).Take(printed.MissingMana)
                .Select(rune => $"TAP_RUNE:{rune.ObjectId}").ToArray();
            play = play with { OptionalCosts = powerRune is null ? taps : [..taps, $"RECYCLE_RUNE:{powerRune.ObjectId}"] };
            var quote = await game.Quote("P1", play);
            Assert.True(quote.CanPay, quote.Message);
            await game.Act("P1", play);
            await game.PassResponses();
            Assert.Contains(id, game.State.PlayerZones["P1"].Base);
        }

        void AssertAura(int expected)
        {
            var effects = game.State.ContinuousEffects.Where(effect => effect.SourceObjectId == source
                && effect.TargetObjectId == target);
            if (keyword is not null)
            {
                Assert.Equal(expected, effects.Count(effect => effect.Layer == ContinuousEffectLayers.RuleText
                    && effect.EffectId.EndsWith($":{keyword}", StringComparison.Ordinal)));
                return;
            }

            var snapshot = game.SnapshotFor("P1");
            var player = JsonSerializer.SerializeToElement(snapshot.Players["P1"]);
            var unit = player.GetProperty("objects").GetProperty(target);
            Assert.Equal(expected, unit.GetProperty("effectivePower").GetInt32() - unit.GetProperty("basePower").GetInt32());
            Assert.Equal(expected, effects.Where(effect => effect.Layer == ContinuousEffectLayers.StaticAura)
                .Sum(effect => effect.PowerDelta));
        }

        string? InHand(string no) => game.State.PlayerZones["P1"].Hand.FirstOrDefault(id => game.State.CardObjects[id].CardNo == no);

        CardObjectState[] Runes() => game.State.PlayerZones["P1"].Base.Select(id => game.State.CardObjects[id])
            .Where(card => !card.IsExhausted && card.Tags.Contains(CardObjectTags.RuneCard)).ToArray();
    }
}
