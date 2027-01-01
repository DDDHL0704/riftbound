using Riftbound.Contracts;
using Riftbound.Engine;

internal sealed partial class RuleAudit
{
    private readonly List<(string Controller, CardObjectState Source, bool SpellsOnly)> playBans = [];
    private readonly Dictionary<string,int> ownTurns = [];
    private readonly HashSet<(string Player, string Field)> conqueredThisTurn = [];

    private sealed record Option(string Action, string Source, IEnumerable<string> Destinations,
        IEnumerable<string> Targets, bool Granted = false);

    // Use the board at declaration, even if the payment removes the restriction.
    private void CheckSubmission(GameCommand command, ResolutionResult result)
    {
        if (!result.Accepted) return;
        Option? choice = command switch
        {
            PlayCardCommand c => new(c.CmdType, c.SourceObjectId, [c.Destination], c.TargetObjectIds),
            RevealCardCommand c => new(c.CmdType, c.SourceObjectId, [c.Destination], c.TargetObjectIds),
            ActivateAbilityCommand c => new(c.CmdType, c.SourceObjectId, [], c.TargetObjectIds, c.AbilityInstanceId != null),
            LegendActCommand c => new(c.CmdType, c.SourceObjectId, [], c.TargetObjectIds),
            _ => null
        };
        if (choice != null) Restrictions(before, actor, [choice], "accepted");
        if (command is MoveUnitCommand move)
            Restrictions(before, actor, (move.SourceObjectIds ?? []).Append(move.SourceObjectId).Distinct()
                .Select(id => new Option(move.CmdType, id, [move.Destination], [])).ToArray(), "accepted");
    }

    private void CheckOffers(ResolutionResult result)
    {
        foreach (var e in events)
        {
            if (e.Kind == "TURN_START_BEGAN" && Text(e,"turnPlayerId") is { } player)
            {
                playBans.Clear();
                conqueredThisTurn.Clear();
                ownTurns[player] = ownTurns.GetValueOrDefault(player) + 1;
            }
            if (e.Kind == "TURN_END_CLEANUP_STARTED") playBans.Clear();
            if (e.Kind == "STACK_ITEM_RESOLVED"
                && before.StackItems.FirstOrDefault(i => i.StackItemId == Text(e,"stackItemId")) is { } item
                && before.CardObjects.TryGetValue(item.SourceObjectId, out var card))
            {
                var text = Printed(card);
                if (item.SourceConfirmed && text.Contains("对手本回合内不能打出卡牌"))
                    playBans.Add((item.ControllerId, card, false));
                if (text.Contains("对手在本回合内无法打出法术") && after.CardPlays.Resolved.Any(p => p.PlayId == item.StackItemId))
                    playBans.Add((item.ControllerId, card, true));
            }
            if (e.Kind == "BATTLEFIELD_CONQUERED" && Text(e,"playerId") is { } p && Text(e,"battlefieldObjectId") is { } field)
                conqueredThisTurn.Add((p,field));
        }
        if (!ReferenceEquals(result.State, after) || after.PendingRuleChoice != null) return;
        foreach (var prompt in result.Prompts.Values.Where(p => p.Actionable))
            Restrictions(after, prompt.PlayerId, Options(prompt).ToArray(), "prompt");
    }

    private static IEnumerable<Option> Options(ActionPromptDto prompt)
    {
        foreach (var c in prompt.Candidates ?? [])
        {
            if (!c.Enabled || c.Action is not ("MOVE_UNIT" or "ACTIVATE_ABILITY" or "PLAY_CARD" or "REVEAL_CARD" or "LEGEND_ACT")
                || c.Metadata?.GetValueOrDefault("sourceRequirements") is not IEnumerable<IReadOnlyDictionary<string,object?>> rows)
                continue;
            foreach (var row in rows)
            {
                if (row.GetValueOrDefault("sourceObjectId") is not string id || row.GetValueOrDefault("composable") is false) continue;
                var places = row.GetValueOrDefault("destinationChoices") as IEnumerable<ActionPromptChoiceDto> ?? [];
                var targets = row.GetValueOrDefault("targetChoicesByIndex") switch
                {
                    IReadOnlyDictionary<string,object?> map => map.Values.OfType<IEnumerable<ActionPromptChoiceDto>>().SelectMany(x => x),
                    IReadOnlyDictionary<string,IReadOnlyList<ActionPromptChoiceDto>> map => map.Values.SelectMany(x => x),
                    _ => Enumerable.Empty<ActionPromptChoiceDto>()
                };
                yield return new(c.Action, id, places.Select(x => x.Id), targets.Select(x => x.Id),
                    row.GetValueOrDefault("abilityInstanceId") != null);
            }
        }
    }

