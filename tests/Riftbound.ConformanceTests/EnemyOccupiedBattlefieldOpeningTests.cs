using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class EnemyOccupiedBattlefieldOpeningTests
{
    private const string WarGathering = "RAD·007/167";
    private const string SpellLock = "RAD·084/167";

    [Theory]
    [InlineData(WarGathering, "red", "P1")]
    [InlineData(WarGathering, "red", "P2")]
    [InlineData(SpellLock, "orange", "P1")]
    [InlineData(SpellLock, "orange", "P2")]
    public async Task PromptTargetsTheOccupiedBattlefieldAndTheQuotedSpellResolves(string cardNo, string trait, string fieldOwner)
    {
        const string firstField = "OGN·297/298", secondField = "OGN·276/298";
        var game = await BattlefieldOpening.Start($"occupied-opening-{cardNo}-{fieldOwner}", firstField, secondField,
            p1Roles: ("OGN·249/298", "OGN·041/298"), p1MainCards: [cardNo, cardNo, cardNo],
            catalog: await OfficialCardCatalog.LoadRuntimeAsync());
        var field = game.Battlefield(fieldOwner, fieldOwner == "P1" ? firstField : secondField);
        var ally = await game.PlayUnitToBase();
        await game.Act("P1", new EndTurnCommand());
        var enemy = await game.PlayUnitToBase("P2");
        await game.Act("P2", new EndTurnCommand());

        for (var round = 0; round < 32 && (FindSpell() is null || ReadyRunes().Length < 4
            || !ReadyRunes().Any(rune => rune.Tags.Contains($"COLOR:{trait}"))); round++)
            await game.Round();

        var source = Assert.IsType<string>(FindSpell());
        Assert.Null(PlayRequirement());
        await game.Act("P1", new EndTurnCommand());
        await game.MoveToUncontrolledBattlefield(enemy, field, "P2");
        await game.PassResponses();
        await game.Act("P2", new EndTurnCommand());

        var requirement = Assert.IsType<JsonElement>(PlayRequirement());
        var choices = requirement.GetProperty("targetChoicesByIndex");
        var fieldChoices = choices.GetProperty(cardNo == WarGathering ? "0" : "1");
        var target = Assert.Single(fieldChoices.EnumerateArray()).GetProperty("id").GetString()!;
        Assert.Equal(field, target);
        if (cardNo == SpellLock)
            Assert.Contains(choices.GetProperty("0").EnumerateArray(), choice => choice.GetProperty("id").GetString() == ally);
        var command = new PlayCardCommand(source, cardNo, cardNo == WarGathering ? [target] : [ally, target]);
        var cost = Assert.IsType<PlayCostBreakdownDto>((await game.Quote("P1", command)).Cost);
        var runes = ReadyRunes();
        var paymentChoices = requirement.GetProperty("paymentResourceChoices").EnumerateArray()
            .Select(choice => choice.GetProperty("id").GetString()).ToHashSet();
        var taps = runes.Select(rune => $"TAP_RUNE:{rune.ObjectId}").Where(paymentChoices.Contains).Take(cost.MissingMana);
        var powerRune = runes.First(rune => rune.Tags.Contains($"COLOR:{trait}"));
        var recycle = $"RECYCLE_RUNE:{powerRune.ObjectId}";
        Assert.Contains(recycle, paymentChoices);
        command = command with { OptionalCosts = [.. taps, recycle] };
        var quote = await game.Quote("P1", command);
        Assert.True(quote.CanPay, quote.Message);
        await game.Act("P1", command);
        await game.PassResponses();
        if (cardNo == WarGathering)
        {
            var tokens = game.State.PlayerZones["P1"].Battlefields.Select(id => game.State.CardObjects[id])
                .Where(TokenObjectRules.IsToken).ToArray();
            Assert.Equal(3, tokens.Length);
            Assert.All(tokens, token => Assert.Equal(field, game.State.ObjectLocations[token.ObjectId].BattlefieldObjectId));
        }
        else
        {
            Assert.Equal(field, game.State.ObjectLocations[ally].BattlefieldObjectId);
            Assert.Contains(CardPermissionKeywordRules.SpellPlayProhibitionPrefix + "P2", game.State.UntilEndOfTurnEffects);
        }
        await game.Replay();

        string? FindSpell() => game.State.PlayerZones["P1"].Hand.FirstOrDefault(id => game.State.CardObjects[id].CardNo == cardNo);

        CardObjectState[] ReadyRunes() => game.State.PlayerZones["P1"].Base.Select(id => game.State.CardObjects[id])
            .Where(card => !card.IsExhausted && card.Tags.Contains(CardObjectTags.RuneCard)).ToArray();

        JsonElement? PlayRequirement()
        {
            var candidate = game.PromptFor("P1").Candidates!.SingleOrDefault(option => option.Action == CommandTypes.PlayCard);
            if (candidate?.Sources?.Any(choice => choice.Id == source) != true)
                return null;
            return JsonSerializer.SerializeToElement(candidate.Metadata, JsonSerializerOptions.Web)
                .GetProperty("sourceRequirements").EnumerateArray()
                .Single(requirement => requirement.GetProperty("sourceObjectId").GetString() == source);
        }
    }
}
