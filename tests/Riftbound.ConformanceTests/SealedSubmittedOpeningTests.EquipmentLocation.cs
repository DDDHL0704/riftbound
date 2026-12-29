using System.Text.Json;
using System.Text.Json.Nodes;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class SealedSubmittedOpeningTests
{
    [Fact]
    public async Task AnimatedMysteriousWeaponKeepsItsActivationOnTheBattlefield()
    {
        const string alice = "alice", bob = "bob";
        const string legend = "RAD·145/167", weapon = "OGN·023/298", unit = "OGN·013/298";
        // Seed 75 opens both the weapon and the legend under the original pack configuration.
        var options = MatchSessionOptions.ForSealed([new("OGN", 6), new("RAD", 6)]) with { SealedConfigurationVersion = 1 };
        var run = new Run(seed: 75, options: options);
        await run.Join(alice);
        await run.Join(bob);
        var chooser = run.Live.SnapshotFor(alice).Series!.PlayOrderChooserPlayerId!;
        await Act(chooser, new ChoosePlayOrderCommand(chooser == alice));

        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var owned = run.State.PlayerSealedPools![alice].Pool;
        string[] traits = ["colorless", RuneTrait.Green, RuneTrait.Blue, RuneTrait.Red];
        var main = catalog.Cards.Where(card => owned.ContainsKey(card.CardNo)
                && card.CardColorList.All(traits.Contains)
                && card.CardCategoryName is "单位" or "英雄单位" or "法术" or "装备")
            .OrderBy(card => card.CardNo == weapon ? 0 : card.CardNo == unit ? 1 : 2)
            .ThenBy(card => card.CardNo, StringComparer.Ordinal)
            .SelectMany(card => Enumerable.Repeat(card.CardNo, owned[card.CardNo])).Take(25).ToArray();
        var rune = catalog.Cards.First(card => SealedDeckRules.IsBasicRune(card)
            && card.CardColorList.Contains(RuneTrait.Green));
        var deck = new OfficialDecklist(legend, "", main, Enumerable.Repeat(rune.CardNo, 12).ToArray(),
            Enumerable.Repeat(SealedDeckRules.BlankBattlefieldCardNo, 3).ToArray());
        await Act(alice, Command(deck));
        await Act(bob, Command(await Deck(run.State.PlayerSealedPools[bob], false, false)));
        await Act(alice, new ReadyCommand());
        await Act(bob, new ReadyCommand());
        Assert.Equal(alice, run.State.TurnPlayerId);
        await Act(alice, new MulliganCommand([]));
        await Act(bob, new MulliganCommand([]));

        for (var round = 0; round < 19 && (InHand(weapon) is null || InHand(unit) is null || Runes().Length < 4); round++)
            await EndRound();
        var source = Assert.IsType<string>(InHand(weapon));
        var target = Assert.IsType<string>(InHand(unit));
        await Play(new PlayCardCommand(target, unit, [], Destination: "BASE"), 2);
        await Play(new PlayCardCommand(source, weapon, []), 2);
        Assert.Contains(source, run.State.PlayerZones[alice].Base);
        await EndRound();

        var animate = Assert.IsType<PendingCardChoiceState>(run.State.PendingCardChoice);
        Assert.Equal(Assert.Single(run.State.PlayerZones[alice].LegendZone), animate.SourceObjectId);
        await Act(alice, new ChooseCardsCommand(animate.ChoiceId, animate.ChoiceWindow, [source]));
        var payment = Assert.IsType<PendingPaymentState>(run.State.PendingPayment);
        Assert.Equal(1, payment.ManaCost);
        await Act(alice, new TapRuneCommand(Runes()[0]));
        await Act(alice, new PayCostCommand(payment.PaymentId, payment.PaymentWindow, ["PAY"]));
        await PassResponses();
        Assert.NotNull(run.State.CardObjects[source].LegendEquipmentUnit);

        var field = Assert.Single(run.State.PlayerZones[alice].Battlefields,
            id => run.State.CardObjects[id].CardNo == SealedDeckRules.BlankBattlefieldCardNo);
        await Act(alice, new MoveUnitCommand(source, "BASE", $"BATTLEFIELD:{field}"));
        while (run.State.FocusPlayerId is { } focus)
            await Act(focus, new PassFocusCommand());
        await PassResponses();
        Assert.Equal(field, run.State.ObjectLocations[source].BattlefieldObjectId);
        Assert.True(run.State.CardObjects[source].IsExhausted);
        await EndRound();

        if (run.State.PendingCardChoice is { } renew)
            await Act(alice, new ChooseCardsCommand(renew.ChoiceId, renew.ChoiceWindow, []));
        Assert.False(run.State.CardObjects[source].IsExhausted);
        Assert.Contains(target, run.State.PlayerZones[alice].Base);
        var discard = run.State.PlayerZones[alice].Hand[0];
        var ability = P4ActivatedAbilityCatalog.MysteriousWeaponRecallAbilityId;
        await Act(alice, new ActivateAbilityCommand(source, ability, [target], [$"DISCARD_HAND_CARD:{discard}"]));
        Assert.True(run.State.CardObjects[source].IsExhausted);
        Assert.Contains(discard, run.State.PlayerZones[alice].Graveyard);
        await PassResponses();
        Assert.Equal(field, run.State.ObjectLocations[source].BattlefieldObjectId);
        Assert.Single(run.State.UntilEndOfTurnEffects,
            effect => effect.StartsWith(CoreRuleEngine.ActivatedPaidRecallGrantPrefix, StringComparison.Ordinal));
        await run.Cold();

        string? InHand(string no) => run.State.PlayerZones[alice].Hand
            .FirstOrDefault(id => run.State.CardObjects[id].CardNo == no);

        string[] Runes() => run.State.PlayerZones[alice].Base.Where(id =>
            run.State.CardObjects[id] is { IsExhausted: false } card && card.Tags.Contains(CardObjectTags.RuneCard)).ToArray();

        async Task Act(string player, GameCommand command)
        {
            var prompt = run.Live.PromptFor(player);
            Assert.Contains(command.CmdType, prompt.EnabledActions());
            var raw = command is SubmitDeckCommand submission ? NullableRoles(submission) : Raw(command);
            var body = JsonNode.Parse(raw.GetRawText())!.AsObject();
            body["promptId"] = prompt.PromptId;
            body["snapshotTick"] = JsonSerializer.SerializeToNode(prompt.SnapshotTick);
            await run.Act(player, command, JsonSerializer.SerializeToElement(body, Json));
        }

        async Task Play(PlayCardCommand command, int mana)
        {
            command = command with { OptionalCosts = Runes().Take(mana).Select(id => $"TAP_RUNE:{id}").ToArray() };
            var prompt = run.Live.PromptFor(alice);
            var quote = await run.Live.PreviewPlayCardAsync(alice,
                new($"quote-{command.SourceObjectId}", prompt.PromptId!, prompt.SnapshotTick!.Value, command), default);
            Assert.True(quote.CanPay, quote.Message);
            await Act(alice, command);
            await PassResponses();
        }

        async Task PassResponses()
        {
            while (run.State.PriorityPlayerId is { } priority)
                await Act(priority, new PassPriorityCommand());
        }

        async Task EndRound()
        {
            await Act(alice, new EndTurnCommand());
            await Act(bob, new EndTurnCommand());
        }
    }
}