    private void Restrictions(MatchState state, string player, Option[] options, string surface)
    {
        if (options.Length == 0) return;
        void Exclude(CardObjectState rule, string kind, bool offered)
        {
            CountCard("restrict/" + surface, rule.CardNo);
            Check("restrict/" + surface + "/" + kind, !offered, rule.CardNo ?? "");
        }

        var board = Board(state).ToArray();
        var sites = Fields(state).Select(id => state.CardObjects[id]).ToArray();
        var targeted = new HashSet<string>();
        foreach (var o in options)
        {
            if (!state.CardObjects.TryGetValue(o.Source, out var source)) continue;
            var text = Printed(source);
            var at = Field(state, source);
            if (o.Action == "MOVE_UNIT")
            {
                // CN 450, 457–458. Recall is not a move back to base.
                var home = o.Destinations.Contains("BASE");
                if (text.Contains("我无法移动到基地")) Exclude(source, "home", home);
                foreach (var c in board.Where(c => Printed(c).Contains("所有单位无法移动到基地"))) Exclude(c, "home", home);
                if (at != null && Printed(state.CardObjects[at]).Contains("单位无法从此处移动到基地"))
                    Exclude(state.CardObjects[at], "home", home);
                continue;
            }
            if (o.Action is "PLAY_CARD" or "REVEAL_CARD")
            {
                if (source.IsFaceDown && at != null)
                    foreach (var c in board.Where(c => c.ControllerId != player && Field(state,c) == at
                        && Printed(c).Contains("无法在此处被翻开打出"))) Exclude(c,"reveal",true);
                if (!cards.TryGetValue(source.CardNo ?? "", out var face)) continue;
                foreach (var ban in playBans.Where(b => b.Controller != player))
                    Exclude(ban.Source, "turn", !ban.SpellsOnly || IsSpell(face));
                // CN 356.2.a: an ordinary play needs a payer. An instructed play may be declined.
                if (state.PendingEffectPlay == null && text.Contains("作为打出") && text.Contains("的额外费用"))
                {
                    if (text.Contains("你必须摧毁一名友方单位"))
                        Exclude(source, "sacrifice", !board.Any(u => Unit(u) && u.ControllerId == player));
                    if (text.Contains("你必须将一件友方装备返回"))
                        Exclude(source, "return", !board.Any(u => u.ControllerId == player && u.Tags.Contains("CARD_TYPE:EQUIPMENT")));
                }
                if (IsUnit(face))
                {
                    foreach (var jailer in board.Where(c => c.ControllerId != player && Field(state,c) != null
                        && Printed(c).Contains("对手只能把单位打到自己的基地")))
                        Exclude(jailer, "baseOnly", source.IsFaceDown || o.Destinations.Any(d => d != "" && d != "BASE"));
                    foreach (var site in sites.Where(s => Printed(s).Contains("单位无法被打出到此处")))
                        Exclude(site,"site", o.Destinations.Any(d => d == site.ObjectId || d == "BATTLEFIELD:" + site.ObjectId)
                            || source.IsFaceDown && at == site.ObjectId);
                    if (text.Contains("无法在你的第一、第二或第三个回合中被打出") && ownTurns.TryGetValue(player, out var n))
                        Exclude(source,"early",n <= 3);
                    if (text.Contains("只能将我打出到你本回合征服的战场上"))
                        foreach (var dest in o.Destinations.Where(d => d.Length != 0 && d != "BATTLEFIELD"))
                            Exclude(source,"conquer",!conqueredThisTurn.Contains((player,dest.Replace("BATTLEFIELD:",""))));
                }
                if (!IsSpell(face)) continue;
            }
            targeted.UnionWith(o.Targets);
        }

        foreach (var c in board.Where(Unit))
        {
            var text = Printed(c);
            if (c.ControllerId == player)
            {
                if (Field(state,c) == null && (text.Contains("我必须位于战场") || text.Contains("只有我位于战场时，才能使用我的技能")))
                    Exclude(c, "ability", options.Any(o => o.Action == "ACTIVATE_ABILITY" && o.Source == c.ObjectId && !o.Granted));
                continue;
            }
            // CN 355.6–9: check explicit targets, not untargeted effects covering a whole battlefield.
            if (text.Contains("敌方法术和技能无法将我选作目标") ||
                text.Contains("我无法被敌方法术和技能选作目标")
                && (!text.Contains("除非我处于战斗中") || !c.IsAttacking && !c.IsDefending)
                && (!text.Contains("{{等级16>}}") || state.PlayerExperience.GetValueOrDefault(c.ControllerId!) >= 16))
                Exclude(c, "target", targeted.Contains(c.ObjectId));
            if (text.Contains("此处战力低于我的单位无法被敌方法术或技能选作目标")
                && calculated.TryGetValue(c.ObjectId, out var limit))
                foreach (var ally in board.Where(u => Unit(u) && u.ControllerId == c.ControllerId && SamePlace(state,c,u)
                    && calculated.TryGetValue(u.ObjectId, out var value) && value < limit))
                    Exclude(c,"lower",targeted.Contains(ally.ObjectId));
        }
    }
}
