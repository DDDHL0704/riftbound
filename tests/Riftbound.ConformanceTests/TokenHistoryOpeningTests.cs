using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Game = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class TokenHistoryOpeningTests
{
    private const string Zilean = "UNL-086/219", Faeries = "UNL-069/219", Shard = "UNL-174/219";
    private const string Poro = "OGN·210/298", Sanctuary = "RAD·159/167";

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(0)]
    public async Task TokenCopyIsOptionalButOnlyTheFirstStartDeathTriggersTheShard(int copyNumber)
    {
        var roles = ("RAD·151/167", "RAD·138/167");
        var game = await Game.Start("token-history", Sanctuary, "OGN·294/298",
            catalog: await OfficialCardCatalog.LoadRuntimeAsync(), p1Roles: roles, p2Roles: roles,
            p1MainCards: [Zilean, Zilean, Zilean, Shard, Shard, Shard, Faeries, Faeries, Faeries],
            p2MainCards: [Poro, Poro, Poro],
            seed: Game.EarlyPairsSeed);
        IEnumerable<string> Hand(string player, string no) =>
            game.State.PlayerZones[player].Hand.Where(id => game.State.CardObjects[id].CardNo == no);
        CardObjectState[] Runes(string player) => game.State.PlayerZones[player].Base.Select(id => game.State.CardObjects[id])
            .Where(c => !c.IsExhausted && c.Tags.Contains(CardObjectTags.RuneCard)).ToArray();
        for (var turn = 0; turn < 34 && (Runes("P1").Length < 12 || !Hand("P1", Zilean).Any()
            || !Hand("P1", Shard).Any() || !Hand("P1", Faeries).Any() || Hand("P2", Poro).Count() < 2); turn++)
            await game.Round();

        var source = Hand("P1", Zilean).First();
        await Play("P1", source, Zilean, 5);
        await Play("P1", Hand("P1", Shard).First(), Shard, 6);
        await game.Act("P1", new EndTurnCommand());
        var enemies = Hand("P2", Poro).Take(2).ToArray();
        foreach (var id in enemies) await Play("P2", id, Poro, 2);
        await game.Act("P2", new EndTurnCommand());
        var field = game.Battlefield("P1", Sanctuary);
        await game.MoveToUncontrolledBattlefield(source, field);
        var replacements = 0;
        var sacrifices = 0;
        await Play("P1", Hand("P1", Faeries).First(), Faeries, 5);
        await ResolveChoices();
        Assert.Equal(copyNumber == 1 ? 1 : 2, replacements);
        Assert.Single(game.State.CardPlays.Resolved);
        var total = copyNumber == 0 ? 2 : 3;
        IEnumerable<string> AtField() => game.State.PlayerZones["P1"].Battlefields
            .Where(id => game.State.CardObjects[id].Tags.Contains(CardObjectTags.UnitCard));
        var tokens = AtField().Where(id => id != source).ToArray();
        Assert.Equal(total, tokens.Length);
        Assert.All(tokens, id => Assert.Contains(CardObjectTags.Ephemeral, game.State.CardObjects[id].Tags));
        await game.Round();
        await ResolveChoices();
        Assert.Equal(1, sacrifices);
        Assert.Contains(enemies[0], game.State.PlayerZones["P2"].Graveyard);
        Assert.Contains(enemies[1], game.State.PlayerZones["P2"].Base);
        Assert.Equal(total, game.State.DeathLedger.Counts["P1"]);
        Assert.Equal(1, game.State.DeathLedger.Counts["P2"]);
        Assert.DoesNotContain(game.State.CardObjects.Values, c => c.Tags.Contains(CardObjectTags.MinionTokenFamily));
        Assert.Equal(source, Assert.Single(AtField()));
        await game.Replay();

        async Task Play(string player, string id, string no, int mana)
        {
            var runes = Runes(player);
            var costs = new List<string>();
            if (no == Zilean)
            {
                var blue = runes.First(r => r.Tags.Contains($"COLOR:{RuneTrait.Blue}"));
                costs.Add($"RECYCLE_RUNE:{blue.ObjectId}");
                runes = runes.Except([blue]).ToArray();
            }
            costs.InsertRange(0, runes.Take(mana).Select(r => $"TAP_RUNE:{r.ObjectId}"));
            await game.Act(player, new PlayCardCommand(id, no, [], Destination: no == Faeries ? "" : "BASE", OptionalCosts: costs));
            if (no != Faeries) await game.PassResponses();
        }

        async Task ResolveChoices()
        {
            for (var i = 0; i < 48; i++)
            {
                if (game.State.PendingRuleChoice is { Request: var request })
                {
                    if (request.Kind == "TOKEN_PLAY_LOCATION")
                    {
                        var where = request.Options.Single(o => o.Id.Contains(field, StringComparison.Ordinal));
                        await game.Act("P1", new PayCostCommand(request.Id, "RULE_REPLACEMENT", [where.Id]));
                    }
                    else
                    {
                        Assert.Equal("EACH_PLAYER_DESTROY_OWN_UNIT", request.Kind);
                        Assert.Equal("P2", request.PlayerId);
                        await game.RestoreFromJournal();
                        await game.Act("P2", new PayCostCommand(request.Id, "RULE_REPLACEMENT", [enemies[sacrifices++]]));
                    }
                }
                else if (game.State.PendingCardChoice is { } choice)
                {
                    Assert.Equal(source, Assert.Single(choice.LegalObjectIds));
                    if (++replacements == 2) await game.RestoreFromJournal();
                    await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow,
                        replacements == copyNumber ? [source] : []));
                }
                else if (game.State.PriorityPlayerId is { } priority)
                    await game.Act(priority, new PassPriorityCommand());
                else if (game.PromptFor("P1").EnabledActions().Contains(CommandTypes.OrderTriggers))
                {
                    var option = Assert.Single(game.PromptFor("P1").Candidates!, c => c.Action == CommandTypes.OrderTriggers);
                    var ids = JsonSerializer.SerializeToElement(option.Metadata).GetProperty("orderedTriggerIds")
                        .EnumerateArray().Select(t => t.GetString()!).ToArray();
                    await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: ids));
                }
                else
                {
                    Assert.Empty(game.State.StackItems);
                    Assert.Empty(game.State.TriggerQueue);
                    return;
                }
            }
            throw new InvalidOperationException("Unresolved token or death ability.");
        }
    }
}
