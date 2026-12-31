using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.ConformanceTests;

public sealed partial class SeriesWalk
{
    // Use the normal deck validation, packs, shuffle and opening draw. Fork at the first mulligan.
    public async Task<MatchState> Deal(bool limited)
    {
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var set = new[] { "OGN", "SFD", "RAD" }[seed / 2 % 3];
        var table = new SealedSubmittedOpeningTests.Run(seed: seed, options: limited
            ? MatchSessionOptions.ForSealed(set) : new(false, OfficialDeckFormat.ChinaStandard20260724));
        string[] players = ["P1", "P2"];
        foreach (var player in players) await table.Join(player);
        if (limited)
            await table.Act(table.Live.SnapshotFor("P1").Series!.PlayOrderChooserPlayerId!,
                new ChoosePlayOrderCommand(random.Next(2) == 0));
        foreach (var player in players)
        {
            var deck = limited
                ? await SealedSubmittedOpeningTests.Deck(table.State.PlayerSealedPools![player], false, false)
                : Constructed(catalog, player == "P1", includeStandby: true).Item1;
            var colors = catalog.Cards.Where(c => deck.MainDeck.Contains(c.CardNo)).SelectMany(c => c.CardColorList)
                .Where(t => !RuneTrait.IsNeutral(t)).Distinct().ToArray();
            var runes = colors.Select(t => catalog.Cards.First(c => SealedDeckRules.IsBasicRune(c)
                && c.CardColorList.Contains(t)).CardNo).ToArray();
            var mix = Enumerable.Range(0, 12).Select(i => runes[i % runes.Length]).ToArray();
            await table.Act(player, new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo,
                deck.MainDeck, mix, deck.Battlefields));
        }
        foreach (var player in players) await table.Act(player, new ReadyCommand());
        return table.State;
    }

    public async Task<GameCommand> NextForPair(MatchState state, ActionPromptDto prompt)
    {
        var player = prompt.PlayerId;
        var zones = state.PlayerZones[player];
        var actions = prompt.EnabledActions();
        if (actions.Contains(CommandTypes.Mulligan))
            return new MulliganCommand(zones.Hand.OrderBy(_ => random.Next()).Take(random.Next(2)).ToArray());
        if (state.PendingEffectPlay is not null && actions.Contains(CommandTypes.PlayCard))
        {
            foreach (var source in CoreRuleEngine.EffectPlaySources(state, player))
            foreach (var destination in CoreRuleEngine.EffectPlayDestinations(state, player))
            {
                var play = new PlayCardCommand(source, state.CardObjects[source].CardNo!, [], Destination: destination);
                if (await Legal(play)) return play;
            }
        }
        if ((actions.Contains(CommandTypes.PassPriority) || actions.Contains(CommandTypes.PassFocus))
            && actions.Contains(CommandTypes.PlayCard) && random.Next(2) == 0)
        {
            var response = TokenRecoveryWalkTests.Choose(state, prompt, random);
            if (response is PlayCardCommand or ActivateAbilityCommand && await Legal(response)) return response;
        }
        if (actions.Contains(CommandTypes.HideCard) && random.Next(3) != 0)
        {
            var rune = zones.Base.FirstOrDefault(id => state.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard));
            foreach (var id in zones.Hand.Where(id => StandbyRules.HasPrintedKeyword(state.CardObjects[id].CardNo)))
            foreach (var field in state.BattlefieldStates.Values.Where(f => f.ControllerId == player))
            {
                var hide = new HideCardCommand(id, state.CardObjects[id].CardNo!, "BATTLEFIELD:" + field.BattlefieldObjectId,
                    rune is null ? ["STANDBY_A"] : ["STANDBY_A", "RECYCLE_RUNE:" + rune]);
                if (await Legal(hide)) return hide;
            }
        }
        // The public action supports tapping a group. Avoid spending most steps on single runes.
        if (actions.Contains(CommandTypes.EndTurn) && actions.Contains(CommandTypes.TapRune))
        {
            var ids = prompt.Candidates!.First(c => c.Enabled && c.Action == CommandTypes.TapRune)
                .Sources!.Select(c => c.Id).ToArray();
            if (ids.Length > 1) return new TapRuneCommand(ids[0], ids);
        }
        return await Next(state, prompt);

        async Task<bool> Legal(GameCommand choice) => (await new CoreRuleEngine().ResolveAsync(
            state, new("walk", player, choice.CmdType), choice, default)).Accepted;
    }

    public static MatchSession ResumePair(MatchState state, TimeProvider time, MatchClockDto? clock) =>
        MatchSession.CreateDevelopmentResume(state, new CoreRuleEngine(), NoopMatchJournal.Instance,
            NoopMatchPlayerStore.Instance, time, clock);

    public static bool Hidden(MatchState state, string id, string viewer) =>
        !CoreRuleEngine.IsPubliclyRevealedHandCard(state, id) && !CoreRuleEngine.IsPubliclyRevealedDeckCard(state, id)
        && !CoreRuleEngine.CanViewObservedDeckCard(state, id, viewer)
        && (!state.CardObjects[id].IsFaceDown || !CoreRuleEngine.CanInspectFaceDown(state, id, viewer));

    public static HashSet<string> Reveals(IReadOnlyList<GameEvent> events) =>
        events.SelectMany(GameEventObjectRefProjector.PublicReveals).ToHashSet();

    public static bool Standby(string? cardNo) => StandbyRules.HasPrintedKeyword(cardNo);
    public static string PrintedHash(string? cardNo) => StandbyRules.TextHash(cardNo);
    // Borrowed/native exhaust handles contain a hash of the text instance. Match its
    // producer instead of interpreting either the opaque handle or the list position.
    public static Dictionary<string, object> ExhaustSkills(MatchState state, string player, string source)
    {
        if (!state.CardObjects.TryGetValue(source, out var card)) return [];
        return BorrowedExhaustRules.Abilities(state, player, card).ToDictionary(a => a.Id,
            a => (object)new { a.Donor.ObjectId, a.BorrowerText, a.DonorText, a.Spec.Index, a.BattlefieldSource, a.GrantOrigin });
    }

    public static MatchState Ordered(MatchState state) => state.InCommandOrder();
}
