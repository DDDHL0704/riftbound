using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using Riftbound.Contracts;

namespace Riftbound.CardCatalog;

public sealed record RuleTextParseResult(
    ParsedCostSpec Cost,
    IReadOnlyList<KeywordSpec> Keywords,
    IReadOnlyList<TargetSpec> Targets,
    IReadOnlyList<TriggerSpec> Triggers,
    IReadOnlyList<ReplacementSpec> Replacements,
    IReadOnlyList<ActivatedAbilitySpec> ActivatedAbilities,
    IReadOnlyList<StaticAbilitySpec> StaticAbilities,
    IReadOnlyList<StaticAuraSpec> StaticAuras,
    IReadOnlyList<EffectPhraseSpec> Effects);

public static class RuleTextParser
{
    public static RuleTextParseResult Parse(OfficialCard card)
    {
        var text = card.CardEffect ?? string.Empty;
        var keywords = KeywordParser.Parse(text, card.Tag);
        var effects = EffectPhraseParser.Parse(text);
        return new RuleTextParseResult(
            CostParser.Parse(card, keywords),
            keywords,
            TargetParser.Parse(text),
            TriggerParser.Parse(text),
            ReplacementParser.Parse(text),
            ActivatedAbilityParser.Parse(text),
            StaticAbilityParser.Parse(text, keywords),
            StaticAuraParser.Parse(text),
            effects);
    }
}

public static partial class KeywordParser
{
    private static readonly string[] KnownKeywords =
    [
        "迅捷",
        "反应",
        "急速",
        "强攻",
        "坚守",
        "缴械",
        "壁垒",
        "后排",
        "游走",
        "瞬息",
        "绝念",
        "预知",
        "狩猎",
        "等级",
        "鼓舞",
        "法盾",
        "待命",
        "回响",
        "流转",
        "伏击",
        "装配",
        "灵便",
        "百炼",
        "增益"
    ];

    public static IReadOnlyList<KeywordSpec> Parse(string text, string tag)
    {
        var results = new List<KeywordSpec>();
        var haystacks = new[] { text ?? string.Empty, tag ?? string.Empty };
        foreach (var haystack in haystacks)
        {
            foreach (Match match in BracedTokenRegex().Matches(haystack))
            {
                AddKeyword(results, match.Groups["token"].Value);
            }

            foreach (var keyword in KnownKeywords)
            {
                if (haystack.Contains(keyword, StringComparison.Ordinal))
                {
                    AddKeyword(results, keyword);
                }
            }
        }

        return results
            .GroupBy(keyword => $"{keyword.Keyword}\n{keyword.RawText}", StringComparer.Ordinal)
            .Select(group => group.First())
            .OrderBy(keyword => keyword.Keyword, StringComparer.Ordinal)
            .ThenBy(keyword => keyword.RawText, StringComparer.Ordinal)
            .ToArray();
    }

    private static void AddKeyword(List<KeywordSpec> results, string rawToken)
    {
        var normalized = rawToken
            .Replace(">", string.Empty, StringComparison.Ordinal)
            .Trim();
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return;
        }

        foreach (var keyword in KnownKeywords)
        {
            if (!normalized.StartsWith(keyword, StringComparison.Ordinal))
            {
                continue;
            }

            var value = normalized[keyword.Length..].Trim();
            results.Add(new KeywordSpec(
                keyword,
                normalized,
                string.IsNullOrWhiteSpace(value) ? null : value));
            return;
        }
    }

    [GeneratedRegex(@"\{\{(?<token>[^}]+)\}\}")]
    private static partial Regex BracedTokenRegex();
}

public static partial class CostParser
{
    public static ParsedCostSpec Parse(OfficialCard card, IReadOnlyList<KeywordSpec> keywords)
    {
        var text = card.CardEffect ?? string.Empty;
        var additionalCosts = new List<string>();
        var optionalCosts = new List<string>();

        foreach (var keyword in keywords.Where(keyword => string.Equals(keyword.Keyword, "回响", StringComparison.Ordinal)))
        {
            optionalCosts.Add(string.IsNullOrWhiteSpace(keyword.Value)
                ? "echo"
                : $"echo:{keyword.Value}");
        }

        foreach (Match match in ExtraPayRegex().Matches(text))
        {
            optionalCosts.Add($"extra-pay:{match.Groups["cost"].Value.Trim()}");
        }

        if (text.Contains("额外费用", StringComparison.Ordinal))
        {
            optionalCosts.Add("optional-additional-cost");
        }

        if (text.Contains("{{横置}}", StringComparison.Ordinal))
        {
            additionalCosts.Add("exhaust");
        }

        if (text.Contains("摧毁此牌", StringComparison.Ordinal))
        {
            additionalCosts.Add("destroy-this-card");
        }

        if (text.Contains("弃置", StringComparison.Ordinal))
        {
            additionalCosts.Add("discard-card");
        }

        foreach (Match match in ExperiencePayRegex().Matches(text))
        {
            optionalCosts.Add($"experience:{match.Groups["amount"].Value.Trim()}");
        }

        return new ParsedCostSpec(
            card.Energy,
            card.ReturnEnergy,
            null,
            additionalCosts.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(),
            optionalCosts.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray());
    }

    [GeneratedRegex(@"额外支付\{\{(?<cost>[^}]+)\}\}")]
    private static partial Regex ExtraPayRegex();

    [GeneratedRegex(@"支付(?<amount>[0-9一二三四五六七八九十]+)点?经验")]
    private static partial Regex ExperiencePayRegex();
}

public static partial class TargetParser
{
    public static IReadOnlyList<TargetSpec> Parse(string text)
    {
        return SplitRulesText(text)
            .Where(segment => segment.Contains("选择", StringComparison.Ordinal)
                || segment.Contains("一名", StringComparison.Ordinal)
                || segment.Contains("一件", StringComparison.Ordinal)
                || segment.Contains("一个", StringComparison.Ordinal)
                || segment.Contains("所有", StringComparison.Ordinal)
                || segment.Contains("至多", StringComparison.Ordinal)
                || segment.Contains("最多", StringComparison.Ordinal))
            .Select(ToTargetSpec)
            .GroupBy(target => $"{target.Scope}\n{target.Text}", StringComparer.Ordinal)
            .Select(group => group.First())
            .ToArray();
    }

    private static TargetSpec ToTargetSpec(string segment)
    {
        var scope = DetermineScope(segment);
        var optional = segment.Contains("可以选择", StringComparison.Ordinal)
            || segment.Contains("至多", StringComparison.Ordinal)
            || segment.Contains("最多", StringComparison.Ordinal);
        var max = DetermineCount(segment);
        var min = optional ? 0 : Math.Min(1, max ?? 1);
        if (segment.Contains("所有", StringComparison.Ordinal))
        {
            min = 0;
            max = null;
        }

        return new TargetSpec(scope, min, max, segment, optional);
    }

    private static string DetermineScope(string segment)
    {
        if (segment.Contains("法术", StringComparison.Ordinal))
        {
            return "stack-spell";
        }

        if (segment.Contains("装备", StringComparison.Ordinal))
        {
            return "equipment";
        }

        if (segment.Contains("手牌", StringComparison.Ordinal))
        {
            return "hand-card";
        }

        if (segment.Contains("废牌堆", StringComparison.Ordinal))
        {
            return "graveyard-card";
        }

        if (segment.Contains("主牌堆", StringComparison.Ordinal))
        {
            return "main-deck-card";
        }

        if (segment.Contains("战场", StringComparison.Ordinal))
        {
            return segment.Contains("单位", StringComparison.Ordinal) ? "battlefield-unit" : "battlefield-object";
        }

        if (segment.Contains("单位", StringComparison.Ordinal))
        {
            return "unit";
        }

        if (segment.Contains("玩家", StringComparison.Ordinal))
        {
            return "player";
        }

        return "object";
    }

    private static int? DetermineCount(string segment)
    {
        if (segment.Contains("所有", StringComparison.Ordinal))
        {
            return null;
        }

        var match = CountRegex().Match(segment);
        if (!match.Success)
        {
            return 1;
        }

        return ParseChineseNumber(match.Groups["count"].Value);
    }

    internal static int ParseChineseNumber(string raw)
    {
        if (int.TryParse(raw, out var numeric))
        {
            return numeric;
        }

        return raw switch
        {
            "一" => 1,
            "两" => 2,
            "二" => 2,
            "三" => 3,
            "四" => 4,
            "五" => 5,
            "六" => 6,
            "七" => 7,
            "八" => 8,
            "九" => 9,
            "十" => 10,
            _ => 1
        };
    }

    [GeneratedRegex(@"(?:至多|最多)?(?<count>[0-9一两二三四五六七八九十]+)(?:名|件|个|张|枚)")]
    private static partial Regex CountRegex();

    internal static IReadOnlyList<string> SplitRulesText(string? text)
    {
        return (text ?? string.Empty)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split(['\n', '。', '；', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(segment => !string.IsNullOrWhiteSpace(segment))
            .ToArray();
    }
}

public static class TriggerParser
{
    private const int PowerfulUnitPowerThreshold = 5;

    public static IReadOnlyList<TriggerSpec> Parse(string text)
    {
        var triggers = new List<TriggerSpec>();
        var battleDraw = RulePattern.Match(text,
            @"(?:^|\r?\n)\s*(?<clause>(?:每)?当我赢得(?:一场)?战斗时，抽(?<count>[0-9一两二三四五六七八九十]+)张牌。)(?:（[^）]*）)?(?=\s*(?:\r?\n|$))",
            RegexOptions.CultureInvariant);
        if (battleDraw.Success && ParseChineseNumber(battleDraw.Groups["count"].Value) is > 0 and var battleDrawCount)
            triggers.Add(new(TriggerKinds.UnitBattleWinDraw, TriggerTimings.UnitBattleWon,
                battleDraw.Groups["clause"].Value, TargetScope: TriggerTargetScopes.SourceUnit, DrawCount: battleDrawCount));
        var battleGold = RulePattern.Match(text,
            @"(?:^|\r?\n)\s*(?<clause>(?:每)?当我赢得(?:一场)?战斗时，打出(?<count>[0-9一两二三四五六七八九十]+)个休眠的[“「]?金币[”」]?装备指示物。)(?:（[^）]*）)?(?=\s*(?:\r?\n|$))",
            RegexOptions.CultureInvariant);
        if (battleGold.Success && ParseChineseNumber(battleGold.Groups["count"].Value) is > 0 and var battleGoldCount)
            triggers.Add(new(TriggerKinds.UnitBattleWinCreateDormantGold, TriggerTimings.UnitBattleWon,
                battleGold.Groups["clause"].Value, TargetScope: TriggerTargetScopes.SourceUnit,
                CreatedTokenCount: battleGoldCount, CreatedTokenName: "金币",
                CreatedTokenDestination: TriggerZones.Base, CreatedTokenExhausted: true));

        var enemyBatchReady = RulePattern.Match(text,
            @"(?:^|\r?\n)\s*(?<clause>当任意数量的敌方单位被摧毁时，让我变为活跃状态。?)(?=\s*(?:\r?\n|$))", RegexOptions.CultureInvariant);
        if (enemyBatchReady.Success)
            triggers.Add(new(TriggerKinds.SourceEnemyBatchDestroyedReady, TriggerTimings.UnitDestroyed,
                enemyBatchReady.Groups["clause"].Value, TargetScope: TriggerTargetScopes.EnemyDestroyedUnit, ReadiesSource: true));
        var battlefieldEnemyGold = RulePattern.Match(text,
            @"(?:^|\r?\n)\s*(?<clause>每回合限一次，如果我位于战场上，当一名敌方单位被摧毁时，打出一个休眠的[“「]?金币[”」]?装备指示物。?)(?:（[^）]*）)?(?=\s*(?:\r?\n|$))", RegexOptions.CultureInvariant);
        if (battlefieldEnemyGold.Success)
            triggers.Add(new(TriggerKinds.SourceBattlefieldEnemyDestroyedOnceGold, TriggerTimings.UnitDestroyed,
                battlefieldEnemyGold.Groups["clause"].Value, TargetScope: TriggerTargetScopes.EnemyDestroyedUnit,
                OncePerTurn: true, CreatedTokenCount: 1, CreatedTokenName: "金币",
                CreatedTokenDestination: TriggerZones.Base, CreatedTokenExhausted: true, RequiresSourceBattlefieldAtTrigger: true));

        var cardPlayDraw = RulePattern.Match(text,
            @"(?:^|\n)\s*当你打出一张卡牌时，抽(?<draw>[0-9一两二三四五六七八九十]+)张牌。(?=\s*(?:\n|$))",
            RegexOptions.CultureInvariant);
        if (cardPlayDraw.Success && ParseChineseNumber(cardPlayDraw.Groups["draw"].Value) is > 0 and var playDrawCount)
            triggers.Add(new(TriggerKinds.ControllerCardPlayDraw, "CARD_PLAY_COMPLETED", cardPlayDraw.Value.Trim(),
                "Draw after this controller successfully completes a card play, regardless of its origin zone.",
                DrawCount: playDrawCount));
        var drawHandThreshold = RulePattern.Match(text,
            @"(?:^|\n)\s*当你抽至少(?<draw>[0-9一两二三四五六七八九十]+)张牌且有至少(?<hand>[0-9一两二三四五六七八九十]+)张其他手牌时，弃置你的手牌、摧毁此牌、并选择一名对手。该对手获得(?<score>[0-9一两二三四五六七八九十]+)分。(?=\s*(?:\n|$))",
            RegexOptions.CultureInvariant);
        if (drawHandThreshold.Success
            && ParseChineseNumber(drawHandThreshold.Groups["draw"].Value) is > 0 and var minimumDraw
            && ParseChineseNumber(drawHandThreshold.Groups["hand"].Value) is > 0 and var minimumOtherHand
            && ParseChineseNumber(drawHandThreshold.Groups["score"].Value) is > 0 and var opponentScore)
            triggers.Add(new(TriggerKinds.ControllerDrawHandThresholdDiscardDestroyScore, "CARDS_DRAWN", drawHandThreshold.Value.Trim(),
                "Capture the draw and other-hand condition at the draw instruction; resolve discard, source destruction and opponent scoring later.",
                TargetScope: TriggerTargetScopes.OpponentPlayer, DiscardSourceZone: TriggerZones.Hand,
                DiscardDestinationZone: TriggerZones.Graveyard, DestroyCount: 1, ScoreAmount: opponentScore,
                MinimumDrawCount: minimumDraw, MinimumOtherHandCount: minimumOtherHand,
                DiscardsAllControllerHand: true, DestroysSource: true));
        var defendBulwark = RulePattern.Match(text,
            @"当你在此处防守时，选择此处你控制的一名单位。在本次战斗中给予其\{\{壁垒\}\}",
            RegexOptions.CultureInvariant);
        if (defendBulwark.Success) triggers.Add(ToTriggerSpec(defendBulwark.Value));
        var heldInsight = RulePattern.Match(text, @"当你打出我时[，,]\s*或当我据守一处战场时[，,]\s*\{\{洞察(?<count>[0-9一两二三四五六七八九十]+)\}\}", RegexOptions.CultureInvariant);
        if (heldInsight.Success)
            triggers.Add(new(TriggerKinds.UnitBattlefieldHeldInsight, TriggerTimings.BattlefieldHeld, heldInsight.Value,
                RevealCount: ParseChineseNumber(heldInsight.Groups["count"].Value)));
        var lastBreathDeckPlay = RulePattern.Match(text, @"\{\{绝念>?\}\}\s*[—-]?\s*放逐你主牌堆顶部的一张牌[。.]\s*你可以选择将其打出[，,]\s*无视其法力费用", RegexOptions.CultureInvariant);
        if (lastBreathDeckPlay.Success)
            triggers.Add(new(TriggerKinds.UnitLastBreathBanishDeckTopPlay, TriggerTimings.UnitDestroyed, lastBreathDeckPlay.Value,
                BanishCount: 1, PlayCount: 1, PlayOriginZone: "BANISHED", IgnorePlayManaCost: true, PayPlayPowerCosts: true, Optional: true));
        var equipmentDeath = RulePattern.Match(text, @"当战场上的一件友方装备被摧毁时[，,]\s*你可以选择支付\{\{(?<mana>[0-9一两二三四五六七八九十]+)\}\}[，,]\s*以此让其返回其所属的手牌", RegexOptions.CultureInvariant);
        if (equipmentDeath.Success)
            triggers.Add(new(TriggerKinds.UnitFriendlyBattlefieldEquipmentDestroyedReturnHand, "EQUIPMENT_DESTROYED", equipmentDeath.Value,
                ManaCost: ParseChineseNumber(equipmentDeath.Groups["mana"].Value), Optional: true, ReturnCount: 1,
                ReturnOriginZone: "GRAVEYARD", ReturnDestinationZone: "HAND"));
        var localLastBreath = RulePattern.Match(text, @"\{\{绝念>?\}\}\s*你可以选择摧毁此处的一个单位或装备", RegexOptions.CultureInvariant);
        if (localLastBreath.Success)
            triggers.Add(new(TriggerKinds.UnitLastBreathDestroyPermanentHere, TriggerTimings.UnitDestroyed,
                localLastBreath.Value, TargetScope: TriggerTargetScopes.UnitOrEquipmentOnField, DestroyCount: 1, Optional: true));
        var attackWeaponDamage = RulePattern.Match(text,
            @"当我进攻时[，,]\s*选择此处的一名敌方单位[。.]\s*我身上每贴附一件武装[，,]\s*便对其造成(?<amount>[0-9一两二三四五六七八九十]+)点伤害[。.]?",
            RegexOptions.CultureInvariant);
        if (attackWeaponDamage.Success)
            triggers.Add(new(TriggerKinds.UnitAttackDamagePerAttachedWeapon, TriggerTimings.UnitAttack,
                attackWeaponDamage.Value, "Choose one local enemy on confirmation; deal one damage event scaled by attached weapons at resolution.",
                TargetScope: TriggerTargetScopes.EnemyUnitHere, DamageAmount: ParseChineseNumber(attackWeaponDamage.Groups["amount"].Value)));
        var paidStun = RulePattern.Match(text,
            @"当你打出我时[，,]\s*或当我进攻时[，,]\s*你可以选择支付\{\{(?<mana>[0-9一两二三四五六七八九十]+)\}\}[，,]\s*以此\{\{眩晕\}\}一名单位[。.]?",
            RegexOptions.CultureInvariant);
        if (paidStun.Success)
            triggers.Add(new(TriggerKinds.UnitPlayedOrAttacksOptionalPaidStun, TriggerTimings.SourceUnitPlayedOrAttack,
                paidStun.Value, "Confirm a unit target, then pay the optional mana and any target costs together before responses.",
                TargetScope: TriggerTargetScopes.AnyUnitOnField, ManaCost: ParseChineseNumber(paidStun.Groups["mana"].Value), Optional: true));
        var discardDestroy = RulePattern.Match(text,
            @"当你打出我时[，,]\s*或当我进攻时[，,]\s*你可以选择弃置一张手牌[，,]\s*以此摧毁一个单位或装备[。.]?",
            RegexOptions.CultureInvariant);
        if (discardDestroy.Success)
            triggers.Add(new(TriggerKinds.UnitPlayedOrAttacksOptionalDiscardDestroy, TriggerTimings.SourceUnitPlayedOrAttack,
                discardDestroy.Value, "Confirm a unit or equipment target and pay one hand-card discard before responses; destroy only on resolution.",
                TargetScope: TriggerTargetScopes.UnitOrEquipmentOnField, Optional: true,
                DiscardCount: 1, DiscardSourceZone: TriggerZones.Hand, DiscardDestinationZone: TriggerZones.Graveyard,
                DestroyCount: 1));
        var highCostReady = RulePattern.Match(text,
            @"当你打出一张法力费用不低于\{\{(?<mana>[0-9]+)\}\}的卡牌时，让我变为活跃状态。",
            RegexOptions.CultureInvariant);
        if (highCostReady.Success)
            triggers.Add(new(TriggerKinds.ControllerHighCostCardReadySelf, "CARD_PLAY_COMPLETED", highCostReady.Value,
                "After a card with the required printed mana cost finishes being played, ready this source on resolution.",
                TargetScope: TriggerTargetScopes.SourceUnit, MinimumCardMana: int.Parse(highCostReady.Groups["mana"].Value),
                ReadiesSource: true));
        var cardPlayBasePower = RulePattern.Match(text,
            @"当你打出一张卡牌时，你可以选择让我的基础战力在本回合内变为等同于该卡牌的法力费用。",
            RegexOptions.CultureInvariant);
        if (cardPlayBasePower.Success)
            triggers.Add(new(TriggerKinds.ControllerCardPlayBasePowerSource, "CARD_PLAY_COMPLETED", cardPlayBasePower.Value,
                "When this controller finishes playing a card, optionally set this source's base Might to that card's printed mana cost for this turn.",
                TargetScope: TriggerTargetScopes.SourceUnit, MinimumCardMana: 0, Optional: true));
        var highCostGraveyardPlay = RulePattern.Match(text,
            @"当你打出一张法力费用不低于\{\{(?<mana>[0-9]+)\}\}的卡牌时，你可以选择从你的废牌堆中以\{\{(?<playMana>[0-9]+)\}\}和(?<traits>(?:\{\{(?:红色|绿色|蓝色|橙色|紫色|黄色)\}\})+)的费用(?:将我打出|打出此牌)。",
            RegexOptions.CultureInvariant);
        if (!highCostGraveyardPlay.Success)
        {
            // Older source snapshots used the single yellow-symbol wording.
            highCostGraveyardPlay = RulePattern.Match(text,
                @"当你打出一张法力费用不低于\{\{(?<mana>[0-9]+)\}\}的卡牌时，你可以选择从你的废牌堆中以\{\{(?<trait>黄色)\}\}的费用(?:将我打出|打出此牌)。",
                RegexOptions.CultureInvariant);
        }
        if (highCostGraveyardPlay.Success)
        {
            var trait = highCostGraveyardPlay.Groups["trait"].Success
                ? highCostGraveyardPlay.Groups["trait"].Value
                : RulePattern.Match(highCostGraveyardPlay.Groups["traits"].Value, @"\{\{(?<trait>红色|绿色|蓝色|橙色|紫色|黄色)\}\}", RegexOptions.CultureInvariant).Groups["trait"].Value;
            var powerCost = highCostGraveyardPlay.Groups["traits"].Success
                ? RulePattern.Matches(highCostGraveyardPlay.Groups["traits"].Value, @"\{\{(?:红色|绿色|蓝色|橙色|紫色|黄色)\}\}", RegexOptions.CultureInvariant).Count
                : 1;
            var playMana = highCostGraveyardPlay.Groups["playMana"].Success
                ? int.Parse(highCostGraveyardPlay.Groups["playMana"].Value, CultureInfo.InvariantCulture)
                : 0;
            if (powerCost > 0 && TryParsePowerTrait(trait, out var powerTrait))
                triggers.Add(new(TriggerKinds.ControllerHighCostGraveyardPlaySource, "CARD_PLAY_COMPLETED", highCostGraveyardPlay.Value,
                    "When this controller finishes playing a card with the required printed mana cost, optionally pay the printed mana and colored power cost to play this source from its graveyard.",
                    TargetScope: TriggerTargetScopes.SourceUnit, MinimumCardMana: int.Parse(highCostGraveyardPlay.Groups["mana"].Value, CultureInfo.InvariantCulture),
                    ManaCost: playMana, PowerCost: powerCost, PowerCostTrait: powerTrait, PlayCount: 1, PlayOriginZone: TriggerZones.Graveyard,
                    PlayDestinationZone: TriggerZones.Stack, IgnorePlayManaCost: true, PayPlayPowerCosts: true, Optional: true));
        }
        var highCostRunes = RulePattern.Match(text,
            @"当你打出一个法力费用不低于\{\{(?<mana>[0-9]+)\}\}的单位、装备或主动技能时，你可以选择让我变为休眠状态，以此让最多(?<runes>[0-9一两二三四五六七八九十]+)枚符文变为活跃状态。",
            RegexOptions.CultureInvariant);
        if (highCostRunes.Success)
            triggers.Add(new(TriggerKinds.ControllerHighCostUnitEquipmentOrAbilityReadyRunes, "HIGH_COST_PLAY_COMPLETED", highCostRunes.Value,
                "When a unit, equipment or activated ability with at least the specified base mana cost is played, optionally exhaust the source to ready runes.",
                TargetScope: TriggerTargetScopes.AnyFieldRune, MinimumCardMana: int.Parse(highCostRunes.Groups["mana"].Value),
                RuneReadyCount: ParseChineseNumber(highCostRunes.Groups["runes"].Value), ExhaustsSource: true, Optional: true));
        var ownBanish = RulePattern.Match(text, @"当你放逐一张属于你的卡牌时，强化我。", RegexOptions.CultureInvariant);
        if (ownBanish.Success)
            triggers.Add(new(TriggerKinds.ControllerOwnedBanishEmpowerSource, "CARD_BANISHED", ownBanish.Value,
                "When this controller banishes a card they own, empower the source on resolution."));
        var opponentTurnPlay = RulePattern.Match(text, @"每当你在对手的回合内打出一张卡牌时，额外打出一名1\{\{S\}\}的“随从”到你的基地。", RegexOptions.CultureInvariant);
        if (opponentTurnPlay.Success)
            triggers.Add(new(TriggerKinds.ControllerOpponentTurnPlayCreateMinion, "CARD_PLAY_COMPLETED", opponentTurnPlay.Value,
                "When this controller completes a card play during an opponent turn, play a minion to their base."));
        var outsideHandPlay = RulePattern.Match(text, @"当你从你的手牌以外的位置打出一张卡牌时，强化我。", RegexOptions.CultureInvariant);
        if (outsideHandPlay.Success)
            triggers.Add(new(TriggerKinds.ControllerOutsideHandPlayEmpowerSource, "CARD_PLAY_COMPLETED", outsideHandPlay.Value,
                "When this controller completes a card play from outside their hand, empower the source."));
        var attackGraveyardBanish = RulePattern.Match(text,
            @"(?:^|\n)当我进攻时，你可以选择从你的废牌堆中放逐一名单位。\s*若如此做，则给予我在本回合内\{\{强攻(?<amount>[0-9]+)\}\}。",
            RegexOptions.CultureInvariant);
        if (attackGraveyardBanish.Success && int.TryParse(attackGraveyardBanish.Groups["amount"].Value, out var assault) && assault > 0)
            triggers.Add(new(TriggerKinds.UnitAttackBanishGraveyardUnitAssault, TriggerTimings.UnitAttack,
                attackGraveyardBanish.Value.TrimStart(), "Confirm an optional graveyard unit target; actual banishment grants the source Assault this turn.",
                TargetScope: TriggerTargetScopes.ControlledUnitInGraveyard, BanishCount: 1, Optional: true,
                GrantedKeyword: "强攻", KeywordBonus: assault, Duration: TriggerDurations.UntilEndOfTurn));
        var friendlyMoveFollow = RulePattern.Match(text,
            @"每当有友方单位从我的位置向别处移动时，我可以选择跟随它一起移动[。.]?", RegexOptions.CultureInvariant);
        if (friendlyMoveFollow.Success)
            triggers.Add(new(TriggerKinds.FriendlyUnitMovedFromHereMayFollow, TriggerTimings.UnitMoved,
                friendlyMoveFollow.Value, "After another friendly unit moves from here, the source may follow to that movement's destination.",
                TargetScope: TriggerTargetScopes.SourceUnit, Optional: true));
        triggers.AddRange(MovementOrdinalParser.Parse(text));
        var firstMoveReady = RulePattern.Match(text,
            @"(?:^|\n|\\n)每回合首次[：，,]\s*当我移动时，(?<optional>你可以选择)?让一个其他休眠的?物体变为活跃状态(?:（包括传奇和符文）)?。?(?=$|\n|\\n)", RegexOptions.CultureInvariant);
        if (firstMoveReady.Success)
            triggers.Add(new(TriggerKinds.UnitFirstMovementReadyOtherObject, TriggerTimings.UnitMoved,
                firstMoveReady.Value.TrimStart(), "The first movement each turn readies another exhausted object, including legends and runes.",
                TargetScope: TriggerTargetScopes.OtherExhaustedFieldObject, ObjectReadyCount: 1,
                MovementOrdinal: 1, OncePerTurn: true, Optional: firstMoveReady.Groups["optional"].Success));
        var firstMoveMill = RulePattern.Match(text,
            @"每回合首次，当我移动时，选择一名玩家。该玩家\{\{燃烧(?<count>[0-9一两二三四五六七八九十]+)\}\}。?", RegexOptions.CultureInvariant);
        if (firstMoveMill.Success)
            triggers.Add(new(TriggerKinds.UnitFirstMovementMillPlayer, TriggerTimings.UnitMoved, firstMoveMill.Value,
                TargetScope: TriggerTargetScopes.SourceUnit, MillCount: ParseChineseNumber(firstMoveMill.Groups["count"].Value), OncePerTurn: true));
        if (StandbyParser.DrawWhenControllerPlaysFromFaceDown(text) is { } standbyDraw)
            triggers.Add(new(TriggerKinds.ControllerFaceDownPlayDrawOutsideTurnDiscard, "CARD_PLAYED_FROM_FACE_DOWN", text,
                DrawCount: standbyDraw.DrawCount, DiscardCount: standbyDraw.OutsideTurnDiscardCount, OncePerTurn: standbyDraw.OncePerTurn));
        var movedAllPlayers = RulePattern.Match(text,
            @"当我移动到一处战场时，选择一个效果\s*—\s*-\s*每名玩家各弃置一张手牌。\s*-\s*每名玩家各抽一张牌。?", RegexOptions.CultureInvariant);
        if (movedAllPlayers.Success)
            triggers.Add(new(TriggerKinds.UnitMovedAllPlayersDrawOrDiscard, TriggerTimings.UnitMoved, movedAllPlayers.Value,
                TargetScope: TriggerTargetScopes.SourceUnit, DrawCount: 1, DiscardCount: 1, MovementDestinationZone: "BATTLEFIELD"));
        var otherEmpowered = RulePattern.Match(text, @"当你(?:为)?其他物体强化时，强化我。|当你强化其他物体时，强化我。", RegexOptions.CultureInvariant);
        if (otherEmpowered.Success)
            triggers.Add(new(TriggerKinds.ControllerEmpoweredOtherEmpowerSource, "OBJECT_EMPOWERED", otherEmpowered.Value,
                "When this controller empowers another object, the source becomes empowered on resolution."));
        var graveyardPlay = RulePattern.Match(text,
            @"当你使用法术摧毁一名单位时，你可以选择支付\{\{(?<mana>[0-9]+)\}\}和\{\{红色\}\}，以此从废牌堆中将我打出。",
            RegexOptions.CultureInvariant);
        if (graveyardPlay.Success)
            triggers.Add(new(TriggerKinds.UnitSpellDestroyPlayFromGraveyard, TriggerTimings.UnitDestroyed,
                graveyardPlay.Value, "Spell destruction earns optional leading payment and play from the captured graveyard incarnation.",
                ManaCost: int.Parse(graveyardPlay.Groups["mana"].Value, CultureInfo.InvariantCulture), PowerCost: 1,
                PowerCostTrait: "red", PlayCount: 1, PlayOriginZone: TriggerZones.Graveyard,
                PlayDestinationZone: TriggerZones.Stack, IgnorePlayManaCost: true, PayPlayPowerCosts: false, Optional: true));
        var turnDamageDestroy = RulePattern.Match(text, @"在本回合内，每当任意单位承受伤害时，直接将它摧毁。", RegexOptions.CultureInvariant);
        if (turnDamageDestroy.Success)
            triggers.Add(new(TriggerKinds.SpellTurnUnitDamagedDestroy, "UNIT_DAMAGED", turnDamageDestroy.Value,
                "Create an independent delayed destruction trigger for each actual damaged unit this turn.", Duration: TriggerDurations.UntilEndOfTurn));
        var nextDamageDestroy = RulePattern.Match(text,
            @"选择一名单位，在它本回合下次受到伤害时，将其摧毁。\s*\{\{鼓舞\}\}—改为立即将其摧毁。",
            RegexOptions.CultureInvariant);
        if (nextDamageDestroy.Success)
            triggers.Add(new(TriggerKinds.SpellNextDamageOrInspiredDestroy, "UNIT_DAMAGED", nextDamageDestroy.Value,
                "Confirmed Inspire destroys immediately; otherwise bind the original target's next damage this turn.", Duration: TriggerDurations.UntilEndOfTurn));
        var movedBaseMight = RulePattern.Match(text,
            @"(?:^|\n)当我移动时，你可以选择让另一名单位的基础战力在本回合内变为(?<might>[0-9]+)。?(?=$|\n)",
            RegexOptions.CultureInvariant);
        if (movedBaseMight.Success && int.TryParse(movedBaseMight.Groups["might"].Value, out var baseMight))
            triggers.Add(new(TriggerKinds.UnitMovedSetOtherUnitBaseMight, TriggerTimings.UnitMoved,
                movedBaseMight.Value.TrimStart(), "Optionally target another field unit; replace its base Might for this turn after responses.",
                TargetScope: TriggerTargetScopes.OtherUnitOnField, Optional: true,
                Duration: TriggerDurations.UntilEndOfTurn, BasePowerUntilEndOfTurn: baseMight));
        var movedOriginDamage = RulePattern.Match(text,
            @"当我移动时，你可以选择对我移动起点或终点的战场上的一名单位造成(?<normal>[0-9一两二三四五六七八九十]+)点伤害。\s*如果我\{\{已强化\}\}，则改为造成(?<empowered>[0-9一两二三四五六七八九十]+)点伤害。?",
            RegexOptions.CultureInvariant);
        if (movedOriginDamage.Success)
            triggers.Add(new(TriggerKinds.UnitMovedDamageAtOriginOrDestination, TriggerTimings.UnitMoved,
                movedOriginDamage.Value, "Choose a unit at the recorded movement origin or destination battlefield; damage uses the source's current empowerment.",
                TargetScope: TriggerTargetScopes.UnitAtMovementEndpointBattlefield, DamageAmount: ParseChineseNumber(movedOriginDamage.Groups["normal"].Value),
                Optional: true, EmpoweredDamageAmount: ParseChineseNumber(movedOriginDamage.Groups["empowered"].Value)));
        var movedKeywordDamage = RulePattern.Match(text,
            @"当我移动时，你可以选择对战场上的一名单位造成等同于我\{\{(?<keyword>坚守)\}\}数值的伤害。",
            RegexOptions.CultureInvariant);
        if (movedKeywordDamage.Success)
            triggers.Add(new(TriggerKinds.UnitMovedSourceKeywordDamage, TriggerTimings.UnitMoved,
                movedKeywordDamage.Value, TargetScope: TriggerTargetScopes.UnitOnAnyBattlefield,
                Optional: true, DamageSourceKeyword: movedKeywordDamage.Groups["keyword"].Value));
        var movedTypedDiscard = RulePattern.Match(text,
            @"当我移动时，抽一张牌，然后弃置一张手牌。\s*随后，根据被弃置卡牌的类型，执行以下效果：\s*\*法术\s*—\s*抽一张牌。\s*\*装备\s*—\s*让最多两枚符文变为活跃状态。\s*\*单位\s*—\s*让我本回合内\{\{S\}\}\+3。?",
            RegexOptions.CultureInvariant);
        if (movedTypedDiscard.Success)
            triggers.Add(new(TriggerKinds.UnitMovedDrawDiscardTypes, TriggerTimings.UnitMoved,
                movedTypedDiscard.Value, "Draw first, discard one, then create every applicable type's independent inline trigger.",
                TargetScope: TriggerTargetScopes.SourceUnit, DrawCount: 1, DiscardCount: 1,
                RuneReadyCount: 2, PowerDelta: 3, Duration: TriggerDurations.UntilEndOfTurn));
        var movedReveal = RulePattern.Match(text,
            @"(?:每当|当)我移动时，展示你主牌堆顶部的一张牌。\s*如果是一张单位牌，则抽取该卡牌。\s*否则，将其放入你的废牌堆并给予我在本回合内\{\{S\}\}\+(?<might>[0-9一两二三四五六七八九十]+)。?",
            RegexOptions.CultureInvariant);
        if (movedReveal.Success)
            triggers.Add(new(TriggerKinds.UnitMovedRevealTopDrawUnitOrTrashPower, TriggerTimings.UnitMoved,
                movedReveal.Value, "Move trigger: reveal one, draw that Unit or trash it and give the source Might this turn.",
                TargetScope: TriggerTargetScopes.SourceUnit, PowerDelta: ParseChineseNumber(movedReveal.Groups["might"].Value),
                Duration: TriggerDurations.UntilEndOfTurn, DrawCount: 1, RevealCount: 1,
                RevealSourceZone: TriggerZones.MainDeck, RevealMatchCardFilter: TriggerCardFilters.TagPrefix + "CARD_TYPE:UNIT",
                RevealMatchDestinationZone: TriggerZones.Hand, RevealMissDestinationZone: TriggerZones.Graveyard));
        var movedPowerfulReveal = RulePattern.Match(text,
            @"当我移动时，展示你主牌堆顶部的一张牌。\s*如果其为\{\{强力\}\}单位，则抽取该卡牌。\s*否则将其回收。",
            RegexOptions.CultureInvariant);
        if (movedPowerfulReveal.Success)
            triggers.Add(new(TriggerKinds.UnitMovedRevealTopDrawPowerfulUnitOrRecycle, TriggerTimings.UnitMoved,
                movedPowerfulReveal.Value, TargetScope: TriggerTargetScopes.SourceUnit,
                DrawCount: 1, RevealCount: 1, RequiredPowerThreshold: PowerfulUnitPowerThreshold,
                RevealSourceZone: TriggerZones.MainDeck, RevealMatchCardFilter: TriggerCardFilters.TagPrefix + "CARD_TYPE:UNIT",
                RevealMatchDestinationZone: TriggerZones.Hand, RevealMissDestinationZone: TriggerZones.MainDeck));
        var movedEquipmentReveal = RulePattern.Match(text,
            @"当我移动时，展示你主牌堆顶部的一张牌。\s*如果是一张装备牌，则抽取该卡牌，否则将其回收。",
            RegexOptions.CultureInvariant);
        if (movedEquipmentReveal.Success)
            triggers.Add(new(TriggerKinds.UnitMovedRevealTopDrawEquipmentOrRecycle, TriggerTimings.UnitMoved,
                movedEquipmentReveal.Value, "Move trigger: reveal one, draw that equipment or recycle it.",
                TargetScope: TriggerTargetScopes.SourceUnit, DrawCount: 1, RevealCount: 1,
                RevealSourceZone: TriggerZones.MainDeck, RevealMatchCardFilter: TriggerCardFilters.TagPrefix + "CARD_TYPE:EQUIPMENT",
                RevealMatchDestinationZone: TriggerZones.Hand, RevealMissDestinationZone: TriggerZones.MainDeck));
        var endReveal = RulePattern.Match(text, @"在你的回合结束时，从主牌堆顶部开始逐一展示卡牌，直到翻出一名单位为止，将其放逐，然后将其打出，无视费用，并回收其余的卡牌。", RegexOptions.CultureInvariant);
        if (endReveal.Success) triggers.Add(new(TriggerKinds.TurnEndRevealUntilUnit, TriggerTimings.TurnEnd, endReveal.Value,
            "End-step reveal until first unit, banish and normal free pending play.", RevealSourceZone: TriggerZones.MainDeck,
            BanishCount: 1, PlayCount: 1, PlayOriginZone: "BANISHED", PlayDestinationZone: TriggerZones.Stack,
            RecycleDestinationZone: TriggerZones.MainDeck));
        var endRecycleRunes = RulePattern.Match(text, @"在你的回合结束时，回收你的所有符文，然后召出(?<count>[0-9一两二三四五六七八九十]+)枚休眠的符文。", RegexOptions.CultureInvariant);
        if (endRecycleRunes.Success) triggers.Add(new(TriggerKinds.TurnEndRecycleRunesCall, TriggerTimings.TurnEnd,
            endRecycleRunes.Value, "Recycle all controlled runes in owner-chosen bottom order, then channel exhausted runes.",
            RuneCallCount: ParseChineseNumber(endRecycleRunes.Groups["count"].Value)));
        var endEquipment = RulePattern.Match(text,
            @"在你(?:的)?回合结束时，(?<controlled>如果此战场受你控制，则)?打出(?<count>[0-9一两二三四五六七八九十]+)个休眠的“(?<name>[^”]+)”装备指示物。", RegexOptions.CultureInvariant);
        if (endEquipment.Success) triggers.Add(new(TriggerKinds.TurnEndCreateEquipmentToken, TriggerTimings.TurnEnd,
            endEquipment.Value, "Capture the end-step battlefield condition once (CN 383.2.a.1), then create exhausted equipment in base.",
            CreatedTokenCount: ParseChineseNumber(endEquipment.Groups["count"].Value),
            CreatedTokenName: endEquipment.Groups["name"].Value, CreatedTokenDestination: TriggerZones.Base,
            CreatedTokenExhausted: true, RequiresSourceBattlefieldAtTrigger: endEquipment.Groups["controlled"].Success,
            RequiresControlledSourceBattlefieldAtTrigger: endEquipment.Groups["controlled"].Success));
        var endReady = RulePattern.Match(text, @"在你(?:的)?回合结束时，(?<here>如果我位于战场上，则)?让最多(?<count>[0-9一两二三四五六七八九十]+)枚(?:友方)?符文变为活跃状态。", RegexOptions.CultureInvariant);
        if (endReady.Success) triggers.Add(new(TriggerKinds.TurnEndReadyRunes, TriggerTimings.TurnEnd, endReady.Value,
            "End-step optional rune target confirmation before ordinary response.", RuneReadyCount: ParseChineseNumber(endReady.Groups["count"].Value),
            TargetScope: TriggerTargetScopes.OwnedRuneInBase, Optional: true, RequiresSourceBattlefieldAtTrigger: endReady.Groups["here"].Success));
        var attackDeck = RulePattern.Match(text,
            @"当我进攻时[，,]\s*你可以选择展示你主牌堆顶部的(?<count>[0-9一两二三四五六七八九十]+)张牌。\s*你可以选择放逐其中一张，然后将其打出。\s*如果打出的卡牌为单位，则可以选择将其打出到此处。\s*回收其余的卡牌。?",
            RegexOptions.CultureInvariant);
        var hasAttackDeck = attackDeck.Success;
        if (hasAttackDeck)
            triggers.Add(new(TriggerKinds.UnitAttackRevealBanishPlay, TriggerTimings.UnitAttack, attackDeck.Value,
                "Optional attack reveal, banish and normal pending play; units may use the source's current location.",
                TargetScope: TriggerTargetScopes.SourceUnit, RevealCount: ParseChineseNumber(attackDeck.Groups["count"].Value),
                RevealSourceZone: TriggerZones.MainDeck, BanishCount: 1, PlayCount: 1, PlayOriginZone: "BANISHED",
                PlayDestinationZone: TriggerZones.Stack, RecycleDestinationZone: TriggerZones.MainDeck,
                PayPlayPowerCosts: true, Optional: true, PlayUnitAtSourceLocation: true));
        var hasAttachmentModes = TryParseAttachmentModes(text, out var attachmentModes);
        if (hasAttachmentModes) triggers.Add(attachmentModes);
        var destroyEquipmentGrant = RulePattern.Match(text,
            @"当你打出我时，你可以选择摧毁一件友方装备。若如此做，则在本回合内，你可以选择从手牌中打出一件法力费用不高于\{\{(?<mana>[0-9]+)\}\}的装备，无视其法力费用(?:（仍需支付所有符能费用）)?。?",
            RegexOptions.CultureInvariant);
        if (destroyEquipmentGrant.Success) triggers.Add(new(TriggerKinds.SourceUnitPlayedDestroyEquipmentGrantTurnPlay,
            TriggerTimings.SourceUnitPlayed, destroyEquipmentGrant.Value,
            TargetScope: TriggerTargetScopes.FriendlyEquipment, DestroyCount: 1, PlayCount: 1,
            PlayOriginZone: TriggerZones.Hand, MaximumPlayedCardManaCost: int.Parse(destroyEquipmentGrant.Groups["mana"].Value),
            IgnorePlayManaCost: true, PayPlayPowerCosts: true, Duration: TriggerDurations.UntilEndOfTurn, Optional: true));
        var selfActionPower = RulePattern.Match(text,
            @"当你选择我为目标[、,，]?或让我变为活跃状态时[，,]\s*(?:给予|让)我(?:在)?本回合内\{\{S\}\}\+(?<might>[0-9一两二三四五六七八九十]+)。?",
            RegexOptions.CultureInvariant);
        if (selfActionPower.Success)
            triggers.Add(new(TriggerKinds.ControllerTargetedOrReadiedSourcePower, TriggerTimings.ControllerTargetedOrReadiedSource,
                selfActionPower.Value, "Controller targeting and ready instructions each earn a separate self Might ability.",
                TargetScope: TriggerTargetScopes.SourceUnit, PowerDelta: ParseChineseNumber(selfActionPower.Groups["might"].Value),
                Duration: TriggerDurations.UntilEndOfTurn));
        var readiedModes = RulePattern.Match(text,
            @"当我变为活跃状态时，选择一个给予我在本回合内的效果\s*[—-]\s*-\s*\{\{强攻2\}\}(?:（[^）]*）)?[。]?\s*-\s*\{\{法盾2\}\}(?:（[^）]*）)?[。]?\s*-\s*\{\{游走\}\}(?:（[^）]*）)?[。]?",
            RegexOptions.CultureInvariant);
        if (readiedModes.Success) triggers.Add(new(TriggerKinds.SourceReadiedChooseKeyword, TriggerTimings.SourceReadied,
            readiedModes.Value, TargetScope: TriggerTargetScopes.SourceUnit, Duration: TriggerDurations.UntilEndOfTurn,
            Modes: [new("ASSAULT_2", "强攻2", GrantedKeyword: "强攻2"), new("WARD_2", "法盾2", GrantedKeyword: "法盾2"), new("ROAM", "游走", GrantedKeyword: "游走")]));
        var equipmentDraw = RulePattern.Match(text,
            @"当你打出我时，如果你控制着不少于(?<equipment>[0-9一两二三四五六七八九十]+)件其他装备，则抽(?<draw>[0-9一两二三四五六七八九十]+)张牌。?",
            RegexOptions.CultureInvariant);
        if (equipmentDraw.Success)
            triggers.Add(new(TriggerKinds.SourceUnitPlayedOtherEquipmentDraw, TriggerTimings.SourceUnitPlayed,
                equipmentDraw.Value, "Additional equipment condition captured at play, not rechecked at resolution (CN 383.2.a.1).",
                DrawCount: ParseChineseNumber(equipmentDraw.Groups["draw"].Value),
                RequiredOtherControlledEquipment: ParseChineseNumber(equipmentDraw.Groups["equipment"].Value)));
        var hasBattlefieldConquerRevealRecycleTrigger =
            TryParseBattlefieldConquerRevealRecycle(text, out var battlefieldConquerRevealRecycleTrigger);
        if (hasBattlefieldConquerRevealRecycleTrigger)
        {
            triggers.Add(battlefieldConquerRevealRecycleTrigger);
        }

        var hasBattlefieldConquerReadyEquipmentTrigger =
            TryParseBattlefieldConquerReadyEquipment(text, out var battlefieldConquerReadyEquipmentTrigger);
        if (hasBattlefieldConquerReadyEquipmentTrigger)
        {
            triggers.Add(battlefieldConquerReadyEquipmentTrigger);
        }

        var hasBattlefieldDefendRevealSpellTrigger =
            TryParseBattlefieldDefendRevealSpell(text, out var battlefieldDefendRevealSpellTrigger);
        if (hasBattlefieldDefendRevealSpellTrigger)
        {
            triggers.Add(battlefieldDefendRevealSpellTrigger);
        }

        var hasUnitLastBreathDrawOneTrigger =
            TryParseUnitLastBreathDrawOne(text, out var unitLastBreathDrawOneTrigger);
        if (hasUnitLastBreathDrawOneTrigger)
        {
            triggers.Add(unitLastBreathDrawOneTrigger);
        }

        var hasUnitLastBreathCallRuneTrigger =
            TryParseUnitLastBreathCallRunes(text, out var unitLastBreathCallRuneTrigger);
        if (hasUnitLastBreathCallRuneTrigger)
        {
            triggers.Add(unitLastBreathCallRuneTrigger);
        }

        if (TryParseUnitLastBreathCallRunesThenDraw(text, out var unitLastBreathRuneDrawTrigger))
        {
            triggers.Add(unitLastBreathRuneDrawTrigger);
        }

        if (TryParseUnitLastBreathRecycleSelfReadyAllRunes(text, out var recycledSourceRunes))
        {
            triggers.Add(recycledSourceRunes);
        }

        var hasUnitLastBreathCreateDormantGoldTrigger =
            TryParseUnitLastBreathCreateDormantGold(text, out var unitLastBreathCreateDormantGoldTrigger);
        if (hasUnitLastBreathCreateDormantGoldTrigger)
        {
            triggers.Add(unitLastBreathCreateDormantGoldTrigger);
        }

        var hasUnitLastBreathDiscardDrawTrigger =
            TryParseUnitLastBreathDiscardDraw(text, out var unitLastBreathDiscardDrawTrigger);
        if (hasUnitLastBreathDiscardDrawTrigger)
        {
            triggers.Add(unitLastBreathDiscardDrawTrigger);
        }

        var hasUnitLastBreathPowerfulDrawTrigger =
            TryParseUnitLastBreathPowerfulDraw(text, out var unitLastBreathPowerfulDrawTrigger);
        if (hasUnitLastBreathPowerfulDrawTrigger)
        {
            triggers.Add(unitLastBreathPowerfulDrawTrigger);
        }

        var hasUnitLastBreathSourceBattlefieldAoeDamageTrigger =
            TryParseUnitLastBreathSourceBattlefieldAoeDamage(
                text,
                out var unitLastBreathSourceBattlefieldAoeDamageTrigger);
        if (hasUnitLastBreathSourceBattlefieldAoeDamageTrigger)
        {
            triggers.Add(unitLastBreathSourceBattlefieldAoeDamageTrigger);
        }

        var hasUnitLastBreathCreateBaseUnitTrigger =
            TryParseUnitLastBreathCreateBaseUnit(text, out var unitLastBreathCreateBaseUnitTrigger);
        if (hasUnitLastBreathCreateBaseUnitTrigger)
        {
            triggers.Add(unitLastBreathCreateBaseUnitTrigger);
        }

        var hasLegendHighCostSpellBanishCompletionTrigger =
            TryParseLegendHighCostSpellBanishCompletion(text, out var legendHighCostSpellBanishCompletionTrigger);
        if (hasLegendHighCostSpellBanishCompletionTrigger)
        {
            triggers.Add(legendHighCostSpellBanishCompletionTrigger);
        }

        var hasSourceUnitPlayedLowCostGraveyardSpellTrigger =
            TryParseSourceUnitPlayedPlayLowCostGraveyardSpellRecycle(
                text,
                out var sourceUnitPlayedLowCostGraveyardSpellTrigger);
        if (hasSourceUnitPlayedLowCostGraveyardSpellTrigger)
        {
            triggers.Add(sourceUnitPlayedLowCostGraveyardSpellTrigger);
        }

        triggers.AddRange(TargetParser.SplitRulesText(text)
            .Where(segment => !heldInsight.Success || !heldInsight.Value.Contains(segment, StringComparison.Ordinal))
            .Where(segment => !equipmentDeath.Success || !equipmentDeath.Value.Contains(segment, StringComparison.Ordinal))
            .Where(segment => !localLastBreath.Success || !segment.Contains("当我被摧毁后，发动此效果", StringComparison.Ordinal))
            .Where(segment => !opponentTurnPlay.Success || !opponentTurnPlay.Value.Contains(segment, StringComparison.Ordinal))
            .Where(segment => !graveyardPlay.Success || !graveyardPlay.Value.Contains(segment, StringComparison.Ordinal))
            .Where(segment => !turnDamageDestroy.Success || !turnDamageDestroy.Value.Contains(segment, StringComparison.Ordinal))
            .Where(segment => !nextDamageDestroy.Success || !nextDamageDestroy.Value.Contains(segment, StringComparison.Ordinal))
            .Where(segment => !movedBaseMight.Success || !segment.StartsWith("当我移动时，你可以选择让另一名单位的基础战力在本回合内变为", StringComparison.Ordinal))
            .Where(segment => !movedTypedDiscard.Success || !segment.StartsWith("当我移动时，抽一张牌，然后弃置一张手牌", StringComparison.Ordinal))
            .Where(segment => !movedReveal.Success || !segment.StartsWith("当我移动时，展示你主牌堆顶部的一张牌", StringComparison.Ordinal)
                && !segment.StartsWith("每当我移动时，展示你主牌堆顶部的一张牌", StringComparison.Ordinal))
            .Where(segment => !equipmentDraw.Success || !segment.Contains(equipmentDraw.Value.TrimEnd('。'), StringComparison.Ordinal))
            .Where(segment => !hasAttackDeck || !segment.StartsWith("当我进攻时，你可以选择展示你主牌堆顶部", StringComparison.Ordinal))
            .Where(segment => !hasAttachmentModes || !segment.Contains("当你为我贴附", StringComparison.Ordinal))
            .Where(segment => !destroyEquipmentGrant.Success || !segment.StartsWith("当你打出我时，你可以选择摧毁一件友方装备", StringComparison.Ordinal))
            .Where(segment => !readiedModes.Success || !segment.Contains("当我变为活跃状态时，选择一个给予我", StringComparison.Ordinal))
            .Where(segment => segment.Contains("当", StringComparison.Ordinal)
                || segment.Contains("每当", StringComparison.Ordinal)
                || segment.Contains("打出我时", StringComparison.Ordinal)
                || segment.Contains("回合开始", StringComparison.Ordinal)
                || (segment.Contains("开始阶段开始时", StringComparison.Ordinal)
                    && segment.Contains("造成", StringComparison.Ordinal)
                    && segment.Contains("伤害", StringComparison.Ordinal))
                || (segment.Contains("开始阶段开始时", StringComparison.Ordinal)
                    && segment.Contains("摧毁", StringComparison.Ordinal)
                    && segment.Contains("抽", StringComparison.Ordinal))
                || segment.Contains("被摧毁", StringComparison.Ordinal)
                || segment.Contains("征服", StringComparison.Ordinal))
            .Where(segment => !highCostReady.Success || !segment.StartsWith("当你打出一张法力费用不低于", StringComparison.Ordinal))
            .Where(segment => !hasBattlefieldConquerRevealRecycleTrigger
                || !segment.Contains("当你征服此处时，查看主牌堆顶部", StringComparison.Ordinal))
            .Where(segment => !hasBattlefieldConquerReadyEquipmentTrigger
                || !segment.Contains("当你征服此处时，你可以选择让", StringComparison.Ordinal)
                || !segment.Contains("友方装备变为活跃状态", StringComparison.Ordinal))
            .Where(segment => !hasBattlefieldDefendRevealSpellTrigger
                || !segment.Contains("当你防守此处时，展示你主牌堆顶部", StringComparison.Ordinal))
            .Where(segment => !hasLegendHighCostSpellBanishCompletionTrigger
                || !segment.Contains("当你打出一个法术时，如果消耗了不低于", StringComparison.Ordinal)
                || !segment.Contains("则你可以选择将该法术放逐", StringComparison.Ordinal))
            .Where(segment => !hasSourceUnitPlayedLowCostGraveyardSpellTrigger
                || !segment.Contains("当你打出我时，你可以选择从你的废牌堆中打出一个法力费用不高于", StringComparison.Ordinal)
                || !segment.Contains("的法术", StringComparison.Ordinal))
            .Where(segment => !cardPlayBasePower.Success || !cardPlayBasePower.Value.Contains(segment, StringComparison.Ordinal))
            .Where(segment => !highCostGraveyardPlay.Success || !highCostGraveyardPlay.Value.Contains(segment, StringComparison.Ordinal))
            .Where(segment => !defendBulwark.Success || !defendBulwark.Value.Contains(segment, StringComparison.Ordinal))
            .Select(ToTriggerSpec)
            .ToArray());

        return triggers.ToArray();
    }

    private static bool TryParseAttachmentModes(string text, out TriggerSpec trigger)
    {
        trigger = default!;
        var match = RulePattern.Match(text,
            @"当你为我贴附一件武装时，(?:从以下中选择一个本回合未选过的效果|选择一个在本回合内未选过的效果)\s*[—-]\s*(?<options>[\s\S]+)",
            RegexOptions.CultureInvariant);
        if (!match.Success) return false;
        var modes = new List<TriggerModeSpec>();
        foreach (var line in match.Groups["options"].Value.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var option = line.Trim().TrimStart('-').Trim();
            var ready = RulePattern.Match(option, @"^让([0-9一两二三四五六七八九十]+)枚符文变为活跃状态。?$", RegexOptions.CultureInvariant);
            var call = RulePattern.Match(option, @"^召出([0-9一两二三四五六七八九十]+)枚休眠的?符文。?$", RegexOptions.CultureInvariant);
            var boon = RulePattern.Match(option, @"^给予一名友方单位(?:\{\{增益\}\}|增益)。?$", RegexOptions.CultureInvariant);
            if (ready.Success) modes.Add(new("READY_RUNES", option, RuneReadyCount: ParseChineseNumber(ready.Groups[1].Value)));
            else if (call.Success) modes.Add(new("CHANNEL_RUNE", option, RuneCallCount: ParseChineseNumber(call.Groups[1].Value)));
            else if (boon.Success) modes.Add(new("GRANT_BOON", option, BoonCount: 1, TargetScope: TriggerTargetScopes.ControlledUnitOnField));
            else return false;
        }
        if (modes.Count == 0 || modes.Select(m => m.Id).Distinct(StringComparer.Ordinal).Count() != modes.Count) return false;
        trigger = new(TriggerKinds.UnitArmamentAttachedChooseUnusedMode, TriggerTimings.UnitArmamentAttached,
            match.Value, "Attachment modal effects are chosen at confirmation and tracked separately for each printed/copied instance each turn.",
            Modes: modes, DistinctModesPerTurn: true);
        return true;
    }

    private static bool TryParseSourceUnitPlayedPlayLowCostGraveyardSpellRecycle(
        string text,
        out TriggerSpec trigger)
    {
        trigger = default!;
        var match = RulePattern.Match(
            text,
            @"当你打出我时，你可以选择从你的废牌堆中打出一个法力费用不高于\{\{([0-9一两二三四五六七八九十]+)\}\}的法术，无需支付其法力费用（仍需支付所有符能费用）。?打出该法术后，将其回收。?",
            RegexOptions.CultureInvariant);
        if (!match.Success)
        {
            return false;
        }

        trigger = new TriggerSpec(
            TriggerKinds.SourceUnitPlayedPlayLowCostGraveyardSpellRecycle,
            TriggerTimings.SourceUnitPlayed,
            match.Value,
            "Source unit played play-low-cost-graveyard-spell trigger parsed for targeting-stack-payment routing; execution is available for no-target draw, rune-call, base-unit token, base-unit token plus plain controller draw, and exact-one copy-target base-unit token representative paths through shared source-unit-played TriggerSpec resolution.",
            TargetScope: TriggerTargetScopes.ControlledSpellInGraveyard,
            PlayCount: 1,
            PlayOriginZone: TriggerZones.Graveyard,
            PlayDestinationZone: TriggerZones.Stack,
            PlayCardFilter: TriggerCardFilters.TagPrefix + "CARD_TYPE:SPELL",
            MaximumPlayedCardManaCost: ParseChineseNumber(match.Groups[1].Value),
            IgnorePlayManaCost: true,
            PayPlayPowerCosts: true,
            RecyclePlayedCardOnResolution: true,
            Optional: true);
        return true;
    }

    private static bool TryParseLegendHighCostSpellBanishCompletion(string text, out TriggerSpec trigger)
    {
        trigger = default!;
        var match = RulePattern.Match(
            text,
            @"当你打出一个法术时，如果消耗了不低于\{\{(\d+)\}\}法力，则你可以选择将该法术放逐。?如果以此方法放逐了(.+)张法术牌，则将这些法术牌放入各自的废牌堆，召出(.+)枚符文，并抽一张牌",
            RegexOptions.CultureInvariant);
        if (!match.Success)
        {
            return false;
        }

        trigger = new TriggerSpec(
            TriggerKinds.LegendHighCostSpellBanishCompletion,
            TriggerTimings.BattlefieldSpellPlayed,
            match.Value,
            "Legend high-cost spell banish completion trigger parsed for spell-play trigger routing; execution keeps the current representative auto-resolution while optional prompt breadth remains residual.",
            TargetScope: TriggerTargetScopes.SourceLegend,
            MinimumPaidMana: int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture),
            BanishCount: ParseChineseNumber(match.Groups[2].Value),
            RuneCallCount: ParseChineseNumber(match.Groups[3].Value),
            DrawCount: 1,
            Optional: true);
        return true;
    }

    private static bool TryParseUnitLastBreathDrawOne(string text, out TriggerSpec trigger)
    {
        trigger = default!;
        var match = RulePattern.Match(
            text,
            @"(?:\{\{绝念\}\}\s*[—-]|\{\{绝念>\}\})\s*抽一张牌(?:。若此时是你的开始阶段，则改为抽([一二两三四五六七八九十0-9]+)张牌)?",
            RegexOptions.CultureInvariant);
        if (!match.Success)
        {
            return false;
        }

        trigger = new TriggerSpec(
            TriggerKinds.UnitLastBreathDrawOne,
            TriggerTimings.UnitDestroyed,
            match.Value,
            "Unit last-breath draw-one trigger parsed for destroyed-trigger routing; execution is available through shared unit-destroyed TriggerSpec resolution.",
            TargetScope: TriggerTargetScopes.SourceUnit,
            DrawCount: 1,
            OwnBeginningDrawCount: match.Groups[1].Success ? ParseChineseNumber(match.Groups[1].Value) : null);
        return true;
    }

    private static bool TryParseUnitLastBreathCallRunes(string text, out TriggerSpec trigger)
    {
        trigger = default!;
        var match = RulePattern.Match(
            text,
            @"(?:(?<empowered>\{\{已强化>\}\})[ \t]*\{\{>绝念>\}\}|\{\{绝念>?\}\})\s*[—-]?\s*召出(?<count>[0-9一两二三四五六七八九十]+)枚休眠的符文(?=[。（(\r\n]|$)",
            RegexOptions.CultureInvariant);
        if (!match.Success)
        {
            return false;
        }

        var runeCount = ParseChineseNumber(match.Groups["count"].Value);
        if (runeCount <= 0)
        {
            return false;
        }

        trigger = new TriggerSpec(
            TriggerKinds.UnitLastBreathCallRuneOne,
            TriggerTimings.UnitDestroyed,
            match.Value,
            "Unit last-breath call-rune trigger parsed for destroyed-trigger routing; execution is available through shared unit-destroyed TriggerSpec resolution.",
            TargetScope: TriggerTargetScopes.SourceUnit,
            RuneCallCount: runeCount,
            RequiresSourceEmpowered: match.Groups["empowered"].Success ? true : null);
        return true;
    }

    private static bool TryParseUnitLastBreathCallRunesThenDraw(string text, out TriggerSpec trigger)
    {
        trigger = default!;
        var match = RulePattern.Match(text,
            @"(?:^|[\r\n])[ \t]*\{\{绝念>?\}\}\s*[—-]?\s*召出(?<runes>[0-9一两二三四五六七八九十]+)枚休眠的符文，再抽(?<draws>[0-9一两二三四五六七八九十]+)张牌(?=[。（(\r\n]|$)",
            RegexOptions.CultureInvariant);
        if (!match.Success) return false;
        var runes = ParseChineseNumber(match.Groups["runes"].Value);
        var draws = ParseChineseNumber(match.Groups["draws"].Value);
        if (runes <= 0 || draws <= 0) return false;
        trigger = new TriggerSpec(TriggerKinds.UnitLastBreathCallRunesThenDraw,
            TriggerTimings.UnitDestroyed, match.Value.Trim(),
            "One mandatory last-breath skill calls dormant runes, then draws within the same resolution.",
            TargetScope: TriggerTargetScopes.SourceUnit, RuneCallCount: runes, DrawCount: draws);
        return true;
    }

    private static bool TryParseUnitLastBreathRecycleSelfReadyAllRunes(string text, out TriggerSpec trigger)
    {
        trigger = default!;
        var match = RulePattern.Match(text,
            @"(?:^|[\r\n])[ \t]*\{\{绝念>?\}\}\s*[—-]?\s*回收我，以此让你的所有符文变为活跃状态(?=[。（(\r\n]|$)",
            RegexOptions.CultureInvariant);
        if (!match.Success) return false;
        trigger = new(TriggerKinds.UnitLastBreathRecycleSelfReadyAllRunes, TriggerTimings.UnitDestroyed,
            match.Value.Trim(), "CN 383.3.b: recycle the destroyed source while confirming, then ready the controller's runes on resolution.",
            TargetScope: TriggerTargetScopes.SourceUnit, RecycleCount: 1,
            RecycleSourceZone: TriggerZones.Graveyard, RecycleDestinationZone: TriggerZones.MainDeck);
        return true;
    }

    private static bool TryParseUnitLastBreathCreateDormantGold(string text, out TriggerSpec trigger)
    {
        trigger = default!;
        var match = RulePattern.Match(
            text,
            @"\{\{绝念>?\}\}\s*[—-]?\s*打出([0-9一两二三四五六七八九十]+)?个休眠的“金币”装备指示物",
            RegexOptions.CultureInvariant);
        if (!match.Success)
        {
            return false;
        }

        var rawCount = match.Groups[1].Success && !string.IsNullOrWhiteSpace(match.Groups[1].Value)
            ? match.Groups[1].Value
            : "一";
        trigger = new TriggerSpec(
            TriggerKinds.UnitLastBreathCreateDormantGold,
            TriggerTimings.UnitDestroyed,
            match.Value,
            "Unit last-breath create-dormant-Gold trigger parsed for destroyed-trigger routing; execution is available through shared unit-destroyed TriggerSpec resolution.",
            TargetScope: TriggerTargetScopes.SourceUnit,
            CreatedTokenCount: ParseChineseNumber(rawCount),
            CreatedTokenName: "金币",
            CreatedTokenDestination: TriggerTokenDestinations.OwnerBase,
            CreatedTokenExhausted: true,
            CreatedTokenKeywords: ["反应"]);
        return true;
    }

    private static bool TryParseUnitLastBreathDiscardDraw(string text, out TriggerSpec trigger)
    {
        trigger = default!;
        var match = RulePattern.Match(
            text,
            @"\{\{绝念>?\}\}\s*[—-]?\s*弃置([0-9一两二三四五六七八九十]+)张手牌，然后抽([0-9一两二三四五六七八九十]+)张牌",
            RegexOptions.CultureInvariant);
        if (!match.Success)
        {
            return false;
        }

        trigger = new TriggerSpec(
            TriggerKinds.UnitLastBreathDiscardDraw,
            TriggerTimings.UnitDestroyed,
            match.Value,
            "Unit last-breath discard-draw trigger parsed for destroyed-trigger routing; execution is available through shared unit-destroyed TriggerSpec resolution.",
            TargetScope: TriggerTargetScopes.SourceUnit,
            DiscardCount: ParseChineseNumber(match.Groups[1].Value),
            DrawCount: ParseChineseNumber(match.Groups[2].Value));
        return true;
    }

    private static bool TryParseUnitLastBreathPowerfulDraw(string text, out TriggerSpec trigger)
    {
        trigger = default!;
        var match = RulePattern.Match(
            text,
            @"\{\{绝念>?\}\}\s*[—-]?\s*如果我为\{\{强力\}\}单位，则抽([0-9一两二三四五六七八九十]+)张牌",
            RegexOptions.CultureInvariant);
        if (!match.Success)
        {
            return false;
        }

        trigger = new TriggerSpec(
            TriggerKinds.UnitLastBreathPowerfulDraw,
            TriggerTimings.UnitDestroyed,
            match.Value,
            "Unit last-breath powerful draw trigger parsed for destroyed-trigger routing; execution is available through shared unit-destroyed TriggerSpec resolution.",
            TargetScope: TriggerTargetScopes.SourceUnit,
            DrawCount: ParseChineseNumber(match.Groups[1].Value),
            RequiredPowerThreshold: PowerfulUnitPowerThreshold);
        return true;
    }

    private static bool TryParseUnitLastBreathSourceBattlefieldAoeDamage(string text, out TriggerSpec trigger)
    {
        trigger = default!;
        var match = RulePattern.Match(
            text,
            @"\{\{绝念>?\}\}\s*[—-]?\s*对我所处战场上的所有单位各造成([0-9一两二三四五六七八九十]+)点伤害",
            RegexOptions.CultureInvariant);
        if (!match.Success)
        {
            return false;
        }

        trigger = new TriggerSpec(
            TriggerKinds.UnitLastBreathDamageSourceBattlefieldUnits,
            TriggerTimings.UnitDestroyed,
            match.Value,
            "Unit last-breath source-battlefield AoE damage trigger parsed for destroyed-trigger routing; execution is available through shared unit-destroyed TriggerSpec resolution.",
            TargetScope: TriggerTargetScopes.SourceBattlefieldUnits,
            DamageAmount: ParseChineseNumber(match.Groups[1].Value));
        return true;
    }

    private static bool TryParseUnitLastBreathCreateBaseUnit(string text, out TriggerSpec trigger)
    {
        trigger = default!;
        var match = RulePattern.Match(
            text,
            @"(?:(?<empowered>\{\{已强化>\}\})[ \t]*\{\{>绝念>\}\}|\{\{绝念>?\}\})\s*[—-]?\s*打出(?<count>[0-9一两二三四五六七八九十]+)名(?<might>[0-9一两二三四五六七八九十]+)\{\{S\}\}的?“(?<name>[^”]+)”(?:单位指示物)?到你的基地(?:，它拥有\{\{(?<keyword>[^}]+)\}\})?",
            RegexOptions.CultureInvariant);
        if (!match.Success)
        {
            return false;
        }

        var tokenCount = ParseChineseNumber(match.Groups["count"].Value);
        var createdTokenPower = ParseChineseNumber(match.Groups["might"].Value);
        var tokenName = match.Groups["name"].Value;
        var tokenKeywords = match.Groups["keyword"].Success
            && !string.IsNullOrWhiteSpace(match.Groups["keyword"].Value)
                ? new[] { match.Groups["keyword"].Value }
                : Array.Empty<string>();
        var kind = UnitLastBreathCreateBaseUnitKind(tokenName, tokenCount, createdTokenPower, tokenKeywords, hasLastBreathMarker: true);
        if (string.IsNullOrWhiteSpace(kind))
        {
            return false;
        }

        trigger = new TriggerSpec(
            kind,
            TriggerTimings.UnitDestroyed,
            match.Value,
            "Unit last-breath create-base-unit trigger parsed for destroyed-trigger routing; execution is available through shared unit-destroyed TriggerSpec resolution.",
            TargetScope: TriggerTargetScopes.SourceUnit,
            CreatedTokenCount: tokenCount,
            CreatedTokenName: tokenName,
            CreatedTokenPower: createdTokenPower,
            CreatedTokenDestination: TriggerTokenDestinations.OwnerBase,
            CreatedTokenKeywords: tokenKeywords,
            RequiresSourceEmpowered: match.Groups["empowered"].Success ? true : null);
        return true;
    }

    private static bool TryParseBattlefieldConquerRevealRecycle(string text, out TriggerSpec trigger)
    {
        trigger = default!;
        var match = RulePattern.Match(
            text,
            @"当你征服此处时，查看主牌堆顶部的([0-9一两二三四五六七八九十]+)张牌。你可以选择从这[0-9一两二三四五六七八九十]+张牌中回收任意数量的卡牌，并将其余的卡牌按任意顺序放回原处",
            RegexOptions.CultureInvariant);
        if (!match.Success)
        {
            return false;
        }

        var revealCount = ParseChineseNumber(match.Groups[1].Value);
        trigger = new TriggerSpec(
            TriggerKinds.BattlefieldConquerRevealRecycle,
            TriggerTimings.BattlefieldConquered,
            match.Value,
            "Battlefield conquered private look, optional recycle subset and retained-card order parsed from printed text.",
            RevealCount: revealCount,
            RevealSourceZone: TriggerZones.MainDeck,
            RecycleCount: revealCount,
            RecycleDestinationZone: TriggerZones.MainDeck,
            Optional: false);
        return true;
    }

    private static bool TryParseBattlefieldConquerReadyEquipment(string text, out TriggerSpec trigger)
    {
        trigger = default!;
        var match = RulePattern.Match(
            text,
            @"当你征服此处时，你可以选择让([0-9一两二三四五六七八九十]+)件友方装备变为活跃状态。?如果它是一件武装，则你可以选择将其卸除",
            RegexOptions.CultureInvariant);
        if (!match.Success)
        {
            return false;
        }

        trigger = new TriggerSpec(
            TriggerKinds.BattlefieldConquerReadyEquipment,
            TriggerTimings.BattlefieldConquered,
            match.Value,
            "Battlefield conquered ready-equipment trigger parsed for B4 routing; execution is available as an auto-resolution representative path when engine support reads BehaviorSpec.Triggers.",
            TargetScope: TriggerTargetScopes.FriendlyEquipment,
            EquipmentReadyCount: ParseChineseNumber(match.Groups[1].Value),
            DetachesArmament: true);
        return true;
    }

    private static bool TryParseBattlefieldDefendRevealSpell(string text, out TriggerSpec trigger)
    {
        trigger = default!;
        var match = RulePattern.Match(
            text,
            @"当你防守此处时，展示你主牌堆顶部的([0-9一两二三四五六七八九十]+)张牌。?如果是一张法术牌，则将其放入你的手牌，否则将其回收",
            RegexOptions.CultureInvariant);
        if (!match.Success)
        {
            return false;
        }

        trigger = new TriggerSpec(
            TriggerKinds.BattlefieldDefendRevealTopDrawSpellOrRecycle,
            TriggerTimings.BattlefieldDefended,
            match.Value,
            "Battlefield defended reveal-top spell-or-recycle trigger parsed for B4 routing; execution is available as an auto-resolution representative path when engine support reads BehaviorSpec.Triggers.",
            RevealCount: ParseChineseNumber(match.Groups[1].Value),
            RevealSourceZone: TriggerZones.MainDeck,
            RevealMatchCardFilter: TriggerCardFilters.TagPrefix + "CARD_TYPE:SPELL",
            RevealMatchDestinationZone: TriggerZones.Hand,
            RevealMissDestinationZone: TriggerZones.MainDeck);
        return true;
    }

    private static TriggerSpec ToTriggerSpec(string segment)
    {
        var heldEmptyRuneScore = RulePattern.Match(segment,
            @"^当你据守此处时，如果你的符文牌堆为空，则你获得([0-9一两二三四五六七八九十]+)分。?$",
            RegexOptions.CultureInvariant);
        if (heldEmptyRuneScore.Success)
            return new(TriggerKinds.BattlefieldHeldEmptyRuneScore, TriggerTimings.BattlefieldHeld,
                segment, TargetScope: TriggerTargetScopes.SourceBattlefieldUnits,
                RequiredEmptyZone: TriggerZones.RuneDeck,
                ScoreAmount: ParseChineseNumber(heldEmptyRuneScore.Groups[1].Value));

        var conquerDiscardRune = RulePattern.Match(segment,
            @"^当你征服此处时，你可以选择弃置一张手牌并召出一枚休眠的符文。?$",
            RegexOptions.CultureInvariant);
        if (conquerDiscardRune.Success)
            return new(TriggerKinds.BattlefieldConquerDiscardCallRune, TriggerTimings.BattlefieldConquered,
                segment, TargetScope: TriggerTargetScopes.ControlledHandCard, DiscardCount: 1,
                DiscardSourceZone: TriggerZones.Hand, DiscardDestinationZone: TriggerZones.Graveyard,
                RuneCallCount: 1, Optional: true);

        var heldDormantEquipment = RulePattern.Match(segment,
            @"^当我据守一处战场时，打出(?<count>[0-9一两二三四五六七八九十]+)个休眠的“(?<name>[^”]+)”装备指示物。?$",
            RegexOptions.CultureInvariant);
        if (heldDormantEquipment.Success && ParseChineseNumber(heldDormantEquipment.Groups["count"].Value) is > 0 and var dormantEquipmentCount)
            return new(TriggerKinds.UnitBattlefieldHeldCreateEquipment, TriggerTimings.BattlefieldHeld,
                segment, TargetScope: TriggerTargetScopes.SourceUnit, CreatedTokenCount: dormantEquipmentCount,
                CreatedTokenName: heldDormantEquipment.Groups["name"].Value,
                CreatedTokenDestination: TriggerTokenDestinations.OwnerBase, CreatedTokenExhausted: true);

        var heldEquipment = RulePattern.Match(segment,
            @"^当我据守一处战场时，打出(?<count>[0-9一两二三四五六七八九十]+)个“(?<name>[^”]+)”装备指示物到一处单一战场。?$",
            RegexOptions.CultureInvariant);
        if (heldEquipment.Success && ParseChineseNumber(heldEquipment.Groups["count"].Value) is > 0 and var equipmentCount)
            return new(TriggerKinds.UnitBattlefieldHeldCreateEquipment, TriggerTimings.BattlefieldHeld,
                segment, TargetScope: TriggerTargetScopes.SourceUnit, CreatedTokenCount: equipmentCount,
                CreatedTokenName: heldEquipment.Groups["name"].Value,
                CreatedTokenDestination: TriggerTokenDestinations.Battlefield, CreatedTokenExhausted: false);

        var playedHereToken = RulePattern.Match(segment,
            @"^(?:(?<play>当你打出我时)|(?<held>当我据守一处战场时))，在此处(?:额外)?打出(?:一名|一个)(?<ready>活跃的|处于活跃状态的)?(?<might>[1-9][0-9]*)\{\{S\}\}(?:的)?“(?<name>[^”]+)”(?:单位指示物)?(?:，它拥有\{\{(?<keyword>[^}]+)\}\})?。?$",
            RegexOptions.CultureInvariant);
        if (playedHereToken.Success)
            return new(playedHereToken.Groups["held"].Success ? TriggerKinds.UnitBattlefieldHeldCreateUnitHere
                    : TriggerKinds.SourceUnitPlayedOrScoredCreateUnit,
                playedHereToken.Groups["held"].Success ? TriggerTimings.BattlefieldHeld : TriggerTimings.SourceUnitPlayed,
                segment, TargetScope: TriggerTargetScopes.SourceUnit, CreatedTokenCount: 1,
                CreatedTokenName: playedHereToken.Groups["name"].Value,
                CreatedTokenPower: int.Parse(playedHereToken.Groups["might"].Value, CultureInfo.InvariantCulture),
                CreatedTokenDestination: TriggerTokenDestinations.SourceLocation,
                CreatedTokenExhausted: !playedHereToken.Groups["ready"].Success,
                CreatedTokenKeywords: playedHereToken.Groups["keyword"].Success ? [playedHereToken.Groups["keyword"].Value] : null);
        if (segment == "当你打出我时，或每回合首次你打出一件非指示物装备时，你可以选择让除我以外且处于休眠状态的一个物体变为活跃状态")
            return new(TriggerKinds.SourcePlayedOrFirstEquipmentReadyOtherObject, TriggerTimings.SourcePlayedOrFirstEquipmentPlayed,
                segment, TargetScope: TriggerTargetScopes.OtherExhaustedFieldObject, Optional: true,
                OncePerTurn: true, ExcludesTokens: true, ObjectReadyCount: 1);
        var playedOrScoredToken = RulePattern.Match(segment,
            @"^当你打出我时，或当我得分时，打出一名具有“(?<tag>[^”]+)”属性的(?<might>[1-9][0-9]*)\{\{S\}\}“(?<name>[^”]+)”。?$",
            RegexOptions.CultureInvariant);
        if (playedOrScoredToken.Success && int.TryParse(playedOrScoredToken.Groups["might"].Value, out var tokenMight))
            return new(TriggerKinds.SourceUnitPlayedOrScoredCreateUnit, TriggerTimings.SourceUnitPlayedOrScored, segment,
                TargetScope: TriggerTargetScopes.SourceUnit, CreatedTokenCount: 1,
                CreatedTokenName: playedOrScoredToken.Groups["name"].Value, CreatedTokenPower: tokenMight,
                CreatedTokenDestination: TriggerTokenDestinations.OwnerBase, CreatedTokenExhausted: true,
                CreatedTokenKeywords: [playedOrScoredToken.Groups["tag"].Value]);
        if (segment.TrimEnd('。') == "当我据守一处战场时，召出一枚符文")
            return new(TriggerKinds.UnitBattlefieldHeldCallRune, TriggerTimings.BattlefieldHeld, segment,
                TargetScope: TriggerTargetScopes.SourceUnit, RuneCallCount: 1);
        if (segment.TrimEnd('。') == "当我据守一处战场时，如果你在此处控制着正面朝下的卡牌，则获得1分")
            return new(TriggerKinds.UnitBattlefieldHeldScore, TriggerTimings.BattlefieldHeld, segment,
                TargetScope: TriggerTargetScopes.SourceUnit, ScoreAmount: 1, RequiresControlledFaceDownCardHere: true);
        var exactOtherFriendlyHeld = RulePattern.Match(segment,
            @"^当我据守一处战场时，如果(?:你在此处控制的|此处受你控制的)其他单位有且仅有(?<count>[0-9一两二三四五六七八九十]+)个，则(?:(?:抽(?<draw>[0-9一两二三四五六七八九十]+)张牌)|(?:你获得(?<score>[0-9一两二三四五六七八九十]+)分))[。]?$",
            RegexOptions.CultureInvariant);
        if (exactOtherFriendlyHeld.Success)
        {
            var draws = exactOtherFriendlyHeld.Groups["draw"].Success;
            return new TriggerSpec(draws ? TriggerKinds.UnitBattlefieldHeldDraw : TriggerKinds.UnitBattlefieldHeldScore,
                TriggerTimings.BattlefieldHeld, segment,
                "Exact other friendly battlefield-unit condition is checked at Hold capture, not when the independent ability resolves (CN383.2.a.1).",
                TargetScope: TriggerTargetScopes.SourceUnit,
                DrawCount: draws ? ParseChineseNumber(exactOtherFriendlyHeld.Groups["draw"].Value) : null,
                ScoreAmount: draws ? null : ParseChineseNumber(exactOtherFriendlyHeld.Groups["score"].Value),
                RequiredExactOtherFriendlyBattlefieldUnits: ParseChineseNumber(exactOtherFriendlyHeld.Groups["count"].Value));
        }

        var unitBattlefieldHeldDrawMatch = RulePattern.Match(
            segment,
            @"当我据守一处战场时，抽([0-9一两二三四五六七八九十]+)张牌。?$",
            RegexOptions.CultureInvariant);
        if (unitBattlefieldHeldDrawMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.UnitBattlefieldHeldDraw,
                TriggerTimings.BattlefieldHeld,
                segment,
                "Unit battlefield-held draw trigger parsed for B4 routing; execution is available through shared unit battlefield-held TriggerSpec resolution.",
                TargetScope: TriggerTargetScopes.SourceUnit,
                DrawCount: ParseChineseNumber(unitBattlefieldHeldDrawMatch.Groups[1].Value));
        }

        var unitBoonGrantedReadySelfMatch = RulePattern.Match(
            segment,
            @"当你给予我增益时，让我变为活跃状态。?$",
            RegexOptions.CultureInvariant);
        if (unitBoonGrantedReadySelfMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.UnitBoonGrantedReadySelf,
                TriggerTimings.UnitBoonGranted,
                segment,
                "Unit boon-granted ready-self trigger parsed for B5 routing; execution is available through shared unit boon-granted TriggerSpec resolution.",
                TargetScope: TriggerTargetScopes.SourceUnit,
                ReadiesSource: true);
        }

        var unitConquestGrantSelfBoonMatch = RulePattern.Match(
            segment,
            @"当(?:我被打出时、或|你打出我时，或)当我征服一处战场时，给予我增益。?$",
            RegexOptions.CultureInvariant);
        if (unitConquestGrantSelfBoonMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.UnitConquestGrantSelfBoon,
                TriggerTimings.UnitConquest,
                segment,
                "Unit conquest grant-self-boon trigger parsed for B3 routing; execution is available through shared unit-conquest TriggerSpec resolution.",
                TargetScope: TriggerTargetScopes.SourceUnit,
                BoonCount: 1);
        }

        var unitConquestReadySelfOnceMatch = RulePattern.Match(
            segment,
            @"每回合首次，当我征服一处战场时，让我变为活跃状态。?$",
            RegexOptions.CultureInvariant);
        if (unitConquestReadySelfOnceMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.UnitConquestReadySelfOncePerTurn,
                TriggerTimings.UnitConquest,
                segment,
                "Unit conquest ready-self once-per-turn trigger parsed for B3 routing; execution is available through shared unit-conquest TriggerSpec resolution.",
                TargetScope: TriggerTargetScopes.SourceUnit,
                OncePerTurn: true);
        }

        var unitConquestGrantFriendlyBoonMatch = RulePattern.Match(
            segment,
            @"当我征服一处战场时，给予一名友方单位(?:\{\{增益\}\}|增益)。?$",
            RegexOptions.CultureInvariant);
        if (unitConquestGrantFriendlyBoonMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.UnitConquestGrantFriendlyBoon,
                TriggerTimings.UnitConquest,
                segment,
                "Unit conquest grant-friendly-boon trigger parsed for B3 routing; execution is available through shared unit-conquest TriggerSpec resolution.",
                TargetScope: TriggerTargetScopes.ControlledUnitOnField,
                BoonCount: 1);
        }

        var unitConquestAdditionalActivationMatch = RulePattern.Match(
            segment,
            @"你征服此处时的征服效果额外触发([0-9一两二三四五六七八九十]+)次。?$",
            RegexOptions.CultureInvariant);
        if (unitConquestAdditionalActivationMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.UnitConquestAdditionalActivation,
                TriggerTimings.BattlefieldConquered,
                segment,
                "Unit conquest additional-activation trigger parsed for B3 routing; execution is available through shared unit-conquest TriggerSpec resolution when its controller conquers this battlefield.",
                TargetScope: TriggerTargetScopes.ControlledUnitsAtThisBattlefield,
                AdditionalTriggerCount: ParseChineseNumber(unitConquestAdditionalActivationMatch.Groups[1].Value));
        }

        var unitConquestFriendlyPowerUntilEndMatch = RulePattern.Match(
            segment,
            @"当我征服一处战场时，让一名友方单位本回合内\{\{S\}\}\+([0-9一两二三四五六七八九十]+)。?$",
            RegexOptions.CultureInvariant);
        if (unitConquestFriendlyPowerUntilEndMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.UnitConquestFriendlyPowerUntilEndOfTurn,
                TriggerTimings.UnitConquest,
                segment,
                "Unit conquest friendly-power trigger parsed for B3 routing; execution is available through shared unit-conquest TriggerSpec resolution.",
                TargetScope: TriggerTargetScopes.ControlledUnitOnField,
                PowerDelta: ParseChineseNumber(unitConquestFriendlyPowerUntilEndMatch.Groups[1].Value),
                Duration: TriggerDurations.UntilEndOfTurn);
        }

        var unitConquestDestroyEquipmentGrantSelfBoonMatch = RulePattern.Match(
            segment,
            @"当我征服一处战场时，你可以选择摧毁一件装备，以此给予我增益。?$",
            RegexOptions.CultureInvariant);
        if (unitConquestDestroyEquipmentGrantSelfBoonMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.UnitConquestDestroyEquipmentGrantSelfBoon,
                TriggerTimings.UnitConquest,
                segment,
                "Unit conquest destroy-equipment grant-self-boon trigger parsed for B3 routing; execution is available through shared unit-conquest TriggerSpec resolution.",
                TargetScope: TriggerTargetScopes.EquipmentOnField,
                DestroyCount: 1,
                BoonCount: 1,
                Optional: true);
        }

        if (RulePattern.IsMatch(segment,
            @"^每当你征服一处战场时，你可以选择弃置一张手牌，以此让此牌从废牌堆返回你的手牌。?$",
            RegexOptions.CultureInvariant))
        {
            return new TriggerSpec(
                TriggerKinds.ConquestDiscardReturnSelfFromGraveyard,
                TriggerTimings.BattlefieldConquered,
                segment,
                "CN 385.2: the source observes conquest only from its owner's graveyard; discard is a leading instruction cost.",
                DiscardCount: 1,
                DiscardSourceZone: TriggerZones.Hand,
                DiscardDestinationZone: TriggerZones.Graveyard,
                ReturnCount: 1,
                ReturnOriginZone: TriggerZones.Graveyard,
                ReturnDestinationZone: TriggerZones.Hand,
                Optional: true);
        }

        var unitConquestPayReturnSelfToHandMatch = RulePattern.Match(
            segment,
            @"每?当我征服一处战场时，你可以选择支付\{\{([0-9一两二三四五六七八九十]+)\}\}来让我返回所属的手牌。?$",
            RegexOptions.CultureInvariant);
        if (unitConquestPayReturnSelfToHandMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.UnitConquestPayReturnSelfToHand,
                TriggerTimings.UnitConquest,
                segment,
                "Unit conquest pay-return-self trigger parsed for B3 trigger-payment routing; execution is available through shared unit-conquest TriggerSpec resolution.",
                TargetScope: TriggerTargetScopes.SourceUnit,
                ManaCost: ParseChineseNumber(unitConquestPayReturnSelfToHandMatch.Groups[1].Value),
                ReturnCount: 1,
                ReturnOriginZone: TriggerZones.Battlefield,
                ReturnDestinationZone: TriggerZones.Hand,
                Optional: true);
        }

        var unitConquestPlayLowCostGraveyardSpellRecycleMatch = RulePattern.Match(
            segment,
            @"当我征服一处战场时，你可以选择从废牌堆中打出一张法力费用低于你当前分数的法术牌，无需支付其法力费用，然后将其回收（仍需支付所有符能费用）。?$",
            RegexOptions.CultureInvariant);
        if (unitConquestPlayLowCostGraveyardSpellRecycleMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.UnitConquestPlayLowCostGraveyardSpellRecycle,
                TriggerTimings.UnitConquest,
                segment,
                "Unit conquest play-low-cost-graveyard-spell trigger parsed for B3 targeting-stack-payment routing; execution is available for no-target draw, rune-call, base-unit token, base-unit token plus plain controller draw, and exact-one copy-target base-unit token representative paths through shared unit-conquest TriggerSpec resolution.",
                TargetScope: TriggerTargetScopes.ControlledSpellInGraveyard,
                PlayCount: 1,
                PlayOriginZone: TriggerZones.Graveyard,
                PlayDestinationZone: TriggerZones.Stack,
                PlayCardFilter: TriggerCardFilters.TagPrefix + "CARD_TYPE:SPELL",
                RequiresPlayedCardManaCostLessThanCurrentScore: true,
                IgnorePlayManaCost: true,
                PayPlayPowerCosts: true,
                RecyclePlayedCardOnResolution: true,
                Optional: true);
        }

        var unitConquestRecycleFriendlyPlayGraveyardMechanicalUnitMatch = RulePattern.Match(
            segment,
            @"当我征服一处战场时，你可以选择回收另一名友方单位，以此从废牌堆中打出一名“机械”属性单位，将其所需法力费用减去被回收单位的战力。?$",
            RegexOptions.CultureInvariant);
        if (unitConquestRecycleFriendlyPlayGraveyardMechanicalUnitMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.UnitConquestRecycleFriendlyPlayGraveyardMechanicalUnit,
                TriggerTimings.UnitConquest,
                segment,
                "Unit conquest recycle-friendly-unit play-graveyard-mechanical-unit trigger parsed for B3 payment/zone routing; execution is available for zero-mana-after-reduction representative paths through shared unit-conquest TriggerSpec resolution.",
                TargetScope: TriggerTargetScopes.OtherControlledUnitOnField,
                RecycleCount: 1,
                RecycleSourceZone: TriggerZones.Field,
                RecycleDestinationZone: TriggerZones.MainDeck,
                PlayCount: 1,
                PlayOriginZone: TriggerZones.Graveyard,
                PlayCardFilter: $"{TriggerCardFilters.TagPrefix}CARD_TYPE:UNIT;{TriggerCardFilters.TagPrefix}机械",
                ReducePlayManaCostByRecycledUnitPower: true,
                Optional: true);
        }

        var friendlyDestroyedDrawPut = RulePattern.Match(segment,
            @"^当一名友方单位被摧毁时，你可以选择让我变为休眠状态，以此抽(?<draw>[0-9一两二三四五六七八九十]+)张牌，然后将一张手牌放到主牌堆的顶部或底部。?$",
            RegexOptions.CultureInvariant);
        if (friendlyDestroyedDrawPut.Success)
            return new TriggerSpec(TriggerKinds.FriendlyUnitDestroyedExhaustDrawHandToDeck, TriggerTimings.UnitDestroyed, segment,
                TargetScope: TriggerTargetScopes.OtherFriendlyDestroyedUnit,
                DrawCount: ParseChineseNumber(friendlyDestroyedDrawPut.Groups["draw"].Value),
                ExhaustsSource: true, Optional: true);

        var controllerStunnedEnemyDraw = RulePattern.Match(segment,
            @"^每当你摧毁一名被眩晕的敌方单位时，你可以选择让(?:此牌|我)变为休眠状态，以此抽(?<draw>[0-9一两二三四五六七八九十]+)张牌。?$",
            RegexOptions.CultureInvariant);
        if (controllerStunnedEnemyDraw.Success)
            return new TriggerSpec(TriggerKinds.PlayerDestroysStunnedEnemyDraw, TriggerTimings.UnitDestroyed, segment,
                TargetScope: TriggerTargetScopes.EnemyDestroyedUnit,
                DrawCount: ParseChineseNumber(controllerStunnedEnemyDraw.Groups["draw"].Value),
                ExhaustsSource: true, Optional: true);
        if (RulePattern.IsMatch(segment,
                @"^每当一名拥有(?:\{\{)?增益(?:\}\})?的友方单位被摧毁时，给予另一名友方单位(?:\{\{)?增益(?:\}\})?。?$",
                RegexOptions.CultureInvariant))
            return new TriggerSpec(TriggerKinds.FriendlyBoonedUnitDestroyedBoonOther, TriggerTimings.UnitDestroyed, segment,
                TargetScope: TriggerTargetScopes.OtherControlledUnitOnField, BoonCount: 1);

        var stunnedEnemyDraw = RulePattern.Match(segment,
            @"^当一名被眩晕的敌方单位在此处被摧毁时，抽([0-9一两二三四五六七八九十]+)张牌。?$", RegexOptions.CultureInvariant);
        if (stunnedEnemyDraw.Success)
            return new TriggerSpec(TriggerKinds.UnitStunnedEnemyDestroyedHereDraw, TriggerTimings.UnitDestroyed, segment,
                TargetScope: TriggerTargetScopes.EnemyUnitHere, DrawCount: ParseChineseNumber(stunnedEnemyDraw.Groups[1].Value));
        if (RulePattern.IsMatch(segment, @"^当至少一名友方单位被摧毁时，给予一名友方单位\{\{增益\}\}。?$", RegexOptions.CultureInvariant))
            return new TriggerSpec(TriggerKinds.UnitFriendlyBatchDestroyedBoon, TriggerTimings.UnitDestroyed, segment,
                TargetScope: TriggerTargetScopes.ControlledUnitOnField, BoonCount: 1);

        var unitEnemyDestroyedHereCallRuneMatch = RulePattern.Match(
            segment,
            @"每回合一次，当此处有一名敌方单位被摧毁时，召出([0-9一两二三四五六七八九十]+)枚休眠的符文。?$",
            RegexOptions.CultureInvariant);
        if (unitEnemyDestroyedHereCallRuneMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.UnitEnemyDestroyedHereOncePerTurnCallRune,
                TriggerTimings.UnitDestroyed,
                segment,
                "A local enemy unit's destruction triggers a dormant rune call, once per source ability per turn.",
                TargetScope: TriggerTargetScopes.EnemyUnitHere,
                RuneCallCount: ParseChineseNumber(unitEnemyDestroyedHereCallRuneMatch.Groups[1].Value),
                OncePerTurn: true);
        }

        var unitFriendlyDestroyedGainExperienceMatch = RulePattern.Match(
            segment,
            @"当另一名友方单位被摧毁时，获得([0-9一两二三四五六七八九十]+)经验。?$",
            RegexOptions.CultureInvariant);
        if (unitFriendlyDestroyedGainExperienceMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.UnitFriendlyDestroyedGainExperience,
                TriggerTimings.UnitDestroyed,
                segment,
                "Unit friendly-destroyed gain-experience trigger parsed for destroyed-trigger routing; execution is available through shared unit-destroyed TriggerSpec resolution.",
                TargetScope: TriggerTargetScopes.OtherFriendlyDestroyedUnit,
                ExperienceCount: ParseChineseNumber(unitFriendlyDestroyedGainExperienceMatch.Groups[1].Value));
        }

        var unitFriendlyDestroyedPowerUntilEndMatch = RulePattern.Match(
            segment,
            @"当另一名友方单位被摧毁时，让我本回合内\{\{S\}\}\+([0-9一两二三四五六七八九十]+)。?$",
            RegexOptions.CultureInvariant);
        if (unitFriendlyDestroyedPowerUntilEndMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.UnitFriendlyDestroyedPowerUntilEndOfTurn,
                TriggerTimings.UnitDestroyed,
                segment,
                "Unit friendly-destroyed power trigger parsed for destroyed-trigger routing; execution is available through shared unit-destroyed TriggerSpec resolution.",
                TargetScope: TriggerTargetScopes.OtherFriendlyDestroyedUnit,
                PowerDelta: ParseChineseNumber(unitFriendlyDestroyedPowerUntilEndMatch.Groups[1].Value),
                Duration: TriggerDurations.UntilEndOfTurn);
        }

        var unitFirstFriendlyDestroyedDrawMatch = RulePattern.Match(
            segment,
            @"每回合首次：当你的友方单位被摧毁时，抽一张牌。?$",
            RegexOptions.CultureInvariant);
        if (unitFirstFriendlyDestroyedDrawMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.UnitFirstFriendlyDestroyedDrawOne,
                TriggerTimings.UnitDestroyed,
                segment,
                "Unit first-friendly-destroyed draw trigger parsed for destroyed-trigger routing; execution is available through shared unit-destroyed TriggerSpec resolution.",
                TargetScope: TriggerTargetScopes.OtherFriendlyDestroyedUnit,
                DrawCount: 1,
                OncePerTurn: true);
        }

        var unitDestroyedNonMinionCreateMinionMatch = RulePattern.Match(
            segment,
            @"如果我在场上，则每当你的另一名非“随从”单位被摧毁时，打出一名([0-9一两二三四五六七八九十]+)\{\{S\}\}的“随从”到你的基地。?$",
            RegexOptions.CultureInvariant);
        if (unitDestroyedNonMinionCreateMinionMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.UnitDestroyedNonMinionCreateMinion,
                TriggerTimings.UnitDestroyed,
                segment,
                "Unit destroyed non-minion create-minion trigger parsed for destroyed-trigger routing; execution is available through shared unit-destroyed TriggerSpec resolution.",
                TargetScope: TriggerTargetScopes.OtherFriendlyDestroyedUnit,
                ExcludesTokens: true,
                CreatedTokenCount: 1,
                CreatedTokenName: "随从",
                CreatedTokenPower: ParseChineseNumber(unitDestroyedNonMinionCreateMinionMatch.Groups[1].Value),
                CreatedTokenDestination: TriggerTokenDestinations.OwnerBase);
        }

        var unitLastBreathDrawIfAloneMatch = RulePattern.Match(
            segment,
            @"(?:\{\{绝念\}\}\s*[—-]\s*)?当我被摧毁时，如果此处没有其他友方单位，则抽一张牌。?$",
            RegexOptions.CultureInvariant);
        if (unitLastBreathDrawIfAloneMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.UnitLastBreathDrawIfAlone,
                TriggerTimings.UnitDestroyed,
                segment,
                "Unit last-breath draw-if-alone trigger parsed for destroyed-trigger routing; execution is available through shared unit-destroyed TriggerSpec resolution.",
                TargetScope: TriggerTargetScopes.SourceUnit,
                DrawCount: 1,
                RequiresNoOtherFriendlyUnitAtSamePosition: true);
        }

        var unitLastBreathDrawIfNotAloneMatch = RulePattern.Match(
            segment,
            @"(?:\{\{绝念>?\}\}\s*[—-]?\s*)?如果我被摧毁时未处于落单状态，则抽一张牌。?$",
            RegexOptions.CultureInvariant);
        if (unitLastBreathDrawIfNotAloneMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.UnitLastBreathDrawIfNotAlone,
                TriggerTimings.UnitDestroyed,
                segment,
                "Unit last-breath draw-if-not-alone trigger parsed for destroyed-trigger routing; execution is available through shared unit-destroyed TriggerSpec resolution.",
                TargetScope: TriggerTargetScopes.SourceUnit,
                DrawCount: 1,
                RequiresOtherFriendlyUnitAtSamePosition: true);
        }

        var unitLastBreathCreateBaseUnitMatch = RulePattern.Match(
            segment,
            @"(?:\{\{绝念>?\}\}\s*[—-]?\s*)?打出([0-9一两二三四五六七八九十]+)名([0-9一两二三四五六七八九十]+)\{\{S\}\}的?“([^”]+)”(?:单位指示物)?到你的基地(?:，它拥有\{\{([^}]+)\}\})?。?$",
            RegexOptions.CultureInvariant);
        if (unitLastBreathCreateBaseUnitMatch.Success)
        {
            var tokenCount = ParseChineseNumber(unitLastBreathCreateBaseUnitMatch.Groups[1].Value);
            var createdTokenPower = ParseChineseNumber(unitLastBreathCreateBaseUnitMatch.Groups[2].Value);
            var tokenName = unitLastBreathCreateBaseUnitMatch.Groups[3].Value;
            var tokenKeywords = unitLastBreathCreateBaseUnitMatch.Groups[4].Success
                && !string.IsNullOrWhiteSpace(unitLastBreathCreateBaseUnitMatch.Groups[4].Value)
                    ? new[] { unitLastBreathCreateBaseUnitMatch.Groups[4].Value }
                    : Array.Empty<string>();
            var kind = UnitLastBreathCreateBaseUnitKind(tokenName, tokenCount, createdTokenPower, tokenKeywords);
            if (!string.IsNullOrWhiteSpace(kind))
            {
                return new TriggerSpec(
                    kind,
                    TriggerTimings.UnitDestroyed,
                    segment,
                    "Unit last-breath create-base-unit trigger parsed for destroyed-trigger routing; execution is available through shared unit-destroyed TriggerSpec resolution.",
                    TargetScope: TriggerTargetScopes.SourceUnit,
                    CreatedTokenCount: tokenCount,
                    CreatedTokenName: tokenName,
                    CreatedTokenPower: createdTokenPower,
                    CreatedTokenDestination: TriggerTokenDestinations.OwnerBase,
                    CreatedTokenKeywords: tokenKeywords);
            }
        }

        var unitConquestOverkillCreateDormantGoldMatch = RulePattern.Match(
            segment,
            @"当我征服一处战场时，如果你给敌方单位分配了不低于([0-9一两二三四五六七八九十]+)点的过量伤害，则打出([0-9一两二三四五六七八九十]+)个休眠的“金币”装备指示物。?$",
            RegexOptions.CultureInvariant);
        if (unitConquestOverkillCreateDormantGoldMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.UnitConquestOverkillCreateDormantGold,
                TriggerTimings.UnitConquest,
                segment,
                "Unit conquest overkill create-dormant-Gold trigger parsed for B3 routing; execution is available through shared unit-conquest TriggerSpec resolution.",
                TargetScope: TriggerTargetScopes.SourceUnit,
                RequiredOverkillDamage: ParseChineseNumber(unitConquestOverkillCreateDormantGoldMatch.Groups[1].Value),
                CreatedTokenCount: ParseChineseNumber(unitConquestOverkillCreateDormantGoldMatch.Groups[2].Value),
                CreatedTokenName: "金币",
                CreatedTokenDestination: TriggerTokenDestinations.OwnerBase,
                CreatedTokenExhausted: true,
                CreatedTokenKeywords: ["反应"]);
        }

        var unitConquestAttackOverkillGainScoreMatch = RulePattern.Match(
            segment,
            @"当我通过进攻征服一处战场时，如果你给敌方单位造成过不低于([0-9一两二三四五六七八九十]+)点的过量伤害，则你获得的分数\+([0-9一两二三四五六七八九十]+)。?$",
            RegexOptions.CultureInvariant);
        if (unitConquestAttackOverkillGainScoreMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.UnitConquestAttackOverkillGainScore,
                TriggerTimings.UnitConquest,
                segment,
                "Unit conquest attack-overkill gain-score trigger parsed for B3 routing; execution is available through shared unit-conquest TriggerSpec resolution.",
                TargetScope: TriggerTargetScopes.SourceUnit,
                RequiredOverkillDamage: ParseChineseNumber(unitConquestAttackOverkillGainScoreMatch.Groups[1].Value),
                ScoreAmount: ParseChineseNumber(unitConquestAttackOverkillGainScoreMatch.Groups[2].Value));
        }

        var empoweredConquestScore = RulePattern.Match(segment,
            @"^\{\{已强化>\}\}\s*当我征服一处战场时，你获得(?<score>[0-9一两二三四五六七八九十]+)分。?$",
            RegexOptions.CultureInvariant);
        if (empoweredConquestScore.Success)
            return new TriggerSpec(TriggerKinds.UnitConquestEmpoweredGainScore,
                TriggerTimings.UnitConquest, segment, TargetScope: TriggerTargetScopes.SourceUnit,
                ScoreAmount: ParseChineseNumber(empoweredConquestScore.Groups["score"].Value), RequiresSourceEmpowered: true);

        var conquestPlayedTypesScore = RulePattern.Match(segment,
            @"^当我征服一处战场时，如果你在本回合内打出了一名非指示物单位、一件非指示物装备和一个法术，则你获得([0-9一两二三四五六七八九十]+)分。?$",
            RegexOptions.CultureInvariant);
        if (conquestPlayedTypesScore.Success)
            return new TriggerSpec(TriggerKinds.UnitConquestPlayedUnitEquipmentSpellGainScore,
                TriggerTimings.UnitConquest, segment,
                "Requires confirmed non-token unit, non-token equipment and spell plays by the controller in the current turn at conquest. A multi-type play may satisfy both permanent types.",
                TargetScope: TriggerTargetScopes.SourceUnit,
                ScoreAmount: ParseChineseNumber(conquestPlayedTypesScore.Groups[1].Value));

        var conquestUnit = RulePattern.Match(segment,
            @"^当我征服一处战场时，打出(?<count>[0-9一两二三四五六七八九十]+)名(?<power>\d+)\{\{S\}\}的“(?<name>[^”]+)”到你的基地。?$",
            RegexOptions.CultureInvariant);
        if (conquestUnit.Success)
            return new TriggerSpec(TriggerKinds.UnitConquestCreateUnitToken, TriggerTimings.UnitConquest, segment,
                TargetScope: TriggerTargetScopes.SourceUnit,
                CreatedTokenCount: ParseChineseNumber(conquestUnit.Groups["count"].Value),
                CreatedTokenPower: int.Parse(conquestUnit.Groups["power"].Value, CultureInfo.InvariantCulture),
                CreatedTokenName: conquestUnit.Groups["name"].Value,
                CreatedTokenDestination: TriggerTokenDestinations.OwnerBase, CreatedTokenExhausted: true);

        var unitConquestCreateDormantGoldMatch = RulePattern.Match(
            segment,
            @"当我征服一处战场时，打出([0-9一两二三四五六七八九十]+)?个休眠的“金币”装备指示物。?$",
            RegexOptions.CultureInvariant);
        if (unitConquestCreateDormantGoldMatch.Success)
        {
            var rawCount = unitConquestCreateDormantGoldMatch.Groups[1].Success
                && !string.IsNullOrWhiteSpace(unitConquestCreateDormantGoldMatch.Groups[1].Value)
                    ? unitConquestCreateDormantGoldMatch.Groups[1].Value
                    : "一";
            return new TriggerSpec(
                TriggerKinds.UnitConquestCreateDormantGold,
                TriggerTimings.UnitConquest,
                segment,
                "Unit conquest create-dormant-Gold trigger parsed for B3 routing; execution is available through shared unit-conquest TriggerSpec resolution.",
                TargetScope: TriggerTargetScopes.SourceUnit,
                CreatedTokenCount: ParseChineseNumber(rawCount),
                CreatedTokenName: "金币",
                CreatedTokenDestination: TriggerTokenDestinations.OwnerBase,
                CreatedTokenExhausted: true,
                CreatedTokenKeywords: ["反应"]);
        }

        var movedRecruit = RulePattern.Match(segment,
            @"^当我移动到一处战场时，在此处打出([0-9一两二三四五六七八九十]+)名([0-9一两二三四五六七八九十]+)\{\{S\}\}的“随从”(?:（它也位于此战场）)?。?$", RegexOptions.CultureInvariant);
        if (movedRecruit.Success)
            return new TriggerSpec(TriggerKinds.UnitMovedCreateUnitToken, TriggerTimings.UnitMoved, segment,
                TargetScope: TriggerTargetScopes.SourceUnit, CreatedTokenCount: ParseChineseNumber(movedRecruit.Groups[1].Value),
                CreatedTokenPower: ParseChineseNumber(movedRecruit.Groups[2].Value), CreatedTokenName: "随从",
                CreatedTokenDestination: TriggerTokenDestinations.SourceLocation, CreatedTokenExhausted: true, MovementDestinationZone: "BATTLEFIELD");
        var movedSprite = RulePattern.Match(segment,
            @"^当我移动时，在我移动的起点位置打出([0-9一两二三四五六七八九十]+)名([0-9一两二三四五六七八九十]+)\{\{S\}\}的“精灵”，它拥有\{\{瞬息\}\}。?$", RegexOptions.CultureInvariant);
        if (movedSprite.Success)
            return new TriggerSpec(TriggerKinds.UnitMovedCreateUnitToken, TriggerTimings.UnitMoved, segment,
                TargetScope: TriggerTargetScopes.SourceUnit, CreatedTokenCount: ParseChineseNumber(movedSprite.Groups[1].Value),
                CreatedTokenPower: ParseChineseNumber(movedSprite.Groups[2].Value), CreatedTokenName: "精灵",
                CreatedTokenDestination: TriggerTokenDestinations.MovementOrigin, CreatedTokenExhausted: true, CreatedTokenKeywords: ["瞬息"]);

        var opponentMovedDraw = RulePattern.Match(segment,
            @"^每当对手移动单位到我不在的其他战场时，你抽([0-9一两二三四五六七八九十]+)张牌。?(?:（基地不算作战场。）)?$", RegexOptions.CultureInvariant);
        if (opponentMovedDraw.Success)
            return new TriggerSpec(TriggerKinds.OpponentMovedToOtherBattlefieldDraw, TriggerTimings.UnitMoved, segment,
                TargetScope: TriggerTargetScopes.MovedUnit, DrawCount: ParseChineseNumber(opponentMovedDraw.Groups[1].Value),
                MovementDestinationZone: "BATTLEFIELD");

        var movedDiscardDraw = RulePattern.Match(segment,
            @"^(?:每当|当)我移动时，弃置([0-9一两二三四五六七八九十]+)张手牌，然后抽([0-9一两二三四五六七八九十]+)张牌。?$", RegexOptions.CultureInvariant);
        if (movedDiscardDraw.Success)
            return new TriggerSpec(TriggerKinds.UnitMovedDiscardDraw, TriggerTimings.UnitMoved, segment,
                TargetScope: TriggerTargetScopes.SourceUnit, DiscardCount: ParseChineseNumber(movedDiscardDraw.Groups[1].Value),
                DrawCount: ParseChineseNumber(movedDiscardDraw.Groups[2].Value));

        if (segment.TrimEnd('。') == "当我移动到一处战场时，让另一名友方单位在本回合内获得我的关键词和等同于我战力的+{{S}}加成")
            return new(TriggerKinds.UnitMovedGrantSourceKeywordsAndPower, TriggerTimings.UnitMoved, segment,
                TargetScope: TriggerTargetScopes.OtherFriendlyUnitOnField, Optional: false,
                Duration: TriggerDurations.UntilEndOfTurn, MovementDestinationZone: "BATTLEFIELD");
        var movedOtherPower = RulePattern.Match(segment,
            @"^当我移动到一处战场时，让另一名友方单位在本回合内\{\{S\}\}\+(?<power>[0-9一两二三四五六七八九十]+)。?$", RegexOptions.CultureInvariant);
        if (movedOtherPower.Success)
            return new(TriggerKinds.UnitMovedOtherFriendlyPowerModifier, TriggerTimings.UnitMoved, segment,
                TargetScope: TriggerTargetScopes.OtherFriendlyUnitOnField, Optional: false,
                PowerDelta: ParseChineseNumber(movedOtherPower.Groups["power"].Value),
                Duration: TriggerDurations.UntilEndOfTurn, MovementDestinationZone: "BATTLEFIELD");
        var movedBurnPower = RulePattern.Match(segment,
            @"^当我移动时，你可以选择\{\{燃烧(?<count>[0-9一两二三四五六七八九十]+)\}\}，以此给予我在本回合内\{\{S\}\}\+(?<power>[0-9一两二三四五六七八九十]+)。?$", RegexOptions.CultureInvariant);
        if (movedBurnPower.Success)
            return new(TriggerKinds.UnitMovedPowerModifier, TriggerTimings.UnitMoved, segment,
                TargetScope: TriggerTargetScopes.SourceUnit, MillCount: ParseChineseNumber(movedBurnPower.Groups["count"].Value),
                PowerDelta: ParseChineseNumber(movedBurnPower.Groups["power"].Value), Optional: true, Duration: TriggerDurations.UntilEndOfTurn);
        var movedDraw = RulePattern.Match(segment,
            @"^(?<empowered>\{\{已强化>\}\}\s*)?(?:每当|当)我移动时，(?:(?:如果你控制的符文数量不超过(?<runes>[0-9一两二三四五六七八九十]+)枚，则))?抽(?<count>[0-9一两二三四五六七八九十]+)张牌。?$", RegexOptions.CultureInvariant);
        if (movedDraw.Success)
            return new TriggerSpec(TriggerKinds.UnitMovedDraw, TriggerTimings.UnitMoved, segment,
                TargetScope: TriggerTargetScopes.SourceUnit, DrawCount: ParseChineseNumber(movedDraw.Groups["count"].Value),
                RequiresSourceEmpowered: movedDraw.Groups["empowered"].Success ? true : null,
                MaximumControlledRunes: movedDraw.Groups["runes"].Success ? ParseChineseNumber(movedDraw.Groups["runes"].Value) : null);
        var movedExperience = RulePattern.Match(segment,
            @"^(?:每当|当)我移动(至战场)?时，获得([0-9一两二三四五六七八九十]+)经验。?$", RegexOptions.CultureInvariant);
        if (movedExperience.Success)
            return new TriggerSpec(TriggerKinds.UnitMovedGainExperience, TriggerTimings.UnitMoved, segment,
                TargetScope: TriggerTargetScopes.SourceUnit, ExperienceCount: ParseChineseNumber(movedExperience.Groups[2].Value),
                MovementDestinationZone: movedExperience.Groups[1].Success ? "BATTLEFIELD" : null);
        var movedPower = RulePattern.Match(segment,
            @"^(?:每当|当)我从一处战场向其他位置移动时，让我本回合内\{\{S\}\}\+([0-9一两二三四五六七八九十]+)。?$", RegexOptions.CultureInvariant);
        if (movedPower.Success)
            return new TriggerSpec(TriggerKinds.UnitMovedPowerModifier, TriggerTimings.UnitMoved, segment,
                TargetScope: TriggerTargetScopes.SourceUnit, PowerDelta: ParseChineseNumber(movedPower.Groups[1].Value),
                Duration: TriggerDurations.UntilEndOfTurn, MovementOriginZone: "BATTLEFIELD");

        var movedToBattlefieldPower = RulePattern.Match(segment,
            @"^(?:每当|当)我移动到一处战场时，给予我在本回合内\{\{S\}\}\+(?<amount>[0-9一两二三四五六七八九十]+)。?$", RegexOptions.CultureInvariant);
        if (movedToBattlefieldPower.Success)
            return new TriggerSpec(TriggerKinds.UnitMovedPowerModifier, TriggerTimings.UnitMoved, segment,
                TargetScope: TriggerTargetScopes.SourceUnit, PowerDelta: ParseChineseNumber(movedToBattlefieldPower.Groups["amount"].Value),
                Duration: TriggerDurations.UntilEndOfTurn, MovementDestinationZone: "BATTLEFIELD");

        var unitMovedCreateDormantGoldMatch = RulePattern.Match(
            segment,
            @"每当(?:我|其)移动时，打出([0-9一两二三四五六七八九十]+)?个休眠的“金币”装备指示物。?$",
            RegexOptions.CultureInvariant);
        if (unitMovedCreateDormantGoldMatch.Success)
        {
            var rawCount = unitMovedCreateDormantGoldMatch.Groups[1].Success
                && !string.IsNullOrWhiteSpace(unitMovedCreateDormantGoldMatch.Groups[1].Value)
                    ? unitMovedCreateDormantGoldMatch.Groups[1].Value
                    : "一";
            return new TriggerSpec(
                TriggerKinds.UnitMovedCreateDormantGold,
                TriggerTimings.UnitMoved,
                segment,
                "Unit moved create-dormant-Gold trigger parsed for movement-trigger routing; execution is available through shared unit-moved TriggerSpec resolution.",
                TargetScope: TriggerTargetScopes.SourceUnit,
                CreatedTokenCount: ParseChineseNumber(rawCount),
                CreatedTokenName: "金币",
                CreatedTokenDestination: TriggerTokenDestinations.OwnerBase,
                CreatedTokenExhausted: true,
                CreatedTokenKeywords: ["反应"]);
        }

        var handCardsDiscardedReadySourcePowerMatch = RulePattern.Match(
            segment,
            @"每当你弃置任意数量的手牌时，让我变为活跃状态，且本回合内\{\{S\}\}\+([0-9一两二三四五六七八九十]+)。?$",
            RegexOptions.CultureInvariant);
        if (handCardsDiscardedReadySourcePowerMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.HandCardsDiscardedReadySourcePower,
                TriggerTimings.HandCardsDiscarded,
                segment,
                "Hand-discard ready-source power trigger parsed for discard-trigger routing; execution is available through shared hand-discard TriggerSpec resolution.",
                TargetScope: TriggerTargetScopes.SourceUnit,
                PowerDelta: ParseChineseNumber(handCardsDiscardedReadySourcePowerMatch.Groups[1].Value),
                Duration: TriggerDurations.UntilEndOfTurn,
                ReadiesSource: true);
        }

        var unitArmamentAttachedPayDrawMatch = RulePattern.Match(
            segment,
            @"当你为我贴附武装时，可以选择支付\{\{([0-9一两二三四五六七八九十]+)\}\}，以此抽([0-9一两二三四五六七八九十]+)张牌。?$",
            RegexOptions.CultureInvariant);
        if (unitArmamentAttachedPayDrawMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.UnitArmamentAttachedPayDraw,
                TriggerTimings.UnitArmamentAttached,
                segment,
                "Unit armament-attached pay-draw trigger parsed for trigger-payment routing; execution is available through shared unit trigger-payment TriggerSpec resolution.",
                TargetScope: TriggerTargetScopes.FriendlyEquipment,
                ManaCost: ParseChineseNumber(unitArmamentAttachedPayDrawMatch.Groups[1].Value),
                DrawCount: ParseChineseNumber(unitArmamentAttachedPayDrawMatch.Groups[2].Value),
                Optional: true);
        }

        var selfMightEmpower = RulePattern.Match(segment,
            @"^当我的战力变为(?<threshold>[1-9][0-9]*)或以上时，强化我。?(?:（[^）]*）)?$",
            RegexOptions.CultureInvariant);
        if (selfMightEmpower.Success && int.TryParse(selfMightEmpower.Groups["threshold"].Value, out var empowerThreshold))
            return new TriggerSpec(TriggerKinds.SourceMightReachedEmpower, TriggerTimings.SourceMightReached,
                segment, TargetScope: TriggerTargetScopes.SourceUnit, RequiredPowerThreshold: empowerThreshold);

        var legendBecameMightyRune = RulePattern.Match(segment,
            @"当你的一名单位变为\{\{强力\}\}时，你可以选择让我变为休眠状态，以此召出一枚休眠的符文(?:。?（战力达到([0-9一两二三四五六七八九十]+)或以上时，即为强力单位。）)?。?$",
            RegexOptions.CultureInvariant);
        if (legendBecameMightyRune.Success)
            return new TriggerSpec(TriggerKinds.ControlledUnitBecamePowerfulExhaustCallRune,
                TriggerTimings.ControlledUnitBecamePowerful, segment,
                "Capture a current-Might crossing; exhaust the source at confirmation, then respond before channeling.",
                TargetScope: TriggerTargetScopes.ControlledUnitOnField, ExhaustsSource: true,
                RuneCallCount: 1, RequiredPowerThreshold: legendBecameMightyRune.Groups[1].Success
                    ? ParseChineseNumber(legendBecameMightyRune.Groups[1].Value) : PowerfulUnitPowerThreshold, Optional: true);

        var unitControlledUnitPowerfulPayReadyMatch = RulePattern.Match(
            segment,
            @"当你控制的一名单位变为\{\{强力\}\}时，你可以选择支付\{\{([^}]+)\}\}，以此让其变为活跃状态(?:。?（战力达到([0-9一两二三四五六七八九十]+)或以上时，即为强力单位。）)?。?$",
            RegexOptions.CultureInvariant);
        if (unitControlledUnitPowerfulPayReadyMatch.Success
            && TryParsePowerTrait(unitControlledUnitPowerfulPayReadyMatch.Groups[1].Value, out var powerTrait))
        {
            var requiredPowerThreshold = unitControlledUnitPowerfulPayReadyMatch.Groups[2].Success
                ? ParseChineseNumber(unitControlledUnitPowerfulPayReadyMatch.Groups[2].Value)
                : PowerfulUnitPowerThreshold;
            return new TriggerSpec(
                TriggerKinds.UnitControlledUnitPowerfulPayPowerReady,
                TriggerTimings.ControlledUnitBecamePowerful,
                segment,
                "Unit controlled-unit becomes-powerful pay-power ready trigger parsed for trigger-payment routing; execution is available through shared unit trigger-payment TriggerSpec resolution.",
                TargetScope: TriggerTargetScopes.ControlledUnitOnField,
                PowerCost: 1,
                PowerCostTrait: powerTrait,
                RequiredPowerThreshold: requiredPowerThreshold,
                UnitReadyCount: 1,
                Optional: true);
        }

        var enemyAttackMight = RulePattern.Match(segment,
            @"^当敌方单位进攻你控制的战场时[，,]\s*(?:让|给予)其(?:在)?本回合内\{\{S\}\}(?<delta>-\d+)[，,]\s*不得低于(?<minimum>\d+)\{\{S\}\}[。.]?$",
            RegexOptions.CultureInvariant);
        if (enemyAttackMight.Success && int.TryParse(enemyAttackMight.Groups["delta"].Value, out var enemyAttackDelta)
            && enemyAttackDelta < 0 && int.TryParse(enemyAttackMight.Groups["minimum"].Value, out var enemyAttackMinimum) && enemyAttackMinimum > 0)
            return new TriggerSpec(TriggerKinds.EnemyAttackPowerModifier, TriggerTimings.EnemyAttacksControlledBattlefield, segment,
                "Capture each enemy attacker when it attacks a controlled battlefield; its automatic reference is not a chosen target.",
                TargetScope: TriggerTargetScopes.TriggeringAttacker, PowerDelta: enemyAttackDelta,
                Duration: "UNTIL_END_OF_TURN", MinimumPowerAfterModifier: enemyAttackMinimum);

        if (RulePattern.IsMatch(segment, @"^当我进攻或防守时[，,]\s*让此处你控制的一名单位在本回合内\{\{坚守\}\}数值翻倍[。.]?$",
            RegexOptions.CultureInvariant))
            return new TriggerSpec(TriggerKinds.UnitAttackOrDefendDoubleFriendlyKeywordHere, TriggerTimings.UnitAttackOrDefend,
                segment, "Add the current numeric keyword value as a fixed turn modifier (CN433.1.a).",
                TargetScope: TriggerTargetScopes.FriendlyUnitHere, Duration: "UNTIL_END_OF_TURN",
                GrantedKeyword: "坚守");

        var combatMight = RulePattern.Match(segment,
            @"^当我进攻或防守时[，,]\s*(?:让|给予)此处的一名敌方单位(?:在)?本回合内\{\{S\}\}(?<delta>-\d+)[，,]\s*不得低于(?<minimum>\d+)\{\{S\}\}[。.]?$",
            RegexOptions.CultureInvariant);
        if (combatMight.Success && int.TryParse(combatMight.Groups["delta"].Value, out var combatDelta)
            && combatDelta < 0 && int.TryParse(combatMight.Groups["minimum"].Value, out var combatMinimum) && combatMinimum > 0)
            return new TriggerSpec(TriggerKinds.UnitAttackOrDefendPowerModifier, TriggerTimings.UnitAttackOrDefend, segment,
                "Confirm one local enemy before responses; capture current Might reduction at resolution until turn end.",
                TargetScope: TriggerTargetScopes.EnemyUnitHere, PowerDelta: combatDelta,
                Duration: "UNTIL_END_OF_TURN", MinimumPowerAfterModifier: combatMinimum);

        if (RulePattern.IsMatch(segment, @"^当你征服此处时，你在本回合内打出的下一名单位具有\{\{急速\}\}[。.]?(?:（.*）)?$", RegexOptions.CultureInvariant))
            return new TriggerSpec(TriggerKinds.BattlefieldConquerNextUnitHaste, TriggerTimings.BattlefieldConquered,
                segment, GrantedKeyword: "急速", Duration: TriggerDurations.UntilEndOfTurn);

        var firstLocalDeathToken = RulePattern.Match(segment,
            @"^于每名玩家，当每回合首次有其控制的一名非指示物单位在此处被摧毁时，该玩家将([0-9一两二三四五六七八九十]+)名([0-9]+)\{\{S\}\}的“随从”单位指示物打出到其基地[。.]?$",
            RegexOptions.CultureInvariant);
        if (firstLocalDeathToken.Success)
            return new TriggerSpec(TriggerKinds.BattlefieldFirstNonTokenDestroyedCreateMinion,
                TriggerTimings.UnitDestroyed, segment, "每名玩家分别记录在此处首次摧毁的非指示物单位。",
                TargetScope: TriggerTargetScopes.EachPlayer, OncePerTurn: true, ExcludesTokens: true,
                CreatedTokenCount: ParseChineseNumber(firstLocalDeathToken.Groups[1].Value),
                CreatedTokenPower: int.Parse(firstLocalDeathToken.Groups[2].Value), CreatedTokenName: "随从",
                CreatedTokenDestination: TriggerTokenDestinations.OwnerBase);

        var standbyHiddenToken = RulePattern.Match(segment,
            @"当你在此处布置一张\{\{待命\}\}卡牌时，打出([0-9一两二三四五六七八九十]+)个休眠的“([^”]+)”装备指示物",
            RegexOptions.CultureInvariant);
        if (standbyHiddenToken.Success)
            return new TriggerSpec(TriggerKinds.BattlefieldStandbyHiddenCreateEquipmentToken,
                TriggerTimings.StandbyHidden, segment, "在此处布置待命后，排队装备指示物触发技能。",
                CreatedTokenCount: ParseChineseNumber(standbyHiddenToken.Groups[1].Value),
                CreatedTokenName: standbyHiddenToken.Groups[2].Value, CreatedTokenExhausted: true,
                CreatedTokenDestination: TriggerTokenDestinations.OwnerBase);

        var attackKeywordDamage = RulePattern.Match(segment,
            @"^当我进攻时[，,]\s*对此处的一名敌方单位造成等同于我(?:\{\{(?<keyword>强攻|坚守)\}\}|(?<keyword>强攻|坚守))数值的伤害[。.]?$",
            RegexOptions.CultureInvariant);
        if (attackKeywordDamage.Success)
            return new TriggerSpec(TriggerKinds.UnitAttackSourceKeywordDamage, TriggerTimings.UnitAttack,
                segment, TargetScope: TriggerTargetScopes.EnemyUnitHere,
                DamageSourceKeyword: attackKeywordDamage.Groups["keyword"].Value);

        var attackFixedDamage = RulePattern.Match(segment,
            @"^当我进攻时[，,]\s*对此处的一名敌方单位造成([1-9][0-9]*)点伤害[。.]?$",
            RegexOptions.CultureInvariant);
        if (attackFixedDamage.Success)
            return new TriggerSpec(TriggerKinds.UnitAttackFixedDamage, TriggerTimings.UnitAttack,
                segment, TargetScope: TriggerTargetScopes.EnemyUnitHere,
                DamageAmount: int.Parse(attackFixedDamage.Groups[1].Value));

        if (RulePattern.IsMatch(segment,
            @"^当我进攻时[，,]\s*对此处的一名敌方单位造成等同于我战力的伤害[。.]?$",
            RegexOptions.CultureInvariant))
            return new TriggerSpec(TriggerKinds.UnitAttackSourceMightDamage, TriggerTimings.UnitAttack,
                segment, TargetScope: TriggerTargetScopes.EnemyUnitHere);

        if (RulePattern.IsMatch(segment,
            @"^当我进攻或防守时[，,]\s*对此处的一名敌方单位造成等同于我战力的伤害[。.]?$",
            RegexOptions.CultureInvariant))
            return new TriggerSpec(TriggerKinds.UnitAttackOrDefendSourceMightDamage, TriggerTimings.UnitAttackOrDefend,
                segment, TargetScope: TriggerTargetScopes.EnemyUnitHere);

        if (RulePattern.IsMatch(segment,
            @"^当我进攻或防守时[，,]\s*对此处的所有敌方单位各造成等同于我战力的伤害[。.]?$",
            RegexOptions.CultureInvariant))
            return new TriggerSpec(TriggerKinds.UnitAttackOrDefendSourceMightDamageAllEnemyUnitsHere,
                TriggerTimings.UnitAttackOrDefend, segment,
                "Damage all enemies at the source's current location using its current Might; no targets are chosen.",
                TargetScope: TriggerTargetScopes.AllEnemyUnitsHere);

        var empoweredAttackDestroy = RulePattern.Match(segment,
            @"^\{\{已强化>\}\}\s*当我进攻时[，,]\s*摧毁此处一名战力低于我的敌方单位[。.]?$",
            RegexOptions.CultureInvariant);
        if (empoweredAttackDestroy.Success)
            return new TriggerSpec(TriggerKinds.UnitEmpoweredAttackDestroyWeakerEnemyHere, TriggerTimings.UnitAttack, segment,
                "When an empowered unit attacks, confirm a weaker local enemy before responses and recheck the target on resolution.",
                TargetScope: TriggerTargetScopes.EnemyUnitHere, RequiresSourceEmpowered: true);
        if (RulePattern.IsMatch(segment,
            @"^当我进攻时[，,]\s*你可以选择将你控制的一名单位移动到我(?:所在的|的)战场[。.]?$",
            RegexOptions.CultureInvariant))
            return new TriggerSpec(TriggerKinds.UnitAttackMoveControlledUnitToSourceBattlefield, TriggerTimings.UnitAttack,
                segment, "Confirm an optional friendly target before responses; move it to the source's current battlefield (CN359.3.f.2).",
                TargetScope: TriggerTargetScopes.ControlledUnitOnField, Optional: true, MovementDestinationZone: "BATTLEFIELD");
        var attackStun = RulePattern.Match(segment,
            @"^当我进攻时[，,]\s*(?:\{\{眩晕\}\}|眩晕)此处的一名敌方单位[。.]?$",
            RegexOptions.CultureInvariant);
        if (attackStun.Success)
            return new TriggerSpec(TriggerKinds.UnitAttackStunEnemyHere, TriggerTimings.UnitAttack, segment,
                "Confirm one local enemy before responses; stun that same unit on resolution.",
                TargetScope: TriggerTargetScopes.EnemyUnitHere, ManaCost: 0, Optional: false);
        var attackMightDamage = RulePattern.Match(segment,
            @"^当我进攻时[，,]\s*你可以选择消耗(?<experience>[0-9一两二三四五六七八九十]+)经验[，,]\s*以此对此处的一名敌方单位造成等同于我战力的伤害[。.]?$",
            RegexOptions.CultureInvariant);
        if (attackMightDamage.Success)
            return new TriggerSpec(TriggerKinds.UnitAttackPayExperienceSourceMightDamage, TriggerTimings.UnitAttack, segment,
                TargetScope: TriggerTargetScopes.EnemyUnitHere, Optional: true,
                ExperienceCost: ParseChineseNumber(attackMightDamage.Groups["experience"].Value));

        var attackAreaDamage = RulePattern.Match(segment,
            @"^当我进攻时[，,]\s*(?:如果你控制的符文数量不超过(?<runes>[0-9一两二三四五六七八九十]+)枚[，,]\s*则)?\s*对此处的所有敌方单位各造成(?<damage>[0-9一两二三四五六七八九十]+)点伤害[。.]?$",
            RegexOptions.CultureInvariant);
        if (attackAreaDamage.Success)
            return new TriggerSpec(TriggerKinds.UnitAttackDamageAllEnemyUnitsHere, TriggerTimings.UnitAttack, segment,
                "Check the rune condition when the unit first attacks; damage all enemies at the source's current location on resolution.",
                TargetScope: TriggerTargetScopes.AllEnemyUnitsHere,
                DamageAmount: ParseChineseNumber(attackAreaDamage.Groups["damage"].Value),
                MaximumControlledRunes: attackAreaDamage.Groups["runes"].Success
                    ? ParseChineseNumber(attackAreaDamage.Groups["runes"].Value) : null);

        var attackDistributedDamage = RulePattern.Match(segment,
            @"当我进攻时，对此处的敌方单位造成共计([0-9]+)点伤害，可在多名敌方单位之间分摊。?$",
            RegexOptions.CultureInvariant);
        if (attackDistributedDamage.Success)
            return new TriggerSpec(TriggerKinds.UnitAttackDistributedDamage, TriggerTimings.UnitAttack, segment,
                "Targets are confirmed before responses; positive damage amounts are assigned only at resolution (355.14).",
                TargetScope: TriggerTargetScopes.EnemyUnitHere,
                DamageAmount: int.Parse(attackDistributedDamage.Groups[1].Value, CultureInfo.InvariantCulture));

        var unitAttackPayPowerModifierMatch = RulePattern.Match(
            segment,
            @"当我进攻时，你可以选择支付\{\{([0-9一两二三四五六七八九十]+)\}\}，以此让此处的一名单位在本回合内\{\{S\}\}-([0-9一两二三四五六七八九十]+)。?$",
            RegexOptions.CultureInvariant);
        if (unitAttackPayPowerModifierMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.UnitAttackPayPowerModifier,
                TriggerTimings.UnitAttack,
                segment,
                "Unit attack pay-power-modifier trigger parsed for trigger-payment routing; execution is available through shared unit trigger-payment TriggerSpec resolution.",
                TargetScope: TriggerTargetScopes.UnitAtThisBattlefield,
                PowerDelta: -ParseChineseNumber(unitAttackPayPowerModifierMatch.Groups[2].Value),
                Duration: TriggerDurations.UntilEndOfTurn,
                ManaCost: ParseChineseNumber(unitAttackPayPowerModifierMatch.Groups[1].Value),
                Optional: true);
        }

        var unitConquestDrawOrCallRuneMatch = RulePattern.Match(
            segment,
            @"当我征服一处战场时，抽([0-9一两二三四五六七八九十]+)张牌或召出([0-9一两二三四五六七八九十]+)枚休眠的符文。?$",
            RegexOptions.CultureInvariant);
        if (unitConquestDrawOrCallRuneMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.UnitConquestDrawOneOrCallRune,
                TriggerTimings.UnitConquest,
                segment,
                "Unit conquest draw-or-call-rune trigger parsed for B3 routing; execution is available through shared unit-conquest TriggerSpec resolution.",
                TargetScope: TriggerTargetScopes.SourceUnit,
                DrawCount: ParseChineseNumber(unitConquestDrawOrCallRuneMatch.Groups[1].Value),
                RuneCallCount: ParseChineseNumber(unitConquestDrawOrCallRuneMatch.Groups[2].Value));
        }

        var conquestResources = RulePattern.Match(segment,
            @"^当我征服一处战场时，\{\{获得\}\}(?<resources>(?:\{\{(?:A|[0-9]+)\}\})+)。?(?:（获得费用资源的技能无法成为其他法术的反应目标。）)?$",
            RegexOptions.CultureInvariant);
        if (conquestResources.Success)
        {
            var resources = Regex.Matches(conquestResources.Groups["resources"].Value, @"\{\{(?<value>A|[0-9]+)\}\}");
            return new TriggerSpec(TriggerKinds.UnitConquestGainResources, TriggerTimings.UnitConquest, segment,
                "Conquest resource skills resolve immediately under CN430.2, without a response window.",
                ManaDelta: resources.Where(m => m.Groups["value"].Value != "A").Sum(m => int.Parse(m.Groups["value"].Value)),
                GeneratedPower: resources.Count(m => m.Groups["value"].Value == "A"));
        }

        var conquestEquipmentRune = RulePattern.Match(segment,
            @"^当我征服一处战场时，如果此处有拥有\{\{(?<keyword>[^{}]+)\}\}的友方装备，则召出(?<count>[0-9一两二三四五六七八九十]+)枚休眠的符文。?$",
            RegexOptions.CultureInvariant);
        if (conquestEquipmentRune.Success)
            return new TriggerSpec(TriggerKinds.UnitConquestCallRune, TriggerTimings.UnitConquest, segment,
                "Capture the local friendly equipment keyword condition at conquest; call dormant runes after responses.",
                RuneCallCount: ParseChineseNumber(conquestEquipmentRune.Groups["count"].Value),
                RequiredFriendlyEquipmentKeywordHere: conquestEquipmentRune.Groups["keyword"].Value);

        var unitConquestDrawMatch = RulePattern.Match(
            segment,
            @"当我征服一处战场时，抽([0-9一两二三四五六七八九十]+)张牌。?$",
            RegexOptions.CultureInvariant);
        if (unitConquestDrawMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.UnitConquestDrawOne,
                TriggerTimings.UnitConquest,
                segment,
                "Unit conquest draw-one trigger parsed for B3 routing; execution is available through shared unit-conquest TriggerSpec resolution.",
                TargetScope: TriggerTargetScopes.SourceUnit,
                DrawCount: ParseChineseNumber(unitConquestDrawMatch.Groups[1].Value));
        }

        var battlefieldConquerMillMatch = RulePattern.Match(
            segment,
            @"当你征服此处时，将你主牌堆顶部的([0-9一两二三四五六七八九十]+)张牌放入废牌堆",
            RegexOptions.CultureInvariant);
        if (battlefieldConquerMillMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.BattlefieldConquerMill,
                TriggerTimings.BattlefieldConquered,
                segment,
                "Battlefield conquered mill trigger parsed for B4 routing; execution is available when engine support reads BehaviorSpec.Triggers.",
                MillCount: ParseChineseNumber(battlefieldConquerMillMatch.Groups[1].Value),
                MillSourceZone: TriggerZones.MainDeck,
                MillDestinationZone: TriggerZones.Graveyard);
        }

        var battlefieldConquerRecycleRuneMatch = RulePattern.Match(
            segment,
            @"当你征服此处时，回收一枚你的符文",
            RegexOptions.CultureInvariant);
        if (battlefieldConquerRecycleRuneMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.BattlefieldConquerRecycleRune,
                TriggerTimings.BattlefieldConquered,
                segment,
                "Battlefield conquered recycle-rune trigger parsed for B4 routing; execution is available when engine support reads BehaviorSpec.Triggers.",
                TargetScope: TriggerTargetScopes.OwnedRuneInBase,
                RecycleCount: 1,
                RecycleSourceZone: TriggerZones.Base,
                RecycleDestinationZone: TriggerZones.RuneDeck);
        }

        var battlefieldConquerConsumeBoonDrawMatch = RulePattern.Match(
            segment,
            @"当你征服此处时，你可以选择消耗([0-9一两二三四五六七八九十]+)个增益，以此抽([0-9一两二三四五六七八九十]+)张牌",
            RegexOptions.CultureInvariant);
        if (battlefieldConquerConsumeBoonDrawMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.BattlefieldConquerConsumeBoonDraw,
                TriggerTimings.BattlefieldConquered,
                segment,
                "Battlefield conquered consume-boon draw trigger parsed for B4 routing; execution is available as an auto-resolution representative path when engine support reads BehaviorSpec.Triggers.",
                TargetScope: TriggerTargetScopes.ControlledBoonUnitOnField,
                DrawCount: ParseChineseNumber(battlefieldConquerConsumeBoonDrawMatch.Groups[2].Value),
                ConsumedBoonCount: ParseChineseNumber(battlefieldConquerConsumeBoonDrawMatch.Groups[1].Value));
        }

        var battlefieldConquerDiscardDrawMatch = RulePattern.Match(
            segment,
            @"当你征服此处时，弃置([0-9一两二三四五六七八九十]+)张手牌，然后抽([0-9一两二三四五六七八九十]+)张牌",
            RegexOptions.CultureInvariant);
        if (battlefieldConquerDiscardDrawMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.BattlefieldConquerDiscardDraw,
                TriggerTimings.BattlefieldConquered,
                segment,
                "Battlefield conquered discard-draw trigger parsed for B4 routing; execution is available as an auto-resolution representative path when engine support reads BehaviorSpec.Triggers.",
                TargetScope: TriggerTargetScopes.ControlledHandCard,
                DrawCount: ParseChineseNumber(battlefieldConquerDiscardDrawMatch.Groups[2].Value),
                DiscardCount: ParseChineseNumber(battlefieldConquerDiscardDrawMatch.Groups[1].Value),
                DiscardSourceZone: TriggerZones.Hand,
                DiscardDestinationZone: TriggerZones.Graveyard);
        }

        var battlefieldConquerDrawForOtherBattlefieldsMatch = RulePattern.Match(
            segment,
            @"当你征服此处时，你和盟友每控制一处其他战场，你便抽([0-9一两二三四五六七八九十]+)张牌",
            RegexOptions.CultureInvariant);
        if (battlefieldConquerDrawForOtherBattlefieldsMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.BattlefieldConquerDrawForOtherBattlefields,
                TriggerTimings.BattlefieldConquered,
                segment,
                "Battlefield conquered draw-for-other-battlefields trigger parsed for B4 routing; execution is available when engine support reads BehaviorSpec.Triggers.",
                TargetScope: TriggerTargetScopes.OtherControlledBattlefields,
                DrawCountPerParticipant: ParseChineseNumber(battlefieldConquerDrawForOtherBattlefieldsMatch.Groups[1].Value));
        }

        var lowRunesConquest = RulePattern.Match(segment,
            @"当你征服此处时，如果你控制的符文数量不多于(?<runes>[0-9一两二三四五六七八九十]+)枚，则你可以选择支付\{\{(?<mana>[0-9一两二三四五六七八九十]+)\}\}，以此抽(?<draw>[0-9一两二三四五六七八九十]+)张牌",
            RegexOptions.CultureInvariant);
        if (lowRunesConquest.Success)
            return new TriggerSpec(TriggerKinds.BattlefieldConquerLowRunesPayDraw, TriggerTimings.BattlefieldConquered,
                segment, "Optional conquest draw with a captured controlled-rune ceiling.",
                ManaCost: ParseChineseNumber(lowRunesConquest.Groups["mana"].Value),
                DrawCount: ParseChineseNumber(lowRunesConquest.Groups["draw"].Value),
                Optional: true, MaximumControlledRunes: ParseChineseNumber(lowRunesConquest.Groups["runes"].Value));
        var heldBurn = RulePattern.Match(segment, @"当你据守此处时，\{\{燃烧(?<count>[0-9一两二三四五六七八九十]+)\}\}", RegexOptions.CultureInvariant);
        if (heldBurn.Success)
            return new TriggerSpec(TriggerKinds.BattlefieldHeldBurn, TriggerTimings.BattlefieldHeld, segment,
                "Held burn uses the shared burn and burnout instruction.", MillCount: ParseChineseNumber(heldBurn.Groups["count"].Value));
        var battleStartMana = RulePattern.Match(segment,
            @"当战斗在此处开始时，进攻方和防守方各\{\{获得\}\}\{\{(?<mana>[0-9一两二三四五六七八九十]+)\}\}", RegexOptions.CultureInvariant);
        if (battleStartMana.Success)
            return new TriggerSpec(TriggerKinds.BattlefieldBattleStartMana, "BATTLE_STARTED", segment,
                "Both battle sides immediately gain ordinary mana (CN 430.2).", TargetScope: TriggerTargetScopes.EachPlayer,
                ManaDelta: ParseChineseNumber(battleStartMana.Groups["mana"].Value));

        var battlefieldConquerPowerfulPayDrawMatch = RulePattern.Match(
            segment,
            @"当你征服此处时，如果此战场上留存至少一名\{\{强力\}\}单位，则你可以选择支付\{\{([0-9一两二三四五六七八九十]+)\}\}来抽([0-9一两二三四五六七八九十]+)张牌",
            RegexOptions.CultureInvariant);
        if (battlefieldConquerPowerfulPayDrawMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.BattlefieldConquerPowerfulPayDraw,
                TriggerTimings.BattlefieldConquered,
                segment,
                "Battlefield conquered powerful-unit pay-draw trigger parsed for B4 routing; execution is available as an auto-resolution representative path when engine support reads BehaviorSpec.Triggers.",
                TargetScope: TriggerTargetScopes.SurvivingPowerfulUnitAtThisBattlefield,
                ManaCost: ParseChineseNumber(battlefieldConquerPowerfulPayDrawMatch.Groups[1].Value),
                DrawCount: ParseChineseNumber(battlefieldConquerPowerfulPayDrawMatch.Groups[2].Value),
                RequiredPowerThreshold: PowerfulUnitPowerThreshold);
        }

        var battlefieldConquerReadyRunesAtEndMatch = RulePattern.Match(
            segment,
            @"当你征服此处时，在本回合结束时，让最多([0-9一两二三四五六七八九十]+)枚符文变为活跃",
            RegexOptions.CultureInvariant);
        if (battlefieldConquerReadyRunesAtEndMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.BattlefieldConquerReadyRunesAtEnd,
                TriggerTimings.BattlefieldConquered,
                segment,
                "Battlefield conquered ready-runes-at-end trigger parsed for B4 routing; execution is available when engine support reads BehaviorSpec.Triggers.",
                TargetScope: TriggerTargetScopes.OwnedRuneInBase,
                RuneReadyCount: ParseChineseNumber(battlefieldConquerReadyRunesAtEndMatch.Groups[1].Value),
                ReadyTiming: TriggerReadyTimings.EndOfTurn);
        }

        var battlefieldConquerReadyEquipmentMatch = RulePattern.Match(
            segment,
            @"当你征服此处时，你可以选择让([0-9一两二三四五六七八九十]+)件友方装备变为活跃状态。如果它是一件武装，则你可以选择将其卸除",
            RegexOptions.CultureInvariant);
        if (battlefieldConquerReadyEquipmentMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.BattlefieldConquerReadyEquipment,
                TriggerTimings.BattlefieldConquered,
                segment,
                "Battlefield conquered ready-equipment trigger parsed for B4 routing; execution is available as an auto-resolution representative path when engine support reads BehaviorSpec.Triggers.",
                TargetScope: TriggerTargetScopes.FriendlyEquipment,
                EquipmentReadyCount: ParseChineseNumber(battlefieldConquerReadyEquipmentMatch.Groups[1].Value),
                DetachesArmament: true);
        }

        var battlefieldConquerPayCreateGoldMatch = RulePattern.Match(
            segment,
            @"当你征服此处时，你可以选择支付\{\{([0-9一两二三四五六七八九十]+)\}\}，以此打出([0-9一两二三四五六七八九十]+)个休眠的“([^”]+)”装备指示物",
            RegexOptions.CultureInvariant);
        if (battlefieldConquerPayCreateGoldMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.BattlefieldConquerPayCreateGold,
                TriggerTimings.BattlefieldConquered,
                segment,
                "Battlefield conquered pay-create-gold trigger parsed for B4 routing; execution is available as an auto-resolution representative path when engine support reads BehaviorSpec.Triggers.",
                ManaCost: ParseChineseNumber(battlefieldConquerPayCreateGoldMatch.Groups[1].Value),
                CreatedTokenCount: ParseChineseNumber(battlefieldConquerPayCreateGoldMatch.Groups[2].Value),
                CreatedTokenName: battlefieldConquerPayCreateGoldMatch.Groups[3].Value,
                CreatedTokenDestination: TriggerTokenDestinations.OwnerBase,
                CreatedTokenExhausted: true);
        }

        var battlefieldConquerPayReturnUnitCreateSandSoldierMatch = RulePattern.Match(
            segment,
            @"当你征服此处时，你可以选择支付\{\{([0-9一两二三四五六七八九十]+)\}\}并让你在此处控制的一名单位返回其所属的手牌，以此在此处打出一名([0-9一两二三四五六七八九十]+)\{\{S\}\}的“([^”]+)”",
            RegexOptions.CultureInvariant);
        if (battlefieldConquerPayReturnUnitCreateSandSoldierMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.BattlefieldConquerPayReturnUnitCreateSandSoldier,
                TriggerTimings.BattlefieldConquered,
                segment,
                "Battlefield conquered pay-return-unit-create-token trigger parsed for B4 routing; execution uses the conquest trigger queue and pays the return cost at confirmation.",
                TargetScope: TriggerTargetScopes.ControlledUnitAtThisBattlefield,
                ManaCost: ParseChineseNumber(battlefieldConquerPayReturnUnitCreateSandSoldierMatch.Groups[1].Value),
                ReturnCount: 1,
                ReturnOriginZone: TriggerZones.Battlefield,
                ReturnDestinationZone: TriggerZones.Hand,
                CreatedTokenCount: 1,
                CreatedTokenName: battlefieldConquerPayReturnUnitCreateSandSoldierMatch.Groups[3].Value,
                CreatedTokenPower: ParseChineseNumber(battlefieldConquerPayReturnUnitCreateSandSoldierMatch.Groups[2].Value),
                CreatedTokenDestination: TriggerTokenDestinations.Battlefield,
                CreatedTokenExhausted: true);
        }

        var battlefieldConquerPayReadyLegendMatch = RulePattern.Match(
            segment,
            @"当你征服此处时，你可以选择支付\{\{([0-9一两二三四五六七八九十]+)\}\}，以此让你的传奇变为活跃状态",
            RegexOptions.CultureInvariant);
        if (battlefieldConquerPayReadyLegendMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.BattlefieldConquerPayReadyLegend,
                TriggerTimings.BattlefieldConquered,
                segment,
                "Battlefield conquered pay-ready-legend trigger parsed for B4 routing; execution is available as an auto-resolution representative path when engine support reads BehaviorSpec.Triggers.",
                TargetScope: TriggerTargetScopes.ControlledLegend,
                ManaCost: ParseChineseNumber(battlefieldConquerPayReadyLegendMatch.Groups[1].Value),
                LegendReadyCount: 1);
        }

        var legendConquestCountDraw = RulePattern.Match(segment,
            @"^当你征服一处战场时[，,]如果你在该战场上拥有不少于(?<units>[0-9]+|[一两二三四五六七八九十])名单位[，,]则抽(?<draw>[0-9]+|[一两二三四五六七八九十])张牌[。.]?$",
            RegexOptions.CultureInvariant);
        if (legendConquestCountDraw.Success
            && ParseChineseNumber(legendConquestCountDraw.Groups["units"].Value) is > 0 and var legendUnitCountMinimum
            && ParseChineseNumber(legendConquestCountDraw.Groups["draw"].Value) is > 0 and var legendUnitCountDrawCount)
            return new(TriggerKinds.LegendConquestMinimumUnitsDraw, TriggerTimings.BattlefieldConquered, segment,
                "Capture the controlled unit count at this conquest, then resolve an independent draw trigger.",
                TargetScope: TriggerTargetScopes.ControlledUnitsAtThisBattlefield,
                RequiredUnitCount: legendUnitCountMinimum, DrawCount: legendUnitCountDrawCount);

        if (RulePattern.IsMatch(segment,
            @"^当你将一名友方单位选为目标时[，,]你可以选择让我变为休眠状态并支付\{\{A\}\}[，,]以此让该单位变为活跃状态[。.]?$",
            RegexOptions.CultureInvariant))
            return new(TriggerKinds.ControllerTargetedFriendlyUnitPayExhaustReady,
                TriggerTimings.ControllerTargetedFriendlyUnit, segment,
                "Capture the selected friendly unit, pay the optional leading source-exhaust and power cost, then ready that object.",
                TargetScope: TriggerTargetScopes.SelectedFriendlyEventUnit, ExhaustsSource: true,
                PowerCost: 1, UnitReadyCount: 1, Optional: true);

        var legendConquestPayReadySelfMatch = RulePattern.Match(
            segment,
            @"当你征服一处战场时，你可以选择支付\{\{([0-9一两二三四五六七八九十]+)\}\}，以此让我变为活跃状态。?$",
            RegexOptions.CultureInvariant);
        if (legendConquestPayReadySelfMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.LegendConquestPayReadySelf,
                TriggerTimings.BattlefieldConquered,
                segment,
                "Legend conquest pay-ready-self trigger parsed for legend-trigger routing; execution is available through shared legend conquest TriggerSpec resolution.",
                TargetScope: TriggerTargetScopes.SourceLegend,
                ManaCost: ParseChineseNumber(legendConquestPayReadySelfMatch.Groups[1].Value),
                LegendReadyCount: 1,
                ReadiesSource: true);
        }

        var legendConquestReadySelfMatch = RulePattern.Match(
            segment,
            @"当你征服一处战场时，让我变为活跃状态。?$",
            RegexOptions.CultureInvariant);
        if (legendConquestReadySelfMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.LegendConquestReadySelf,
                TriggerTimings.BattlefieldConquered,
                segment,
                "Legend conquest ready-self trigger parsed for legend-trigger routing; execution is available through shared legend conquest TriggerSpec resolution.",
                TargetScope: TriggerTargetScopes.SourceLegend,
                LegendReadyCount: 1,
                ReadiesSource: true);
        }

        var legendConquestOverkillExhaustReadyUnitMatch = RulePattern.Match(
            segment,
            @"当你征服一处战场时，如果你给敌方单位分配了不低于([0-9一两二三四五六七八九十]+)点的过量伤害，则你可以选择让我变为休眠状态，以此让一名单位变为活跃状态。?$",
            RegexOptions.CultureInvariant);
        if (legendConquestOverkillExhaustReadyUnitMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.LegendConquestOverkillExhaustReadyUnit,
                TriggerTimings.BattlefieldConquered,
                segment,
                "Legend conquest overkill exhaust-ready-unit trigger parsed for legend-trigger routing; execution is available through shared legend conquest TriggerSpec resolution.",
                TargetScope: TriggerTargetScopes.ExhaustedUnitOnField,
                RequiredOverkillDamage: ParseChineseNumber(legendConquestOverkillExhaustReadyUnitMatch.Groups[1].Value),
                ExhaustsSource: true,
                UnitReadyCount: 1,
                Optional: true);
        }

        var battlefieldConquerOverkillWarhawkMatch = RulePattern.Match(
            segment,
            @"当你征服此处时，如果你给敌方单位分配了不低于([0-9一两二三四五六七八九十]+)点的过量伤害，则打出一名([0-9一两二三四五六七八九十]+)\{\{S\}\}“([^”]+)”，它拥有\{\{([^}]+)\}\}",
            RegexOptions.CultureInvariant);
        if (battlefieldConquerOverkillWarhawkMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.BattlefieldConquerOverkillCreateWarhawk,
                TriggerTimings.BattlefieldConquered,
                segment,
                "Battlefield conquered overkill create-Warhawk trigger parsed for B4 routing; execution uses the conquest trigger queue and ordinary unit token destinations.",
                RequiredOverkillDamage: ParseChineseNumber(battlefieldConquerOverkillWarhawkMatch.Groups[1].Value),
                CreatedTokenCount: 1,
                CreatedTokenName: battlefieldConquerOverkillWarhawkMatch.Groups[3].Value,
                CreatedTokenPower: ParseChineseNumber(battlefieldConquerOverkillWarhawkMatch.Groups[2].Value),
                CreatedTokenKeywords: [battlefieldConquerOverkillWarhawkMatch.Groups[4].Value]);
        }

        var battlefieldTurnStartDamageUnitsMatch = RulePattern.Match(
            segment,
            @"在每名玩家各自的开始阶段开始时，对此处的所有单位造成([0-9一两二三四五六七八九十]+)点伤害",
            RegexOptions.CultureInvariant);
        if (battlefieldTurnStartDamageUnitsMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.BattlefieldTurnStartDamageAllUnits,
                TriggerTimings.TurnStart,
                segment,
                "Battlefield turn-start damage-units trigger parsed for B4 routing; execution is available when engine support reads BehaviorSpec.Triggers.",
                TargetScope: TriggerTargetScopes.UnitAtThisBattlefield,
                DamageAmount: ParseChineseNumber(battlefieldTurnStartDamageUnitsMatch.Groups[1].Value));
        }

        var battlefieldTurnStartDestroyDrawMatch = RulePattern.Match(
            segment,
            @"在你的开始阶段开始时，你可以选择摧毁([0-9一两二三四五六七八九十]+)名此处由你控制的单位，以此抽([0-9一两二三四五六七八九十]+)张牌",
            RegexOptions.CultureInvariant);
        if (battlefieldTurnStartDestroyDrawMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.BattlefieldTurnStartDestroyUnitDraw,
                TriggerTimings.TurnStart,
                segment,
                "Battlefield turn-start destroy-draw trigger parsed for B4 routing; execution is available as an auto-resolution representative path when engine support reads BehaviorSpec.Triggers.",
                TargetScope: TriggerTargetScopes.ControlledUnitAtThisBattlefield,
                DrawCount: ParseChineseNumber(battlefieldTurnStartDestroyDrawMatch.Groups[2].Value),
                DestroyCount: ParseChineseNumber(battlefieldTurnStartDestroyDrawMatch.Groups[1].Value),
                Optional: true);
        }

        var battlefieldFirstTurnExtraRuneMatch = RulePattern.Match(
            segment,
            @"每名玩家在各自的第一个回合开始阶段，额外召出([0-9一两二三四五六七八九十]+)枚符文",
            RegexOptions.CultureInvariant);
        if (battlefieldFirstTurnExtraRuneMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.BattlefieldFirstTurnExtraRune,
                TriggerTimings.TurnStart,
                segment,
                "Battlefield first-turn extra-rune trigger parsed for B4 routing; execution is available when engine support reads BehaviorSpec.Triggers.",
                TargetScope: TriggerTargetScopes.EachPlayer,
                RuneCallCount: ParseChineseNumber(battlefieldFirstTurnExtraRuneMatch.Groups[1].Value),
                FirstTurnOnly: true);
        }

        var battlefieldFirstTurnScoreMatch = RulePattern.Match(
            segment,
            @"每名玩家在各自的第一个回合开始阶段，获得([0-9一两二三四五六七八九十]+)分",
            RegexOptions.CultureInvariant);
        if (battlefieldFirstTurnScoreMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.BattlefieldFirstTurnScore,
                TriggerTimings.TurnStart,
                segment,
                "Battlefield first-turn score trigger parsed for B4 routing; execution is available when engine support reads BehaviorSpec.Triggers.",
                TargetScope: TriggerTargetScopes.EachPlayer,
                FirstTurnOnly: true,
                ScoreAmount: ParseChineseNumber(battlefieldFirstTurnScoreMatch.Groups[1].Value));
        }

        var battlefieldHeldPayPowerScoreMatch = RulePattern.Match(
            segment,
            @"当你据守此处时，你可以选择支付((?:\{\{A\}\})+)，以此额外获得([0-9一两二三四五六七八九十]+)分",
            RegexOptions.CultureInvariant);
        if (battlefieldHeldPayPowerScoreMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.BattlefieldHeldPayPowerScore,
                TriggerTimings.BattlefieldHeld,
                segment,
                "Battlefield held pay-power score trigger parsed for B4 routing; execution is available when engine support reads BehaviorSpec.Triggers.",
                PowerCost: ParsePowerCostSymbols(battlefieldHeldPayPowerScoreMatch.Groups[1].Value),
                ScoreAmount: ParseChineseNumber(battlefieldHeldPayPowerScoreMatch.Groups[2].Value),
                Optional: true);
        }

        if (segment.Contains("当你据守此处时", StringComparison.Ordinal)
            && segment.Contains("激活此处所有单位的征服效果", StringComparison.Ordinal))
        {
            return new TriggerSpec(
                TriggerKinds.BattlefieldHeldActivateUnitConquestEffects,
                TriggerTimings.BattlefieldHeld,
                segment,
                "Battlefield held activate-unit-conquest-effects trigger parsed for B4 routing; execution is available as an auto-resolution representative path when engine support reads BehaviorSpec.Triggers.",
                TargetScope: TriggerTargetScopes.UnitAtThisBattlefield);
        }

        if (segment.Contains("当你据守此处时", StringComparison.Ordinal)
            && segment.Contains("下一个法术获得等同于其基础费用的{{回响}}", StringComparison.Ordinal))
        {
            return new TriggerSpec(
                TriggerKinds.BattlefieldHeldNextSpellEcho,
                TriggerTimings.BattlefieldHeld,
                segment,
                "Battlefield held next-spell Echo parsed for B4 routing; execution remains gated until engine support reads BehaviorSpec.Triggers.",
                Duration: TriggerDurations.UntilEndOfTurn);
        }

        var heldUnitCostIncreaseMatch = RulePattern.Match(
            segment,
            @"当你据守此处时，你的非指示物单位在本回合内的打出费用增加\{\{(\d+)\}\}",
            RegexOptions.CultureInvariant);
        if (heldUnitCostIncreaseMatch.Success
            && int.TryParse(heldUnitCostIncreaseMatch.Groups[1].Value, out var manaDelta))
        {
            return new TriggerSpec(
                TriggerKinds.BattlefieldHeldUnitCostIncrease,
                TriggerTimings.BattlefieldHeld,
                segment,
                "Battlefield held non-token unit cost increase parsed for B4 routing; execution is available through engine support that reads BehaviorSpec.Triggers.",
                Duration: TriggerDurations.UntilEndOfTurn,
                ManaDelta: manaDelta);
        }

        var battlefieldHeldDrawMatch = RulePattern.Match(
            segment,
            @"当你据守此处时，抽一张牌",
            RegexOptions.CultureInvariant);
        if (battlefieldHeldDrawMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.BattlefieldHeldDrawOne,
                TriggerTimings.BattlefieldHeld,
                segment,
                "Battlefield held draw-one trigger parsed for B4 routing; execution remains gated until engine support reads BehaviorSpec.Triggers.",
                DrawCount: 1);
        }

        var battlefieldHeldCallRuneMatch = RulePattern.Match(
            segment,
            @"当你据守此处时，你可以选择召出一枚休眠的符文",
            RegexOptions.CultureInvariant);
        if (battlefieldHeldCallRuneMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.BattlefieldHeldCallRune,
                TriggerTimings.BattlefieldHeld,
                segment,
                "Battlefield held call-rune trigger parsed for B4 routing; execution remains gated until engine support reads BehaviorSpec.Triggers.",
                RuneCallCount: 1);
        }

        var battlefieldHeldEachPlayerCallRuneMatch = RulePattern.Match(
            segment,
            @"当你据守此处时，每名玩家召出一枚休眠的符文",
            RegexOptions.CultureInvariant);
        if (battlefieldHeldEachPlayerCallRuneMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.BattlefieldHeldEachPlayerCallRune,
                TriggerTimings.BattlefieldHeld,
                segment,
                "Battlefield held each-player call-rune trigger parsed for B4 routing; execution remains gated until engine support reads BehaviorSpec.Triggers.",
                TargetScope: TriggerTargetScopes.EachPlayer,
                RuneCallCount: 1);
        }

        var battlefieldHeldMoveUnitToBaseMatch = RulePattern.Match(
            segment,
            @"当你据守此处时，你可以选择将战场上的一名单位移动到其基地",
            RegexOptions.CultureInvariant);
        if (battlefieldHeldMoveUnitToBaseMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.BattlefieldHeldMoveUnitToBase,
                TriggerTimings.BattlefieldHeld,
                segment,
                "Battlefield held move-unit-to-base trigger parsed for B4 routing; execution remains gated until engine support reads BehaviorSpec.Triggers.",
                TargetScope: TriggerTargetScopes.UnitAtThisBattlefield,
                MoveCount: 1,
                MoveDestination: TriggerMoveDestinations.OwnerBase);
        }

        var battlefieldDefendMoveFriendlyUnitToBaseMatch = RulePattern.Match(
            segment,
            @"当你防守此处时，你可以选择将此处的一名友方单位移动到基地",
            RegexOptions.CultureInvariant);
        if (battlefieldDefendMoveFriendlyUnitToBaseMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.BattlefieldDefendMoveFriendlyUnitToBase,
                TriggerTimings.BattlefieldDefended,
                segment,
                "Battlefield defend move-friendly-unit-to-base trigger parsed for B4 routing; execution remains gated until engine support reads BehaviorSpec.Triggers.",
                TargetScope: TriggerTargetScopes.FriendlyUnitAtThisBattlefield,
                MoveCount: 1,
                MoveDestination: TriggerMoveDestinations.OwnerBase,
                Optional: true);
        }

        var battlefieldDefendGrantSteadfastMatch = RulePattern.Match(
            segment,
            @"当你防守此处时，选择一名单位，使其在本次战斗期间获得\{\{坚守([0-9一两二三四五六七八九十]+)\}\}",
            RegexOptions.CultureInvariant);
        if (battlefieldDefendGrantSteadfastMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.BattlefieldDefendGrantSteadfast,
                TriggerTimings.BattlefieldDefended,
                segment,
                "Battlefield defend grant-Steadfast trigger parsed for B4 routing; execution remains gated until engine support reads BehaviorSpec.Triggers.",
                TargetScope: TriggerTargetScopes.DefenderUnitAtThisBattlefield,
                GrantedKeyword: "坚守",
                KeywordBonus: ParseChineseNumber(battlefieldDefendGrantSteadfastMatch.Groups[1].Value));
        }

        var battlefieldDefendGrantBulwarkMatch = RulePattern.Match(
            segment,
            @"当你在此处防守时，选择此处你控制的一名单位。在本次战斗中给予其\{\{壁垒\}\}",
            RegexOptions.CultureInvariant);
        if (battlefieldDefendGrantBulwarkMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.BattlefieldDefendGrantBulwark,
                TriggerTimings.BattlefieldDefended,
                segment,
                "防守时选择同战场友方单位，在本次战斗中给予其壁垒。",
                TargetScope: TriggerTargetScopes.FriendlyUnitAtThisBattlefield,
                GrantedKeyword: "壁垒",
                KeywordBonus: 1);
        }

        var battlefieldHeldGrantBoonMatch = RulePattern.Match(
            segment,
            @"当你据守此处时，给予此处的一名单位增益",
            RegexOptions.CultureInvariant);
        if (battlefieldHeldGrantBoonMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.BattlefieldHeldGrantBoon,
                TriggerTimings.BattlefieldHeld,
                segment,
                "Battlefield held grant-boon trigger parsed for B4 routing; execution remains gated until engine support reads BehaviorSpec.Triggers.",
                TargetScope: TriggerTargetScopes.UnitAtThisBattlefield,
                BoonCount: 1);
        }

        var battlefieldHeldCreateMinionMatch = RulePattern.Match(
            segment,
            @"当你据守此处时，打出一名(\d+)\{\{S\}\}的“([^”]+)”到你的基地",
            RegexOptions.CultureInvariant);
        if (battlefieldHeldCreateMinionMatch.Success
            && int.TryParse(battlefieldHeldCreateMinionMatch.Groups[1].Value, out var tokenPower))
        {
            return new TriggerSpec(
                TriggerKinds.BattlefieldHeldCreateMinion,
                TriggerTimings.BattlefieldHeld,
                segment,
                "Battlefield held create-minion trigger parsed for B4 routing; execution is available when engine support reads BehaviorSpec.Triggers.",
                CreatedTokenCount: 1,
                CreatedTokenName: battlefieldHeldCreateMinionMatch.Groups[2].Value,
                CreatedTokenPower: tokenPower,
                CreatedTokenDestination: TriggerTokenDestinations.OwnerBase);
        }

        var battlefieldHeldReturnHeroMatch = RulePattern.Match(
            segment,
            @"当你据守此处时，如果你的英雄区域已无英雄单位牌，则可以选择让该英雄从废牌堆中返回英雄区域",
            RegexOptions.CultureInvariant);
        if (battlefieldHeldReturnHeroMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.BattlefieldHeldReturnHero,
                TriggerTimings.BattlefieldHeld,
                segment,
                "Battlefield held return-hero trigger parsed for B4 routing; execution is available when engine support reads BehaviorSpec.Triggers.",
                TargetScope: TriggerTargetScopes.OwnedHeroUnitInGraveyard,
                ReturnCount: 1,
                RequiredEmptyZone: TriggerZones.Champion,
                ReturnOriginZone: TriggerZones.Graveyard,
                ReturnDestinationZone: TriggerZones.Champion,
                ReturnCardFilter: TriggerCardFilters.TagPrefix + "CARD_CATEGORY:英雄单位");
        }

        var battlefieldHeldSevenUnitsWinMatch = RulePattern.Match(
            segment,
            @"当你据守此处，且在此拥有至少([0-9一两二三四五六七八九十]+)名单位时，你赢得游戏胜利",
            RegexOptions.CultureInvariant);
        if (battlefieldHeldSevenUnitsWinMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.BattlefieldHeldSevenUnitsWin,
                TriggerTimings.BattlefieldHeld,
                segment,
                "Battlefield held seven-units victory trigger parsed for B4 routing; execution is available when engine support reads BehaviorSpec.Triggers.",
                TargetScope: TriggerTargetScopes.ControlledUnitsAtThisBattlefield,
                RequiredUnitCount: ParseChineseNumber(battlefieldHeldSevenUnitsWinMatch.Groups[1].Value),
                WinsGame: true);
        }

        var friendlySpellDrawMatch = RulePattern.Match(
            segment,
            @"每回合首次：当你对此处的友方单位使用法术时，抽([0-9一两二三四五六七八九十]+)张牌",
            RegexOptions.CultureInvariant);
        if (friendlySpellDrawMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.BattlefieldFriendlySpellDraw,
                TriggerTimings.BattlefieldFriendlySpellTargeted,
                segment,
                "Battlefield first friendly spell targeting trigger parsed for B4 routing; execution remains gated until engine support reads BehaviorSpec.Triggers.",
                TargetScope: TriggerTargetScopes.FriendlyUnitAtThisBattlefield,
                DrawCount: ParseChineseNumber(friendlySpellDrawMatch.Groups[1].Value));
        }

        var playUnitPayBoonMatch = RulePattern.Match(
            segment,
            @"当一名玩家在此处打出一名单位时，该玩家可以选择支付\{\{(\d+)\}\}，以此给予该单位\{\{增益\}\}",
            RegexOptions.CultureInvariant);
        if (playUnitPayBoonMatch.Success
            && int.TryParse(playUnitPayBoonMatch.Groups[1].Value, out var playUnitBoonManaCost))
        {
            return new TriggerSpec(
                TriggerKinds.BattlefieldPlayUnitPayBoon,
                TriggerTimings.BattlefieldUnitPlayed,
                segment,
                "Battlefield unit-play pay-mana boon trigger parsed for B4 routing; execution remains gated until engine support reads BehaviorSpec.Triggers.",
                TargetScope: TriggerTargetScopes.PlayedUnitAtThisBattlefield,
                ManaCost: playUnitBoonManaCost,
                BoonCount: 1);
        }

        var unitReturnedPayCallRuneMatch = RulePattern.Match(
            segment,
            @"当此处的一名单位返回到一名玩家的手牌时，该玩家可以选择支付\{\{(\d+)\}\}，以此召出一枚休眠的符文",
            RegexOptions.CultureInvariant);
        if (unitReturnedPayCallRuneMatch.Success
            && int.TryParse(unitReturnedPayCallRuneMatch.Groups[1].Value, out var unitReturnedManaCost))
        {
            return new TriggerSpec(
                TriggerKinds.BattlefieldUnitReturnedPayCallRune,
                TriggerTimings.BattlefieldUnitReturned,
                segment,
                "Battlefield returned-unit pay-mana call-rune trigger parsed for B4 routing; execution remains gated until engine support reads BehaviorSpec.Triggers.",
                TargetScope: TriggerTargetScopes.ReturnedUnitAtThisBattlefield,
                ManaCost: unitReturnedManaCost,
                RuneCallCount: 1);
        }

        if (RulePattern.IsMatch(segment,
            @"于每名玩家，当其每回合首次在此处打出一个单位或装备时，其\{\{洞察\}\}", RegexOptions.CultureInvariant))
            return new TriggerSpec(TriggerKinds.BattlefieldFirstPermanentPlayedInsight,
                TriggerTimings.BattlefieldUnitPlayed, segment, "每名玩家每回合在此处首次打出单位或装备时洞察。",
                OncePerTurn: true, RevealCount: 1);

        var firstUnitPlayedMoveOtherToBaseMatch = RulePattern.Match(
            segment,
            @"每回合首次，当玩家在此处打出一名非指示物单位时，该玩家可以选择将自己在此处控制的另一名单位移动到其基地",
            RegexOptions.CultureInvariant);
        if (firstUnitPlayedMoveOtherToBaseMatch.Success)
        {
            return new TriggerSpec(
                TriggerKinds.BattlefieldFirstUnitPlayedMoveOtherToBase,
                TriggerTimings.BattlefieldUnitPlayed,
                segment,
                "Battlefield first non-token unit-play move-other-to-base trigger parsed for B4 routing; execution remains gated until engine support reads BehaviorSpec.Triggers.",
                TargetScope: TriggerTargetScopes.OtherControlledUnitAtThisBattlefield,
                MoveCount: 1,
                MoveDestination: TriggerMoveDestinations.OwnerBase,
                OncePerTurn: true,
                ExcludesTokens: true);
        }

        var spellPowerBonusMatch = RulePattern.Match(
            segment,
            @"当一名玩家打出法术时，该玩家可以选择让自己在此处控制的一名单位在本回合内\{\{S\}\}\+(\d+)",
            RegexOptions.CultureInvariant);
        if (spellPowerBonusMatch.Success
            && int.TryParse(spellPowerBonusMatch.Groups[1].Value, out var spellPowerDelta))
        {
            return new TriggerSpec(
                TriggerKinds.BattlefieldSpellPowerBonus,
                TriggerTimings.BattlefieldSpellPlayed,
                segment,
                "Battlefield spell-play power modifier parsed for B4 routing; execution remains gated until engine support reads BehaviorSpec.Triggers.",
                TargetScope: TriggerTargetScopes.FriendlyUnitAtThisBattlefield,
                PowerDelta: spellPowerDelta,
                Duration: TriggerDurations.UntilEndOfTurn);
        }

        var highCostSpellInsightMatch = RulePattern.Match(
            segment,
            @"当你打出一张法术牌时，如果消耗了不低于\{\{(\d+)\}\}法力，则进行\{\{洞察\}\}",
            RegexOptions.CultureInvariant);
        if (highCostSpellInsightMatch.Success
            && int.TryParse(highCostSpellInsightMatch.Groups[1].Value, out var minimumPaidMana))
        {
            return new TriggerSpec(
                TriggerKinds.BattlefieldHighCostSpellInsightRecycle,
                TriggerTimings.BattlefieldSpellPlayed,
                segment,
                "Battlefield high-cost spell insight recycle parsed for B4 routing; execution remains gated until engine support reads BehaviorSpec.Triggers.",
                MinimumPaidMana: minimumPaidMana,
                RecycleCount: 1);
        }

        var unitPaidManaSpellReadyMatch = RulePattern.Match(
            segment,
            @"当你打出一个法术时，如果消耗了不低于\{\{(\d+)\}\}法力，则让我变为活跃状态。?$",
            RegexOptions.CultureInvariant);
        if (unitPaidManaSpellReadyMatch.Success
            && int.TryParse(unitPaidManaSpellReadyMatch.Groups[1].Value, out var readyMinimumPaidMana))
        {
            return new TriggerSpec(
                TriggerKinds.UnitPaidManaSpellReadySelf,
                TriggerTimings.BattlefieldSpellPlayed,
                segment,
                "Paid-mana spell completion readies its source through the shared captured trigger instance.",
                TargetScope: TriggerTargetScopes.SourceUnit,
                MinimumPaidMana: readyMinimumPaidMana,
                UnitReadyCount: 1);
        }

        var unitSpellPlayedPowerMatch = RulePattern.Match(
            segment,
            @"(?:每当|当)你打出(?:一张法术牌|一个法术)时，(?:让我|给予我在)本回合内\{\{S\}\}\+(\d+)",
            RegexOptions.CultureInvariant);
        if (unitSpellPlayedPowerMatch.Success
            && int.TryParse(unitSpellPlayedPowerMatch.Groups[1].Value, out var spellPlayedPowerDelta))
        {
            return new TriggerSpec(
                TriggerKinds.UnitSpellPlayedPowerModifier,
                TriggerTimings.BattlefieldSpellPlayed,
                segment,
                "Unit spell-play power modifier trigger parsed for spell-play trigger routing; execution is available through shared spell-play TriggerSpec resolution.",
                TargetScope: TriggerTargetScopes.SourceUnit,
                PowerDelta: spellPlayedPowerDelta,
                Duration: TriggerDurations.UntilEndOfTurn);
        }

        var unitHighCostSpellPowerMatch = RulePattern.Match(
            segment,
            @"每当你打出费用不低于\{\{(\d+)\}\}的法术时，让我本回合内\{\{S\}\}\+(\d+)",
            RegexOptions.CultureInvariant);
        if (unitHighCostSpellPowerMatch.Success
            && int.TryParse(unitHighCostSpellPowerMatch.Groups[1].Value, out var unitMinimumCardMana)
            && int.TryParse(unitHighCostSpellPowerMatch.Groups[2].Value, out var unitPowerDelta))
        {
            return new TriggerSpec(
                TriggerKinds.UnitHighCostSpellPowerModifier,
                TriggerTimings.BattlefieldSpellPlayed,
                segment,
                "Unit high-cost spell power modifier trigger parsed for spell-play trigger routing; execution is available through shared spell-play TriggerSpec resolution.",
                TargetScope: TriggerTargetScopes.SourceUnit,
                PowerDelta: unitPowerDelta,
                Duration: TriggerDurations.UntilEndOfTurn,
                MinimumCardMana: unitMinimumCardMana);
        }

        var legendHighCostSpellDrawMatch = RulePattern.Match(
            segment,
            @"每当你打出一张费用不低于\{\{(\d+)\}\}的法术时，抽一张牌",
            RegexOptions.CultureInvariant);
        if (legendHighCostSpellDrawMatch.Success
            && int.TryParse(legendHighCostSpellDrawMatch.Groups[1].Value, out var legendMinimumCardMana))
        {
            return new TriggerSpec(
                TriggerKinds.LegendHighCostSpellDrawOne,
                TriggerTimings.BattlefieldSpellPlayed,
                segment,
                "Legend high-cost spell draw trigger parsed for spell-play trigger routing; execution is available through shared spell-play TriggerSpec resolution.",
                MinimumCardMana: legendMinimumCardMana,
                DrawCount: 1);
        }

        var legendHighCostSpellBanishCompletionMatch = RulePattern.Match(
            segment,
            @"当你打出一个法术时，如果消耗了不低于\{\{(\d+)\}\}法力，则你可以选择将该法术放逐。如果以此方法放逐了(.+)张法术牌，则将这些法术牌放入各自的废牌堆，召出(.+)枚符文，并抽一张牌",
            RegexOptions.CultureInvariant);
        if (legendHighCostSpellBanishCompletionMatch.Success
            && int.TryParse(legendHighCostSpellBanishCompletionMatch.Groups[1].Value, out var legendBanishMinimumPaidMana))
        {
            return new TriggerSpec(
                TriggerKinds.LegendHighCostSpellBanishCompletion,
                TriggerTimings.BattlefieldSpellPlayed,
                segment,
                "Legend high-cost spell banish completion trigger parsed for spell-play trigger routing; execution keeps the current representative auto-resolution while optional prompt breadth remains residual.",
                TargetScope: TriggerTargetScopes.SourceLegend,
                MinimumPaidMana: legendBanishMinimumPaidMana,
                BanishCount: ParseChineseNumber(legendHighCostSpellBanishCompletionMatch.Groups[2].Value),
                RuneCallCount: ParseChineseNumber(legendHighCostSpellBanishCompletionMatch.Groups[3].Value),
                DrawCount: 1,
                Optional: true);
        }

        var movedUnitPowerMatch = RulePattern.Match(
            segment,
            @"每当一名单位从此处向别处移动时，让其本回合内\{\{S\}\}\+(\d+)",
            RegexOptions.CultureInvariant);
        if (movedUnitPowerMatch.Success
            && int.TryParse(movedUnitPowerMatch.Groups[1].Value, out var powerDelta))
        {
            return new TriggerSpec(
                TriggerKinds.BattlefieldUnitMovedAwayPowerModifier,
                TriggerTimings.BattlefieldUnitMovedAway,
                segment,
                "Battlefield moved-unit power modifier parsed for B4 routing; execution remains gated until engine support reads BehaviorSpec.Triggers.",
                TriggerTargetScopes.MovedUnit,
                powerDelta,
                TriggerDurations.UntilEndOfTurn);
        }

        return new TriggerSpec(
            DetermineKind(segment),
            DetermineTiming(segment),
            segment,
            "Parsed trigger candidate; queue ordering remains a later rule-domain implementation.");
    }

    private static string UnitLastBreathCreateBaseUnitKind(
        string tokenName,
        int tokenCount,
        int tokenPower,
        IReadOnlyList<string> tokenKeywords,
        bool hasLastBreathMarker = false)
    {
        if (string.Equals(tokenName, "随从", StringComparison.Ordinal)
            && (tokenCount == 3 || hasLastBreathMarker && tokenCount > 0)
            && tokenPower == 1
            && tokenKeywords.Count == 0)
        {
            return TriggerKinds.UnitLastBreathCreateMinions;
        }

        if (string.Equals(tokenName, "机器人", StringComparison.Ordinal)
            && tokenCount == 2
            && tokenPower == 3
            && tokenKeywords.Count == 0)
        {
            return TriggerKinds.UnitLastBreathCreateRobots;
        }

        if (string.Equals(tokenName, "战鹰", StringComparison.Ordinal)
            && tokenCount == 1
            && tokenPower == 1
            && tokenKeywords.Contains("法盾", StringComparer.Ordinal))
        {
            return TriggerKinds.UnitLastBreathCreateWarhawk;
        }

        return string.Empty;
    }

    private static int ParseChineseNumber(string raw)
    {
        if (int.TryParse(raw, out var numeric))
        {
            return numeric;
        }

        return raw switch
        {
            "一" => 1,
            "两" => 2,
            "二" => 2,
            "三" => 3,
            "四" => 4,
            "五" => 5,
            "六" => 6,
            "七" => 7,
            "八" => 8,
            "九" => 9,
            "十" => 10,
            _ => 1
        };
    }

    private static int ParsePowerCostSymbols(string raw)
    {
        return RulePattern.Matches(raw, @"\{\{A\}\}", RegexOptions.CultureInvariant).Count;
    }

    private static bool TryParsePowerTrait(string raw, out string trait)
    {
        trait = raw.Trim() switch
        {
            "红色" => "red",
            "绿色" => "green",
            "蓝色" => "blue",
            "橙色" => "orange",
            "紫色" => "purple",
            "黄色" => "yellow",
            _ => string.Empty
        };

        return !string.IsNullOrWhiteSpace(trait);
    }

    private static string DetermineKind(string segment)
    {
        if (segment.Contains("打出", StringComparison.Ordinal))
        {
            return "on-play";
        }

        if (segment.Contains("回合开始", StringComparison.Ordinal))
        {
            return "turn-start";
        }

        if (segment.Contains("被摧毁", StringComparison.Ordinal))
        {
            return "destroyed";
        }

        if (segment.Contains("征服", StringComparison.Ordinal))
        {
            return "conquer";
        }

        return "triggered";
    }

    private static string DetermineTiming(string segment)
    {
        if (segment.Contains("打出", StringComparison.Ordinal))
        {
            return "play-resolution";
        }

        if (segment.Contains("回合开始", StringComparison.Ordinal))
        {
            return "turn-start";
        }

        return "unspecified";
    }
}

public static class ReplacementParser
{
    private const string FriendlyDestroySourceCondition = "如果一名友方单位被摧毁，则改为将此牌摧毁";
    private const string ClearDamageExhaustRecallContinuation = "移除该单位所受伤害，让其进入休眠状态，并将其召回";

    public static IReadOnlyList<ReplacementSpec> Parse(string text)
    {
        return ReplacementSpans(text)
            .Where(segment => segment.Contains("改为", StringComparison.Ordinal)
                || segment.Contains("防止", StringComparison.Ordinal)
                || segment.Contains("替代", StringComparison.Ordinal)
                || segment.Contains("无效化本回合内所有", StringComparison.Ordinal))
            .Select(segment => new ReplacementSpec(
                DetermineKind(segment),
                DetermineAppliesTo(segment),
                segment,
                "Parsed replacement/prevention candidate; replacement pass ordering is not executed by the P3 skeleton."))
            .ToArray();
    }

    private static IEnumerable<string> ReplacementSpans(string text)
    {
        var segments = TargetParser.SplitRulesText(text);
        for (var index = 0; index < segments.Count; index++)
        {
            // The corrected instruction continues in the immediately following sentence.
            // Its explicit reference to the same unit binds the two actions together.
            if (segments[index] == FriendlyDestroySourceCondition
                && index + 1 < segments.Count && segments[index + 1] == ClearDamageExhaustRecallContinuation)
            {
                yield return segments[index] + "。" + segments[++index];
            }
            else yield return segments[index];
        }
    }

    private static string DetermineKind(string segment)
    {
        if (RulePattern.IsMatch(segment,
            @"^每回合限一次[，,]\s*如果我将被摧毁[，,]\s*则你可以选择改为摧毁一名友方单位[，,]\s*以此移除我所受伤害[、,，]\s*让我变为休眠状态[、,，]\s*并将我召回$",
            RegexOptions.CultureInvariant))
            return ReplacementKinds.SourceUnitDestroyedDestroyFriendlyRecallExhaustedOncePerTurn;

        if (segment.Contains("你在此处控制的另一名单位被摧毁", StringComparison.Ordinal)
            && segment.Contains("战力低于我", StringComparison.Ordinal)
            && segment.Contains("改为移除其所受伤害", StringComparison.Ordinal)
            && segment.Contains("休眠状态", StringComparison.Ordinal)
            && segment.Contains("召回", StringComparison.Ordinal))
        {
            return ReplacementKinds.OtherFriendlyLowerPowerUnitHereDestroyedRecallExhausted;
        }

        if (segment == FriendlyDestroySourceCondition + "。" + ClearDamageExhaustRecallContinuation
            || segment.Contains("下一次当友方单位被摧毁时", StringComparison.Ordinal)
            && segment.Contains("将此牌摧毁", StringComparison.Ordinal)
            && segment.Contains("休眠状态", StringComparison.Ordinal)
            && segment.Contains("召回", StringComparison.Ordinal))
        {
            return ReplacementKinds.FriendlyUnitDestroyedDestroySourceRecallExhausted;
        }

        if (segment.Contains("防止", StringComparison.Ordinal)
            || segment.Contains("无效化", StringComparison.Ordinal))
        {
            return "prevention";
        }

        return "replacement";
    }

    private static string DetermineAppliesTo(string segment)
    {
        if (DetermineKind(segment) == ReplacementKinds.SourceUnitDestroyedDestroyFriendlyRecallExhaustedOncePerTurn)
            return "source-unit-destroyed";

        if (DetermineKind(segment) == ReplacementKinds.OtherFriendlyLowerPowerUnitHereDestroyedRecallExhausted
            || segment.Contains("友方单位被摧毁", StringComparison.Ordinal))
        {
            return "friendly-unit-destroyed";
        }

        if (segment.Contains("伤害", StringComparison.Ordinal))
        {
            return "damage";
        }

        return "effect";
    }
}

public static class ActivatedAbilityParser
{
    private static readonly IReadOnlyDictionary<string, string> ResourceTraitByChineseColor =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["红色"] = "red",
            ["绿色"] = "green",
            ["蓝色"] = "blue",
            ["橙色"] = "orange",
            ["紫色"] = "purple",
            ["黄色"] = "yellow"
        };

    public static IReadOnlyList<ActivatedAbilitySpec> Parse(string text)
    {
        var abilities = SplitActivatedAbilitySegments(text)
            .Where(segment => segment.Contains("：", StringComparison.Ordinal)
                || segment.Contains(":", StringComparison.Ordinal))
            .Select(segment =>
            {
                var parts = segment.Split(['：', ':'], 2, StringSplitOptions.TrimEntries);
                var cost = parts.Length > 0 ? parts[0] : string.Empty;
                var effect = parts.Length > 1 ? parts[1] : string.Empty;
                if (TryParseSourceBoonMight(cost, effect, out var boonMight)) return boonMight;
                if (TryParseTargetedExhaustEffect(cost, effect, out var targetedEffect)) return targetedEffect;
                if (TryParseManaSelfMight(cost, effect, out var selfMight))
                    return selfMight;
                if (TryParseRecycleGraveyardSelfMight(cost, effect, out var recycledMight))
                    return recycledMight;
                if (TryParseSwiftNamedUnitSwap(cost, effect, out var namedSwap))
                    return namedSwap;
                if (TryParseTypedResourceSkill(cost, effect, out var typedResourceSkill))
                {
                    return typedResourceSkill;
                }

                if (TryParseTargetedPowerModifier(cost, effect, out var powerModifier))
                {
                    return powerModifier;
                }

                if (TryParseDestroyFriendlyUnitLookTopPlayPowerPlusOneRecycleRest(
                        cost,
                        effect,
                        out var destroyFriendlyUnitLookTopPlay))
                {
                    return destroyFriendlyUnitLookTopPlay;
                }

                return new ActivatedAbilitySpec(
                    cost,
                    effect,
                    EffectPhraseParser.ParseTemplateIds(effect),
                    BehaviorImplementationStatuses.Unimplemented,
                    "Activated ability parsed for P3 routing only; execution remains unimplemented.");
            })
            .ToList();
        if (TryParseFriendlyLegendPowerGrant(text, out var friendlyLegendPowerGrant))
            abilities.Add(friendlyLegendPowerGrant);
        var sacrificeRecycle = RulePattern.Match(text,
            @"(?:^|\n)你可以选择摧毁此装备，以此从任意废牌堆中回收最多(?<count>[0-9一二三四五六七八九十]+)张卡牌。[\s]*$",
            RegexOptions.CultureInvariant);
        if (sacrificeRecycle.Success)
        {
            var raw = sacrificeRecycle.Groups["count"].Value;
            var maximum = int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
                ? number : raw.Length == 1 ? "零一二三四五六七八九十".IndexOf(raw, StringComparison.Ordinal) : -1;
            if (maximum > 0)
                abilities.Add(new("摧毁此装备", $"从任意废牌堆中回收最多{raw}张卡牌。", [],
                    BehaviorImplementationStatuses.Implemented,
                    "Choose graveyard targets before paying source destruction; resolve the independently captured recycle ability.",
                    Kind: ActivatedAbilityKinds.DestroySourceRecycleGraveyard, ExhaustsSourceAsCost: false,
                    ManaCost: 0, PowerCost: 0, RequiredTargetCount: 0, MaximumTargetCount: maximum,
                    TargetScope: "ANY_GRAVEYARD_CARD", RequiresBaseEquipmentSource: true, DestroysSourceAsCost: true));
        }
        return abilities;
    }

    private static bool TryParseFriendlyLegendPowerGrant(string text, out ActivatedAbilitySpec ability)
    {
        ability = default!;
        const string marker = "所有友方传奇具有“{{T}}：给予一名单位在本回合内{{S}}+3。”";
        if (!text.Contains(marker, StringComparison.Ordinal)) return false;
        const int amount = 3;
        const string cost = "{{T}}";
        var effect = $"给予一名单位在本回合内{{{{S}}}}+{amount}。";
        ability = new(cost, effect, EffectPhraseParser.ParseTemplateIds(effect),
            BehaviorImplementationStatuses.Implemented,
            "Friendly legends gain a shared targeted power skill while the granting unit remains on the controller's field.",
            Kind: ActivatedAbilityKinds.UnitPowerModifierUntilEndOfTurn,
            ExhaustsSourceAsCost: true,
            ManaCost: 0,
            PowerCost: 0,
            RequiredTargetCount: 1,
            TargetScope: "ANY_UNIT",
            PowerModifierAmount: amount,
            MinimumPowerAfterModifier: 0,
            SourceScope: ActivatedAbilitySourceScopes.FriendlyLegend,
            RequiredControllerCardNoOnField: "RAD·040/167");
        return true;
    }

    private static IReadOnlyList<string> SplitActivatedAbilitySegments(string text)
    {
        var segments = new List<string>();
        var currentActivatedAbility = string.Empty;
        foreach (var segment in TargetParser.SplitRulesText(text))
        {
            if (segment.StartsWith("当", StringComparison.Ordinal) || segment.StartsWith("每当", StringComparison.Ordinal)
                || segment == "我可以拥有不限数量的增益"
                || segment.StartsWith("{{已强化>}}", StringComparison.Ordinal))
            {
                if (!string.IsNullOrWhiteSpace(currentActivatedAbility)) segments.Add(currentActivatedAbility);
                currentActivatedAbility = string.Empty;
                continue;
            }
            if (segment.Contains("：", StringComparison.Ordinal)
                || segment.Contains(":", StringComparison.Ordinal))
            {
                if (!string.IsNullOrWhiteSpace(currentActivatedAbility))
                {
                    segments.Add(currentActivatedAbility);
                }

                currentActivatedAbility = segment;
                continue;
            }

            if (!string.IsNullOrWhiteSpace(currentActivatedAbility))
            {
                currentActivatedAbility = $"{currentActivatedAbility}。{segment}";
            }
        }

        if (!string.IsNullOrWhiteSpace(currentActivatedAbility))
        {
            segments.Add(currentActivatedAbility);
        }

        return segments;
    }

    private static bool TryParseSourceBoonMight(string cost, string effect, out ActivatedAbilitySpec ability)
    {
        ability = default!;
        var match = RulePattern.Match(effect, @"^(?:给予我在本回合内|让我本回合内)\{\{S\}\}\+(?<amount>\d+)[。.]?$", RegexOptions.CultureInvariant);
        if (cost != "消耗我的增益" || !match.Success
            || !int.TryParse(match.Groups["amount"].Value, out var amount) || amount <= 0) return false;
        ability = new(cost, effect, EffectPhraseParser.ParseTemplateIds(effect),
            BehaviorImplementationStatuses.Implemented, "Consume the source's boon as an ordinary activated ability cost.",
            Kind: ActivatedAbilityKinds.ConsumeSourceBoonGrantSelfMight, ExhaustsSourceAsCost: false,
            ManaCost: 0, PowerCost: 0, RequiredTargetCount: 0, PowerModifierAmount: amount);
        return true;
    }

    private static bool TryParseManaSelfMight(string cost, string effect, out ActivatedAbilitySpec ability)
    {
        ability = default!;
        var mana = RulePattern.Match(cost, @"^支付\{\{(?<mana>[0-9]+)\}\}$", RegexOptions.CultureInvariant);
        var might = RulePattern.Match(effect, @"^给予我在本回合内\{\{S\}\}\+(?<amount>[1-9][0-9]*)。?$", RegexOptions.CultureInvariant);
        if (!mana.Success || !might.Success || !int.TryParse(mana.Groups["mana"].Value, out var manaCost)
            || !int.TryParse(might.Groups["amount"].Value, out var amount)) return false;
        ability = new(cost, effect, EffectPhraseParser.ParseTemplateIds(effect), BehaviorImplementationStatuses.Unimplemented,
            "Pay mana to grant the source Might after both players can respond.", Kind: ActivatedAbilityKinds.ManaGrantSelfMight,
            ManaCost: manaCost, PowerCost: 0, RequiredTargetCount: 0, PowerModifierAmount: amount);
        return true;
    }

    private static bool TryParseRecycleGraveyardSelfMight(string cost, string effect, out ActivatedAbilitySpec ability)
    {
        ability = default!;
        var match = RulePattern.Match(effect, @"^(?:给予|让)我(?:在)?本回合内\{\{S\}\}\+(?<amount>\d+)(?:（可重复执行）)?[。.]?$",
            RegexOptions.CultureInvariant);
        if (!RulePattern.IsMatch(cost, @"^从(?:你的)?废牌堆回收一张卡牌$", RegexOptions.CultureInvariant)
            || !match.Success || !int.TryParse(match.Groups["amount"].Value, out var amount) || amount <= 0) return false;
        ability = new(cost, effect, EffectPhraseParser.ParseTemplateIds(effect), BehaviorImplementationStatuses.Unimplemented,
            "Recycle a graveyard card as the activation cost; grant the source Might after responses.",
            Kind: ActivatedAbilityKinds.RecycleGraveyardCardGrantSelfMight, ManaCost: 0, PowerCost: 0,
            RequiredTargetCount: 0, PowerModifierAmount: amount);
        return true;
    }

    private static bool TryParseSwiftNamedUnitSwap(string cost, string effect, out ActivatedAbilitySpec ability)
    {
        ability = default!;
        var costMatch = RulePattern.Match(cost,
            @"^\{\{迅捷>\}\}\{\{(?<mana>\d+)\}\}\{\{(?<trait>红色|绿色|蓝色|橙色|紫色|黄色)\}\}$",
            RegexOptions.CultureInvariant);
        var effectMatch = RulePattern.Match(effect,
            @"^将我和一名受你控制的“(?<name>[^”]+)”互相移动到对方的位置。?$", RegexOptions.CultureInvariant);
        if (!costMatch.Success || !effectMatch.Success
            || !int.TryParse(costMatch.Groups["mana"].Value, out var mana)
            || !ResourceTraitByChineseColor.TryGetValue(costMatch.Groups["trait"].Value, out var trait)) return false;
        ability = new(cost, effect, [BehaviorTemplateIds.Move], BehaviorImplementationStatuses.Unimplemented,
            "Swift paid movement with a named controlled unit, resolved through the shared movement instructions.",
            Kind: ActivatedAbilityKinds.SwiftSwapSelfWithNamedControlledUnit, ManaCost: mana, PowerCost: 1,
            PowerCostTrait: trait, RequiredTargetCount: 1, TargetScope: "NAMED_CONTROLLED_UNIT",
            TargetUnitName: effectMatch.Groups["name"].Value);
        return true;
    }

    private static bool TryParseTargetedExhaustEffect(string cost, string effect, out ActivatedAbilitySpec ability)
    {
        ability = default!;
        var exhaustsSource = cost is "{{T}}" or "{{横置}}";
        var experienceCost = RulePattern.Match(cost, @"^消耗(?<amount>[1-9][0-9]*)经验$", RegexOptions.CultureInvariant);
        if (!exhaustsSource && !experienceCost.Success) return false;
        var functionalEffect = Regex.Replace(effect, @"（[^）]*）|\([^)]*\)", "", RegexOptions.CultureInvariant).Trim().TrimEnd('。', '.');
        if (functionalEffect is "给予我增益" or "给予我{{增益}}")
        {
            ability = new(cost, effect, [BehaviorTemplateIds.Boon], BehaviorImplementationStatuses.Implemented,
                exhaustsSource ? "Exhaust the source to grant itself a boon at ordinary timing, without choosing a target."
                    : "Pay the printed cost to grant the source a boon at ordinary timing, without choosing a target.",
                Kind: ActivatedAbilityKinds.GrantSelfBoon, ExhaustsSourceAsCost: exhaustsSource,
                ManaCost: 0, PowerCost: 0, RequiredTargetCount: 0,
                ExperienceCost: experienceCost.Success ? int.Parse(experienceCost.Groups["amount"].Value) : null);
            return true;
        }
        if (functionalEffect == "你在此处的单位在本回合内获得{{游走}}")
        {
            ability = new(cost, effect, EffectPhraseParser.ParseTemplateIds(effect), BehaviorImplementationStatuses.Implemented,
                "Pay the printed cost, then grant current friendly units here Roam until end of turn without targeting them.",
                Kind: ActivatedAbilityKinds.GrantFriendlyHereRoam, ExhaustsSourceAsCost: exhaustsSource,
                ManaCost: 0, PowerCost: 0, RequiredTargetCount: 0,
                ExperienceCost: experienceCost.Success ? int.Parse(experienceCost.Groups["amount"].Value) : null);
            return true;
        }
        if (!exhaustsSource) return false;
        if (RulePattern.IsMatch(functionalEffect, @"^\{\{眩晕\}\}一名敌方单位$", RegexOptions.CultureInvariant))
        {
            ability = new(cost, effect, EffectPhraseParser.ParseTemplateIds(effect),
                BehaviorImplementationStatuses.Unimplemented, "Exhaust to stun a public enemy unit through the ordinary stack.",
                Kind: ActivatedAbilityKinds.StunEnemyUnit, ExhaustsSourceAsCost: true,
                ManaCost: 0, PowerCost: 0, RequiredTargetCount: 1, TargetScope: "ENEMY_UNIT");
            return true;
        }
        var boon = RulePattern.Match(functionalEffect,
            @"^给予一名单位\{\{增益\}\}[。.]如果该单位已拥有增益[，,]则改为给予其在本回合内\{\{S\}\}\+(?<amount>\d+)[。.]?$",
            RegexOptions.CultureInvariant);
        if (!boon.Success || !int.TryParse(boon.Groups["amount"].Value, out var amount) || amount <= 0) return false;
        ability = new(cost, effect, EffectPhraseParser.ParseTemplateIds(effect),
            BehaviorImplementationStatuses.Unimplemented, "Check the target's current boon when the ability resolves.",
            Kind: ActivatedAbilityKinds.GrantUnitBoonOrTemporaryPower, ExhaustsSourceAsCost: true,
            ManaCost: 0, PowerCost: 0, RequiredTargetCount: 1, TargetScope: "ANY_UNIT", PowerModifierAmount: amount);
        return true;
    }

    private static bool TryParseTargetedPowerModifier(string cost, string effect, out ActivatedAbilitySpec ability)
    {
        ability = default!;
        var match = RulePattern.Match(effect,
            @"^让一名单位(?:在)?本回合内\{\{S\}\}(?<delta>[+-]\d+)(?:[，,]\s*不得低于(?<min>\d+)\{\{S\}\})?[。.]?$",
            RegexOptions.CultureInvariant);
        if (cost != "{{横置}}" || !match.Success
            || !int.TryParse(match.Groups["delta"].Value, out var delta) || delta == 0) return false;
        var minimum = match.Groups["min"].Success && int.TryParse(match.Groups["min"].Value, out var parsedMinimum)
            ? parsedMinimum : 0;
        if (delta < 0 && minimum <= 0 || delta > 0 && minimum != 0) return false;
        ability = new(cost, effect, EffectPhraseParser.ParseTemplateIds(effect),
            BehaviorImplementationStatuses.Unimplemented,
            "Typed exhaust and targeted Might modifier; execution is supplied by the activated-ability registry.",
            Kind: ActivatedAbilityKinds.UnitPowerModifierUntilEndOfTurn, ExhaustsSourceAsCost: true,
            ManaCost: 0, PowerCost: 0, RequiredTargetCount: 1, TargetScope: "ANY_UNIT",
            PowerModifierAmount: delta, MinimumPowerAfterModifier: minimum);
        return true;
    }

    private static bool TryParseTypedResourceSkill(
        string cost,
        string effect,
        out ActivatedAbilitySpec ability)
    {
        ability = default!;
        var match = RulePattern.Match(
            effect,
            @"\{\{反应\}\}\s*—\s*\{\{获得\}\}\{\{(?<trait>红色|绿色|蓝色|橙色|紫色|黄色)\}\}，用以支付符能费用",
            RegexOptions.CultureInvariant);
        if (!string.Equals(cost, "{{横置}}", StringComparison.Ordinal)
            || !match.Success
            || !ResourceTraitByChineseColor.TryGetValue(match.Groups["trait"].Value, out var trait))
        {
            return false;
        }

        ability = new ActivatedAbilitySpec(
            cost,
            effect,
            EffectPhraseParser.ParseTemplateIds(effect),
            BehaviorImplementationStatuses.Unimplemented,
            "Typed resource activated ability parsed for P4 spec-driven resource-skill routing.",
            Kind: ActivatedAbilityKinds.TypedResourceSkill,
            ExhaustsSourceAsCost: true,
            ReactionSpeed: true,
            IsResourceSkill: true,
            PaymentOnlyResource: true,
            GeneratedPowerTrait: trait,
            GeneratedPower: 1);
        return true;
    }

    private static bool TryParseDestroyFriendlyUnitLookTopPlayPowerPlusOneRecycleRest(
        string cost,
        string effect,
        out ActivatedAbilitySpec ability)
    {
        ability = default!;
        var costMatch = RulePattern.Match(
            cost,
            @"^支付\{\{(?<mana>\d+)\}\}和\{\{(?<trait>红色|绿色|蓝色|橙色|紫色|黄色)\}\}，\{\{横置\}\}$",
            RegexOptions.CultureInvariant);
        if (!costMatch.Success
            || !int.TryParse(costMatch.Groups["mana"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var manaCost)
            || !ResourceTraitByChineseColor.TryGetValue(costMatch.Groups["trait"].Value, out var trait)
            || !effect.Contains("摧毁一名友方单位", StringComparison.Ordinal)
            || !RulePattern.IsMatch(effect, @"查看你?主牌堆顶部的五张牌", RegexOptions.CultureInvariant)
            || !RulePattern.IsMatch(effect, @"战力比被摧毁单位最多高\s*1\s*点", RegexOptions.CultureInvariant)
            || !effect.Contains("无视费用", StringComparison.Ordinal)
            || !effect.Contains("回收其余", StringComparison.Ordinal))
        {
            return false;
        }

        ability = new ActivatedAbilitySpec(
            cost,
            effect,
            EffectPhraseParser.ParseTemplateIds(effect),
            BehaviorImplementationStatuses.Unimplemented,
            "Destroy-friendly-unit top-deck play activated ability parsed for BehaviorSpec-driven P4 routing.",
            Kind: ActivatedAbilityKinds.DestroyFriendlyUnitLookTopPlayPowerPlusOneRecycleRest,
            ExhaustsSourceAsCost: true,
            ManaCost: manaCost,
            PowerCost: 1,
            PowerCostTrait: trait,
            RequiredTargetCount: 1,
            TargetScope: "FRIENDLY_UNIT",
            RequiresBaseEquipmentSource: true,
            MainDeckLookCount: 5,
            PlayPowerDelta: 1,
            IgnorePlayManaCost: true,
            RecycleUnplayedLookedCards: true,
            PlayCardFilter: "CARD_TYPE:UNIT");
        return true;
    }
}

public static class StaticAbilityParser
{
    private const int PowerfulUnitPowerThreshold = 5;

    public static IReadOnlyList<StaticAbilitySpec> Parse(
        string text,
        IReadOnlyList<KeywordSpec> keywords)
    {
        var staticSpecs = new List<StaticAbilitySpec>();
        var revealMana = RulePattern.Match(text,
            @"如果我从你的主牌堆中被展示，则你\{\{获得\}\}\{\{(?<amount>[0-9]+)\}\}[。.]?",
            RegexOptions.CultureInvariant);
        if (revealMana.Success)
            staticSpecs.Add(new(StaticAbilityKinds.MainDeckRevealMana, revealMana.Value,
                BehaviorImplementationStatuses.Implemented, "A main-deck reveal includes an immediate mana gain.",
                Amount: int.Parse(revealMana.Groups["amount"].Value, CultureInfo.InvariantCulture)));
        var beforeReveal = RulePattern.Match(text,
            @"当你要展示某个牌堆的卡牌时，先查看其顶部的第一张牌，你可以选择将其回收。\s*然后继续展示这些卡牌。",
            RegexOptions.CultureInvariant);
        if (beforeReveal.Success)
            staticSpecs.Add(new(StaticAbilityKinds.BeforeDeckRevealLookRecycle, beforeReveal.Value,
                BehaviorImplementationStatuses.Implemented, "Before a deck reveal instruction, privately look at its top and optionally recycle it.", Amount: 1));
        var firstPermanent = RulePattern.Match(text,
            @"于每名玩家，该玩家在其回合内在此处打出的首个单位或装备，其费用减少\{\{(?<amount>[0-9]+)\}\}",
            RegexOptions.CultureInvariant);
        if (firstPermanent.Success)
            staticSpecs.Add(new(StaticAbilityKinds.BattlefieldFirstPermanentPlayManaReduction, firstPermanent.Value,
                BehaviorImplementationStatuses.Implemented, "每名玩家自己的回合，在此处首次打出单位或装备减费。",
                int.Parse(firstPermanent.Groups["amount"].Value, CultureInfo.InvariantCulture)));
        if (text.Contains("我拥有等同于你控制装备数量的{{强攻}}数值", StringComparison.Ordinal))
            staticSpecs.Add(new(StaticAbilityKinds.UnitEquipmentCountSelfKeywords, text,
                BehaviorImplementationStatuses.Unimplemented, "Current equipment count determines the source's Assault amount.",
                GrantedKeywords: ["强攻"]));
        if (text.Contains("我拥有等同于此处敌方单位数量的{{强攻}}数值", StringComparison.Ordinal))
            staticSpecs.Add(new(StaticAbilityKinds.UnitEnemyCountHereSelfKeywords, text,
                BehaviorImplementationStatuses.Implemented, "Current enemy unit count here determines this independent Assault value.",
                GrantedKeywords: ["强攻"]));
        if (text.Contains("你查看或展示主牌堆顶部的卡牌并看到我时，可以选择将我放逐。如选择放逐，则你可以选择支付{{A}}将我打出。", StringComparison.Ordinal))
            staticSpecs.Add(new(StaticAbilityKinds.DeckObservationBanishPlay, text,
                BehaviorImplementationStatuses.Unimplemented, "Static top-deck observation banish permission with substituted generic-power play cost.", Amount: 1));
        foreach (var keyword in keywords)
        {
            staticSpecs.Add(new StaticAbilitySpec(
                "keyword",
                keyword.RawText,
                BehaviorImplementationStatuses.Unimplemented,
                "Keyword/static ability parsed for status display; full rule execution is handled by later rule domains or existing P2 mappings."));
        }

        foreach (var segment in TargetParser.SplitRulesText(text))
        {
            if (RulePattern.IsMatch(segment, @"^只要我处于法术对决中[，,]\s*你的法术便具有\{\{反应\}\}[。.]?$", RegexOptions.CultureInvariant))
            {
                staticSpecs.Add(new StaticAbilitySpec(StaticAbilityKinds.UnitInSpellDuelFriendlySpellsReaction,
                    segment, BehaviorImplementationStatuses.Implemented,
                    "此单位位于当前法术对决的战场时，控制者的法术获得反应。"));
                continue;
            }
            var equipmentDamageBonus = RulePattern.Match(segment, @"^友方装备的技能造成([0-9]+)点额外伤害[。.]?$", RegexOptions.CultureInvariant);
            if (equipmentDamageBonus.Success)
            {
                staticSpecs.Add(new StaticAbilitySpec(StaticAbilityKinds.FriendlyEquipmentSkillDamageBonus,
                    segment, BehaviorImplementationStatuses.Implemented, "友方装备技能的伤害加成。",
                    int.Parse(equipmentDamageBonus.Groups[1].Value, CultureInfo.InvariantCulture)));
                continue;
            }
            if (segment.Contains("如果你将召出符文，则改为召出同等数量的符文，外加一枚休眠的符文", StringComparison.Ordinal))
            {
                staticSpecs.Add(new StaticAbilitySpec(StaticAbilityKinds.ControllerRuneCallExtraExhausted,
                    segment, BehaviorImplementationStatuses.Unimplemented,
                    "A controller's rune-call event retains its original runes and gains one exhausted rune.", Amount: 1));
                continue;
            }
            if (segment.Contains("贴附在我身上的每件武装提供双倍基础战力加成", StringComparison.Ordinal))
            {
                staticSpecs.Add(new StaticAbilitySpec(StaticAbilityKinds.AttachedArmamentBaseMightMultiplier,
                    segment, BehaviorImplementationStatuses.Unimplemented,
                    "Armament base bonus replacement is applied by the shared continuous Might layer.", Amount: 2));
                continue;
            }
            if (segment.Contains("你的指示物以活跃状态进场", StringComparison.Ordinal))
            {
                staticSpecs.Add(new StaticAbilitySpec(
                    StaticAbilityKinds.FriendlyFilteredUnitsEnterReady,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Friendly filtered-token active-entry static ability parsed for spec-driven token-entry routing.",
                    TargetFilter: StaticAuraTargetFilters.Token));
                continue;
            }

            if (segment.Contains("当我在场上时", StringComparison.Ordinal)
                && segment.Contains("其他友方单位以活跃状态进场", StringComparison.Ordinal))
            {
                staticSpecs.Add(new StaticAbilitySpec(
                    StaticAbilityKinds.OtherFriendlyUnitsEnterReady,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Other-friendly active-entry static ability parsed for spec-driven unit-entry routing."));
                continue;
            }

            if (segment == "你打出到你所控制战场的单位以活跃状态进场。"
                || segment == "你打出到你所控制战场的单位以活跃状态进场")
            {
                staticSpecs.Add(new StaticAbilitySpec(
                    StaticAbilityKinds.FriendlyUnitsEnterReady, segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Ready entry applies only to a unit played to a battlefield currently controlled by its player.",
                    RequiresControlledBattlefieldPlay: true));
                continue;
            }

            var friendlyLevelUnitsEnterReadyMatch = RulePattern.Match(
                segment,
                @"\{\{等级(\d+)>\}\}\s*你的单位以活跃状态进场。?$",
                RegexOptions.CultureInvariant);
            if (friendlyLevelUnitsEnterReadyMatch.Success
                && int.TryParse(friendlyLevelUnitsEnterReadyMatch.Groups[1].Value, out var requiredPlayerExperience))
            {
                staticSpecs.Add(new StaticAbilitySpec(
                    StaticAbilityKinds.FriendlyUnitsEnterReady,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Level-gated friendly unit active-entry static ability parsed for spec-driven unit-entry routing.",
                    RequiredPlayerExperience: requiredPlayerExperience));
                continue;
            }

            if (RulePattern.IsMatch(segment, @"^你可以选择将我打出到一处开放的战场[。.]?$", RegexOptions.CultureInvariant))
            {
                staticSpecs.Add(new(StaticAbilityKinds.SourceUnitPlayToOpenBattlefield, segment,
                    BehaviorImplementationStatuses.Implemented, "The source unit can be played to an unoccupied, uncontrolled battlefield."));
                continue;
            }
            if (RulePattern.IsMatch(segment, @"^你可以选择将我打出到敌方控制的战场[。.]?$", RegexOptions.CultureInvariant))
            {
                staticSpecs.Add(new(StaticAbilityKinds.SourceUnitPlayToEnemyControlledBattlefield, segment,
                    BehaviorImplementationStatuses.Implemented, "The source unit may be played to a battlefield currently controlled by an opponent."));
                continue;
            }
            if (RulePattern.IsMatch(segment, @"^当我在场上时，你可以选择将友方单位打出到一处开放的战场[。.]?$", RegexOptions.CultureInvariant))
            {
                staticSpecs.Add(new(StaticAbilityKinds.FriendlyUnitPlayToOpenBattlefield, segment,
                    BehaviorImplementationStatuses.Implemented, "While this text is on the field, controlled units can be played to open battlefields."));
                continue;
            }
            var opponentScoreEntry = RulePattern.Match(segment,
                @"^如果对手的得分距离胜利得分不超过(?<distance>[0-9]+)分，则我以活跃状态进场[。.]?$",
                RegexOptions.CultureInvariant);
            if (opponentScoreEntry.Success)
            {
                staticSpecs.Add(new(StaticAbilityKinds.SourceUnitEnterReady, segment,
                    BehaviorImplementationStatuses.Implemented, "Ready entry checks the opponent's current distance from the effective winning score.",
                    MaxOpponentWinningScoreDistance: int.Parse(opponentScoreEntry.Groups["distance"].Value)));
                continue;
            }

            var sourceUnitLevelEnterReadyMatch = RulePattern.Match(
                segment,
                @"\{\{等级(\d+)>\}\}\s*我.*以活跃状态进场。?$",
                RegexOptions.CultureInvariant);
            if (sourceUnitLevelEnterReadyMatch.Success
                && int.TryParse(sourceUnitLevelEnterReadyMatch.Groups[1].Value, out var sourceUnitRequiredExperience))
            {
                staticSpecs.Add(new StaticAbilitySpec(
                    StaticAbilityKinds.SourceUnitEnterReady,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Level-gated source-unit active-entry static ability parsed for spec-driven unit-entry routing.",
                    RequiredPlayerExperience: sourceUnitRequiredExperience));
                continue;
            }

            if (RulePattern.IsMatch(
                    segment,
                    @"^如果你的废牌堆中有一张和我同名的卡牌，则我以活跃状态进场。?$",
                    RegexOptions.CultureInvariant))
            {
                staticSpecs.Add(new StaticAbilitySpec(
                    StaticAbilityKinds.SourceUnitEnterReady,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Source-unit active-entry static ability parsed for a known same-name card in the controller graveyard.",
                    RequiresSameNameCardInControllerGraveyard: true));
                continue;
            }

            if (RulePattern.IsMatch(segment, @"^如果你没有控制其他单位，则我以活跃状态进场。?$", RegexOptions.CultureInvariant))
            {
                staticSpecs.Add(new(StaticAbilityKinds.SourceUnitEnterReady, segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Ready entry requires no other controlled unit anywhere on the field.", MaxOtherControlledUnitCount: 0));
                continue;
            }

            var sourceUnitMaxHandEnterReadyMatch = RulePattern.Match(
                segment,
                @"如果你的手牌不超过(?<max>[0-9一两二三四五六七八九十]+)张，则我以活跃状态进场。?$",
                RegexOptions.CultureInvariant);
            if (sourceUnitMaxHandEnterReadyMatch.Success)
            {
                staticSpecs.Add(new StaticAbilitySpec(
                    StaticAbilityKinds.SourceUnitEnterReady,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Source-unit active-entry static ability parsed for spec-driven unit-entry routing.",
                    MaxControllerHandCount: ParseChineseNumber(sourceUnitMaxHandEnterReadyMatch.Groups["max"].Value)));
                continue;
            }

            var sourceUnitOtherControlledTaggedUnitEnterReadyMatch = RulePattern.Match(
                segment,
                @"如果你控制着其他“(?<tag>[^”]+)”(?:属性)?单位，则我以活跃状态进场。?$",
                RegexOptions.CultureInvariant);
            if (sourceUnitOtherControlledTaggedUnitEnterReadyMatch.Success)
            {
                staticSpecs.Add(new StaticAbilitySpec(
                    StaticAbilityKinds.SourceUnitEnterReady,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Source-unit active-entry static ability parsed for spec-driven controlled-tag unit requirements.",
                    RequiredOtherControlledUnitTag: sourceUnitOtherControlledTaggedUnitEnterReadyMatch.Groups["tag"].Value.Trim()));
                continue;
            }

            var sourceUnitOtherControllerBaseUnitCountEnterReadyMatch = RulePattern.Match(
                segment,
                @"如果你的基地中有不少于(?<min>[0-9一两二三四五六七八九十]+)名其他单位，则我以活跃状态进场。?$",
                RegexOptions.CultureInvariant);
            if (sourceUnitOtherControllerBaseUnitCountEnterReadyMatch.Success)
            {
                staticSpecs.Add(new StaticAbilitySpec(
                    StaticAbilityKinds.SourceUnitEnterReady,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Source-unit active-entry static ability parsed for spec-driven controller base unit-count requirements.",
                    RequiredOtherControllerBaseUnitCount: ParseChineseNumber(sourceUnitOtherControllerBaseUnitCountEnterReadyMatch.Groups["min"].Value)));
                continue;
            }

            if (RulePattern.IsMatch(
                    segment,
                    @"^如果你将我打出至一处战场，则我以活跃状态进场。?$",
                    RegexOptions.CultureInvariant))
            {
                staticSpecs.Add(new StaticAbilitySpec(
                    StaticAbilityKinds.SourceUnitEnterReady,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Source-unit active-entry static ability parsed for spec-driven battlefield-destination requirements.",
                    RequiresBattlefieldDestination: true));
                continue;
            }

            if (RulePattern.IsMatch(
                    segment,
                    @"^如果本回合内有单位被摧毁，则我以活跃状态进场。?$",
                    RegexOptions.CultureInvariant))
            {
                staticSpecs.Add(new StaticAbilitySpec(
                    StaticAbilityKinds.SourceUnitEnterReady,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Source-unit active-entry static ability parsed for spec-driven unit-destroyed-this-turn requirements.",
                    RequiresUnitDestroyedThisTurn: true));
                continue;
            }

            if (RulePattern.IsMatch(
                    segment,
                    @"^如果对手已控制任意战场，则我以活跃状态进场。?$",
                    RegexOptions.CultureInvariant))
            {
                staticSpecs.Add(new StaticAbilitySpec(
                    StaticAbilityKinds.SourceUnitEnterReady,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Source-unit active-entry static ability parsed for spec-driven opponent battlefield requirements.",
                    RequiredOpponentControlledBattlefieldCount: 1));
                continue;
            }

            if (RulePattern.IsMatch(
                    segment,
                    @"^我以活跃状态进场。?$",
                    RegexOptions.CultureInvariant))
            {
                staticSpecs.Add(new StaticAbilitySpec(
                    StaticAbilityKinds.SourceUnitEnterReady,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Unconditional source-unit active-entry static ability parsed for spec-driven unit-entry routing."));
                continue;
            }

            if (segment.TrimEnd('。') == "如果我位于战场上，则对手只能把单位打到自己的基地") {
                staticSpecs.Add(new StaticAbilitySpec(StaticAbilityKinds.BattlefieldOpponentUnitsBaseOnly,
                    segment, BehaviorImplementationStatuses.Implemented, "Shared public battlefield source play restriction."));
                continue;
            }
            if (segment.TrimEnd('。') == "如果我位于战场上，则禁止敌方单位和装备通过法术或技能效果变为活跃状态") {
                staticSpecs.Add(new StaticAbilitySpec(StaticAbilityKinds.BattlefieldEnemyUnitEquipmentCannotReadyByEffect,
                    segment, BehaviorImplementationStatuses.Implemented, "Shared public battlefield source effect-ready restriction."));
                continue;
            }

            if (segment.Contains("无法变为活跃状态", StringComparison.Ordinal)
                || segment.Contains("不能变为活跃状态", StringComparison.Ordinal))
            {
                staticSpecs.Add(new StaticAbilitySpec(
                    StaticAbilityKinds.UnitCannotBecomeActive,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Unit cannot-become-active static ability parsed for spec-driven ready prevention."));
                continue;
            }

            if (RulePattern.IsMatch(segment, @"^除非我处于战斗中，否则我无法被敌方法术和技能选作目标。?$", RegexOptions.CultureInvariant))
            {
                staticSpecs.Add(new StaticAbilitySpec(StaticAbilityKinds.SourceUnitEnemySpellSkillTargetProtection,
                    segment, BehaviorImplementationStatuses.Unimplemented,
                    "Enemy spell and skill target protection applies while the source is outside combat.",
                    RequiresSourceOutsideBattle: true));
                continue;
            }

            var selfDamageImmunity = RulePattern.Match(segment,
                @"^(?<empowered>\{\{已强化>\}\}\s*)?(?:我获得\{\{S\}\}\+\d+[，,]且)?(?<outside>除非我处于战斗中，否则)?我无法受到伤害。?$",
                RegexOptions.CultureInvariant);
            if (selfDamageImmunity.Success)
            {
                staticSpecs.Add(new StaticAbilitySpec(StaticAbilityKinds.SourceUnitDamageImmunity,
                    segment, BehaviorImplementationStatuses.Unimplemented,
                    "Damage immunity follows current empowerment and combat presence.",
                    RequiresSourceOutsideBattle: selfDamageImmunity.Groups["outside"].Success ? true : null,
                    RequiresSourceEmpowered: selfDamageImmunity.Groups["empowered"].Success ? true : null));
                continue;
            }

            var sourceUnitEnemySpellSkillTargetProtectionMatch = RulePattern.Match(
                segment,
                @"^(?:\{\{等级(?<level>\d+)>\}\}\s*)?(?:我无法被敌方法术和技能选作目标|敌方法术和技能无法将我选作目标)。?$",
                RegexOptions.CultureInvariant);
            if (sourceUnitEnemySpellSkillTargetProtectionMatch.Success)
            {
                var targetProtectionRequiredExperience = sourceUnitEnemySpellSkillTargetProtectionMatch.Groups["level"].Success
                    && int.TryParse(sourceUnitEnemySpellSkillTargetProtectionMatch.Groups["level"].Value, out var level)
                        ? level
                        : (int?)null;
                staticSpecs.Add(new StaticAbilitySpec(
                    StaticAbilityKinds.SourceUnitEnemySpellSkillTargetProtection,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Source-unit enemy spell/skill target protection parsed for spec-driven target legality routing.",
                    RequiredPlayerExperience: targetProtectionRequiredExperience));
                continue;
            }

            if (segment.TrimEnd('。', '.') == "你此处战力低于我的单位无法被敌方法术或技能选作目标")
            {
                staticSpecs.Add(new StaticAbilitySpec(StaticAbilityKinds.HereLowerMightFriendlyUnitEnemyTargetProtection,
                    segment, BehaviorImplementationStatuses.Implemented,
                    "A current higher-Might friendly unit here prevents enemy spell and skill targeting."));
                continue;
            }
            if (segment.TrimEnd('。', '.') is "此处战力低于我的敌方单位无法造成战斗伤害"
                or "此处战力低于我的敌方单位无法在战斗中造成伤害")
            {
                staticSpecs.Add(new StaticAbilitySpec(StaticAbilityKinds.HereLowerMightEnemyUnitCombatDamagePrevention,
                    segment, BehaviorImplementationStatuses.Implemented,
                    "A current higher-Might enemy unit here prevents combat damage without changing Might."));
                continue;
            }

            if (segment.TrimEnd('。', '.') == "我无法造成战斗伤害")
            {
                staticSpecs.Add(new StaticAbilitySpec(StaticAbilityKinds.UnitCannotDealCombatDamage, segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "The source contributes no combat damage; its Might and spell/skill damage remain unchanged."));
                continue;
            }
            if (RulePattern.IsMatch(segment, @"^除非此处有一件友方装备[，,]\s*否则我无法造成战斗伤害[。.]?$",
                RegexOptions.CultureInvariant))
            {
                staticSpecs.Add(new StaticAbilitySpec(StaticAbilityKinds.UnitFriendlyEquipmentHereCombatDamage,
                    segment, BehaviorImplementationStatuses.Unimplemented,
                    "A current friendly face-up equipment at the source's location permits combat damage."));
                continue;
            }
            var exactOtherFriendlyBattlefieldCombatDamage = RulePattern.Match(segment,
                @"^除非我所在的战场上受你控制的其他单位有且仅有(?<count>[0-9一两二三四五六七八九十]+)个，否则我无法造成战斗伤害[。]?$",
                RegexOptions.CultureInvariant);
            if (exactOtherFriendlyBattlefieldCombatDamage.Success)
            {
                staticSpecs.Add(new StaticAbilitySpec(StaticAbilityKinds.UnitExactOtherFriendlyBattlefieldCombatDamage,
                    segment, BehaviorImplementationStatuses.Unimplemented,
                    "Current exact other friendly battlefield-unit count gates combat damage without changing Might or lethal thresholds.",
                    RequiredExactOtherFriendlyBattlefieldUnits: ParseChineseNumber(exactOtherFriendlyBattlefieldCombatDamage.Groups["count"].Value)));
                continue;
            }

            var exactOtherFriendlyBattlefieldKeywords = RulePattern.Match(segment,
                @"^如果我所在的战场上受你控制的其他单位有且仅有(?<count>[0-9一两二三四五六七八九十]+)个，则我获得(?<keywords>(?:\{\{[^}]+\}\})+)[。]?$",
                RegexOptions.CultureInvariant);
            if (exactOtherFriendlyBattlefieldKeywords.Success)
            {
                staticSpecs.Add(new StaticAbilitySpec(StaticAbilityKinds.UnitExactOtherFriendlyBattlefieldKeywords,
                    segment, BehaviorImplementationStatuses.Unimplemented,
                    "Exact other friendly units at the source's current battlefield grant conditional keywords in the shared layer.",
                    GrantedKeywords: ParseGrantedKeywords(exactOtherFriendlyBattlefieldKeywords.Groups["keywords"].Value),
                    RequiredExactOtherFriendlyBattlefieldUnits: ParseChineseNumber(exactOtherFriendlyBattlefieldKeywords.Groups["count"].Value)));
                continue;
            }

            var unitPowerfulSelfKeywordsMatch = RulePattern.Match(
                segment,
                @"如果我变为\{\{强力\}\}单位，则我获得(?<keywords>.+?)(?:。?（战力达到(?<threshold>[0-9一两二三四五六七八九十]+)或以上时，即为强力单位。）)?。?$",
                RegexOptions.CultureInvariant);
            if (unitPowerfulSelfKeywordsMatch.Success)
            {
                var grantedKeywords = ParseGrantedKeywords(unitPowerfulSelfKeywordsMatch.Groups["keywords"].Value);
                if (grantedKeywords.Count > 0)
                {
                    var threshold = unitPowerfulSelfKeywordsMatch.Groups["threshold"].Success
                        ? ParseChineseNumber(unitPowerfulSelfKeywordsMatch.Groups["threshold"].Value)
                        : PowerfulUnitPowerThreshold;
                    staticSpecs.Add(new StaticAbilitySpec(
                        StaticAbilityKinds.UnitPowerfulSelfKeywords,
                        segment,
                        BehaviorImplementationStatuses.Unimplemented,
                        "Unit powerful-threshold self keyword static ability parsed for spec-driven keyword grant routing.",
                        RequiredPowerThreshold: threshold,
                        GrantedKeywords: grantedKeywords));
                    continue;
                }
            }

            var boonWaiver = RulePattern.IsMatch(segment,
                @"^(?:当你打出此牌时|打出此牌时)，你可以选择消耗一个增益作为额外费用，以此无视(?:此法术|本法术)的费用。?$",
                RegexOptions.CultureInvariant);
            if (boonWaiver)
            {
                staticSpecs.Add(new StaticAbilitySpec(StaticAbilityKinds.SourceConsumeBoonIgnoreBaseCosts,
                    segment, BehaviorImplementationStatuses.Unimplemented,
                    "A selected controlled-unit boon is an additional play cost; only base mana and power are ignored.", Amount: 1));
                continue;
            }
            if (RulePattern.IsMatch(segment, @"^当你打出我时，可以选择消耗任意数量的增益作为额外费用。?$", RegexOptions.CultureInvariant))
            {
                staticSpecs.Add(new StaticAbilitySpec(StaticAbilityKinds.SourceMayConsumeAnyBoonsAsAdditionalCost,
                    segment, BehaviorImplementationStatuses.Unimplemented, "Any number of controlled-unit boons may be consumed as additional costs."));
                continue;
            }
            var boonReduction = RulePattern.Match(segment,
                @"^每消耗一个增益，就让我的费用减少\{\{(?<trait>红色|绿色|蓝色|橙色|紫色|黄色)\}\}。?$", RegexOptions.CultureInvariant);
            if (boonReduction.Success)
            {
                var trait = boonReduction.Groups["trait"].Value switch {
                    "红色" => "red", "绿色" => "green", "蓝色" => "blue", "橙色" => "orange", "紫色" => "purple", _ => "yellow" };
                staticSpecs.Add(new StaticAbilitySpec(StaticAbilityKinds.SourcePowerReductionPerConsumedBoon,
                    segment, BehaviorImplementationStatuses.Unimplemented, "Each selected boon reduces that trait in the total play cost.",
                    Amount: 1, PowerCostTrait: trait));
                continue;
            }

            var playCountCost = RulePattern.Match(segment,
                @"^你在本回合内每打出过一张牌，我的费用便减少\{\{(?<amount>[0-9一两二三四五六七八九十]+)\}\}，不得低于\{\{(?<minimum>[0-9一两二三四五六七八九十]+)\}\}。?$",
                RegexOptions.CultureInvariant);
            if (playCountCost.Success)
            {
                staticSpecs.Add(new StaticAbilitySpec(StaticAbilityKinds.SourceCostReductionPerCardPlayedThisTurn,
                    segment, BehaviorImplementationStatuses.Unimplemented,
                    "Self cost reduction counts this player's confirmed cards in this turn; its floor belongs only to this reducer.",
                    Amount: ParseChineseNumber(playCountCost.Groups["amount"].Value),
                    MinimumManaCost: ParseChineseNumber(playCountCost.Groups["minimum"].Value)));
                continue;
            }

            var conquestCost = RulePattern.Match(segment,
                @"^你在本回合内每征服过一处战场，我的费用便减少\{\{(?<amount>[0-9一两二三四五六七八九十]+)\}\}。?$",
                RegexOptions.CultureInvariant);
            if (conquestCost.Success)
            {
                staticSpecs.Add(new StaticAbilitySpec(StaticAbilityKinds.SourceCostReductionPerConqueredBattlefieldThisTurn,
                    segment, BehaviorImplementationStatuses.Unimplemented,
                    "Self cost reduction uses this controller's distinct conquered battlefields in the current turn.",
                    Amount: ParseChineseNumber(conquestCost.Groups["amount"].Value)));
                continue;
            }

            var powerfulUnitCostReductionMatch = RulePattern.Match(
                segment,
                @"你每控制一名\{\{强力\}\}单位，我的费用便减少\{\{(?<amount>[0-9一两二三四五六七八九十]+)\}\}(?:。?（战力达到(?<threshold>[0-9一两二三四五六七八九十]+)或以上时，即为强力单位。）)?。?$",
                RegexOptions.CultureInvariant);
            if (powerfulUnitCostReductionMatch.Success)
            {
                staticSpecs.Add(new StaticAbilitySpec(
                    StaticAbilityKinds.SourceCostReductionPerControlledPowerfulUnit,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Self cost reduction per controlled Powerful unit, evaluated through current field Might.",
                    Amount: ParseChineseNumber(powerfulUnitCostReductionMatch.Groups["amount"].Value),
                    RequiredPowerThreshold: powerfulUnitCostReductionMatch.Groups["threshold"].Success
                        ? ParseChineseNumber(powerfulUnitCostReductionMatch.Groups["threshold"].Value)
                        : PowerfulUnitPowerThreshold));
                continue;
            }

            var battlefieldCostKind = segment switch {
                var costText when costText.Contains("此处的物体选为目标", StringComparison.Ordinal)
                    && costText.Contains("无视{{法盾}}", StringComparison.Ordinal) => StaticAbilityKinds.BattlefieldIgnoreSpellshield,
                var costText when costText.Contains("此处的法术对决", StringComparison.Ordinal)
                    && costText.Contains("拥有{{反应}}的卡牌费用增加{{A}}", StringComparison.Ordinal) => StaticAbilityKinds.BattlefieldReactionPowerIncrease,
                var costText when costText.Contains("此处同为友方的一名或多名单位选为目标", StringComparison.Ordinal)
                    && costText.Contains("费用减少{{A}}", StringComparison.Ordinal) => StaticAbilityKinds.BattlefieldFriendlyTargetSpellPowerReduction,
                var costText when costText.Contains("你在此处的单位的{{强化}}费用减少{{1}}或{{A}}", StringComparison.Ordinal)
                    => StaticAbilityKinds.BattlefieldEmpowerCostReduction,
                _ => null
            };
            if (battlefieldCostKind is not null) {
                staticSpecs.Add(new StaticAbilitySpec(battlefieldCostKind, segment,
                    BehaviorImplementationStatuses.Unimplemented, "Battlefield cost modifier routed through shared payment rules.", 1));
                continue;
            }

            if (segment.Contains("每回合首次打出的友方装备的主动技能", StringComparison.Ordinal)
                && segment.Contains("该技能费用减少{{1}}", StringComparison.Ordinal)) {
                staticSpecs.Add(new StaticAbilitySpec(StaticAbilityKinds.BattlefieldFirstEquipmentAbilityManaReduction,
                    segment, BehaviorImplementationStatuses.Unimplemented, "First equipment activation mana reduction while controlled.", 1));
                continue;
            }

            var battlefieldEchoCostReductionMatch = RulePattern.Match(
                segment,
                @"友方\{\{回响\}\}的费用减少\{\{(\d+)\}\}",
                RegexOptions.CultureInvariant);
            if (battlefieldEchoCostReductionMatch.Success
                && int.TryParse(battlefieldEchoCostReductionMatch.Groups[1].Value, out var echoCostReductionAmount))
            {
                staticSpecs.Add(new StaticAbilitySpec(
                    StaticAbilityKinds.BattlefieldEchoCostReduction,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Battlefield Echo cost-reduction static ability parsed for B4 routing; execution is available when engine support reads BehaviorSpec.StaticAbilities.",
                    echoCostReductionAmount));
                continue;
            }

            var battlefieldEquipmentCostReductionMatch = RulePattern.Match(
                segment,
                @"第一件友方装备的费用减少\{\{(\d+)\}\}",
                RegexOptions.CultureInvariant);
            if (battlefieldEquipmentCostReductionMatch.Success
                && int.TryParse(battlefieldEquipmentCostReductionMatch.Groups[1].Value, out var equipmentCostReductionAmount))
            {
                staticSpecs.Add(new StaticAbilitySpec(
                    StaticAbilityKinds.BattlefieldEquipmentCostReduction,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Battlefield equipment cost-reduction static ability parsed for B4 routing; execution is available when engine support reads BehaviorSpec.StaticAbilities.",
                    equipmentCostReductionAmount));
                continue;
            }

            var battlefieldGrantUnitExperienceMatch = RulePattern.Match(
                segment,
                @"此处的单位获得“\{\{横置\}\}：获得(\d+)经验",
                RegexOptions.CultureInvariant);
            if (battlefieldGrantUnitExperienceMatch.Success
                && int.TryParse(battlefieldGrantUnitExperienceMatch.Groups[1].Value, out var experienceAmount))
            {
                staticSpecs.Add(new StaticAbilitySpec(
                    StaticAbilityKinds.BattlefieldGrantUnitExperienceAbility,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Battlefield granted unit experience activated ability parsed for B4 routing; execution is available when engine support reads BehaviorSpec.StaticAbilities.",
                    experienceAmount));
                continue;
            }

            var controllerDamageBonus = RulePattern.Match(segment,
                @"你的法术和技能造成的伤害\+([0-9]+)", RegexOptions.CultureInvariant);
            if (controllerDamageBonus.Success)
            {
                staticSpecs.Add(new StaticAbilitySpec(StaticAbilityKinds.ControllerSpellSkillDamageBonus,
                    segment, BehaviorImplementationStatuses.Unimplemented,
                    "Controller damage bonus parsed; shared distributed damage applies it to the total pool (715.3).",
                    int.Parse(controllerDamageBonus.Groups[1].Value, CultureInfo.InvariantCulture)));
                continue;
            }

            var battlefieldTargetDamageBonusMatch = RulePattern.Match(
                segment,
                @"(?:以此处的单位作为目标的法术或技能，|法术和技能对此处的单位)造成的伤害\+(\d+)",
                RegexOptions.CultureInvariant);
            if (battlefieldTargetDamageBonusMatch.Success
                && int.TryParse(battlefieldTargetDamageBonusMatch.Groups[1].Value, out var damageBonusAmount))
            {
                staticSpecs.Add(new StaticAbilitySpec(
                    StaticAbilityKinds.BattlefieldTargetSpellSkillDamageBonus,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Battlefield target spell/skill damage bonus parsed for B4 routing; execution is available when engine support reads BehaviorSpec.StaticAbilities.",
                    damageBonusAmount));
                continue;
            }

            if (segment.Contains("所有友方传奇获得", StringComparison.Ordinal)
                && segment.Contains("将你控制的一件武装贴附到你控制的一名单位", StringComparison.Ordinal))
            {
                staticSpecs.Add(new StaticAbilitySpec(
                    StaticAbilityKinds.BattlefieldGrantLegendAttachArmament,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Battlefield granted legend attach-armament activated ability parsed for B4 routing; execution is available when engine support reads BehaviorSpec.StaticAbilities."));
                continue;
            }

            if (segment.Contains("单位无法从此处移动到基地", StringComparison.Ordinal))
            {
                staticSpecs.Add(new StaticAbilitySpec(
                    StaticAbilityKinds.BattlefieldPreventMoveToBase,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Battlefield prevent-move-to-base static ability parsed for B4 routing; execution remains gated until engine support reads BehaviorSpec.StaticAbilities."));
                continue;
            }

            var unitPlayGrant = RulePattern.Match(segment,
                @"任何玩家都可以选择支付((?:\{\{A\}\})+)，作为打出“([^”]+)”属性单位的额外费用",
                RegexOptions.CultureInvariant);
            if (unitPlayGrant.Success && text.Contains("若如此做，则将其打出到此战场", StringComparison.Ordinal))
            {
                staticSpecs.Add(new StaticAbilitySpec(StaticAbilityKinds.BattlefieldFilteredUnitPlayAdditionalPower,
                    segment, BehaviorImplementationStatuses.Unimplemented,
                    "Optional additional generic power grants a unit play location; ordinary prohibitions still apply.",
                    Regex.Matches(unitPlayGrant.Groups[1].Value, @"\{\{A\}\}").Count,
                    TargetFilter: StaticAuraTargetFilters.TagPrefix + unitPlayGrant.Groups[2].Value));
                continue;
            }
            if (segment.Contains("你只能将我打出到你本回合征服的战场上", StringComparison.Ordinal))
            {
                staticSpecs.Add(new StaticAbilitySpec(StaticAbilityKinds.UnitPlayOnlyToConqueredBattlefieldThisTurn,
                    segment, BehaviorImplementationStatuses.Unimplemented,
                    "Unit play is restricted to battlefields conquered by its controller during the current turn."));
                continue;
            }

            if (segment.Contains("单位无法被打出到此处", StringComparison.Ordinal))
            {
                staticSpecs.Add(new StaticAbilitySpec(
                    StaticAbilityKinds.BattlefieldPreventUnitPlay,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Battlefield prevent-unit-play static ability parsed for B4 routing; execution remains gated until engine support reads BehaviorSpec.StaticAbilities."));
                continue;
            }

            var battlefieldScoreDelayMatch = RulePattern.Match(
                segment,
                @"每名玩家在各自的第([0-9一两二三四五六七八九十]+)回合开始前，无法从此处获得分数",
                RegexOptions.CultureInvariant);
            if (battlefieldScoreDelayMatch.Success)
            {
                staticSpecs.Add(new StaticAbilitySpec(
                    StaticAbilityKinds.BattlefieldScoreDelayUntilTurn,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Battlefield score-delay static ability parsed for B4 routing; execution is available when engine support reads BehaviorSpec.StaticAbilities.",
                    ParseChineseNumber(battlefieldScoreDelayMatch.Groups[1].Value)));
                continue;
            }

            var battlefieldWinningScoreIncreaseMatch = RulePattern.Match(
                segment,
                @"使赢得游戏所需的分数\+([0-9一两二三四五六七八九十]+)",
                RegexOptions.CultureInvariant);
            if (battlefieldWinningScoreIncreaseMatch.Success)
            {
                staticSpecs.Add(new StaticAbilitySpec(
                    StaticAbilityKinds.BattlefieldWinningScoreIncrease,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Battlefield winning-score increase static ability parsed for B4 routing; execution is available when engine support reads BehaviorSpec.StaticAbilities.",
                    ParseChineseNumber(battlefieldWinningScoreIncreaseMatch.Groups[1].Value)));
                continue;
            }

            var battlefieldDestroyedInBattleRecallMatch = RulePattern.Match(
                segment,
                @"如果此处的一名单位在战斗中被摧毁，其控制者可以选择支付(?<cost>(?:\{\{A\}\})+)，以此改为移除其所受伤害、将其变为休眠状态、并将其召回",
                RegexOptions.CultureInvariant);
            if (battlefieldDestroyedInBattleRecallMatch.Success)
            {
                staticSpecs.Add(new StaticAbilitySpec(
                    StaticAbilityKinds.BattlefieldDestroyedInBattlePayRecallReplacement,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Battlefield battle-destroyed pay-power recall replacement parsed for B4 routing; execution is available when engine support reads BehaviorSpec.StaticAbilities.",
                    ParsePowerCostSymbols(battlefieldDestroyedInBattleRecallMatch.Groups["cost"].Value)));
                continue;
            }

            if (segment.Contains("你可以选择在此处额外布置一张{{待命}}卡牌", StringComparison.Ordinal))
            {
                staticSpecs.Add(new StaticAbilitySpec(
                    StaticAbilityKinds.BattlefieldExtraStandbyDestination,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Battlefield extra-standby destination static ability parsed for B4 routing; execution is available when engine support reads BehaviorSpec.StaticAbilities."));
                continue;
            }

            if (segment.Contains("你在我所处战场的{{瞬息}}效果不会触发", StringComparison.Ordinal))
            {
                staticSpecs.Add(new StaticAbilitySpec(
                    StaticAbilityKinds.SameBattlefieldEphemeralTurnStartSuppression,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Same-battlefield Ephemeral turn-start suppression parsed for spec-driven lifecycle routing.",
                    TargetFilter: StaticAuraTargetFilters.TagPrefix + "瞬息"));
            }
        }

        foreach (var segment in TargetParser.SplitRulesText(text)
            .Where(segment => segment.Contains("不能", StringComparison.Ordinal)
                || segment.Contains("可以从", StringComparison.Ordinal)))
        {
            staticSpecs.Add(new StaticAbilitySpec(
                "continuous-text",
                segment,
                BehaviorImplementationStatuses.Unimplemented,
                "Continuous text parsed for status display; enforcement is outside the P3 skeleton."));
        }

        return staticSpecs
            .GroupBy(spec => $"{spec.Kind}\n{spec.Text}", StringComparer.Ordinal)
            .Select(group => group.First())
            .ToArray();
    }

    private static IReadOnlyList<string> ParseGrantedKeywords(string raw)
    {
        return RulePattern.Matches(raw, @"\{\{([^}]+)\}\}", RegexOptions.CultureInvariant)
            .Select(match => match.Groups[1].Value.Trim())
            .Where(keyword => !string.IsNullOrWhiteSpace(keyword))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    private static int ParseChineseNumber(string raw)
    {
        if (int.TryParse(raw, out var numeric))
        {
            return numeric;
        }

        return raw switch
        {
            "一" => 1,
            "两" => 2,
            "二" => 2,
            "三" => 3,
            "四" => 4,
            "五" => 5,
            "六" => 6,
            "七" => 7,
            "八" => 8,
            "九" => 9,
            "十" => 10,
            _ => 1
        };
    }

    private static int ParsePowerCostSymbols(string raw)
    {
        return RulePattern.Matches(raw, @"\{\{A\}\}", RegexOptions.CultureInvariant).Count;
    }
}

public static class StaticAuraParser
{
    private const string RuleTextLayer = "RULE_TEXT";
    private const string StaticAuraLayer = "STATIC_AURA";

    public static IReadOnlyList<StaticAuraSpec> Parse(string text)
    {
        var auras = new List<StaticAuraSpec>();
        var empoweredFriendlyPower = RulePattern.Match(text,
            @"你的单位获得\{\{S\}\}\+(\d+)。如果我\{\{已强化\}\}，则改为让其获得\{\{S\}\}\+(\d+)", RegexOptions.CultureInvariant);
        if (empoweredFriendlyPower.Success)
            auras.Add(new(StaticAuraKinds.FriendlyUnitsPower, StaticAuraLayer, "WHILE_SOURCE_AND_TARGET_ON_PUBLIC_FIELD",
                StaticAuraTargetScopes.FriendlyUnits, StaticAuraParticipantScopes.FriendlyPublicUnits,
                int.Parse(empoweredFriendlyPower.Groups[1].Value), empoweredFriendlyPower.Value,
                BehaviorImplementationStatuses.Unimplemented, "The current source empowerment selects the aura magnitude.",
                PowerDeltaIfSourceEmpowered: int.Parse(empoweredFriendlyPower.Groups[2].Value)));
        foreach (var segment in TargetParser.SplitRulesText(text))
        {
            var allFriendlyPower = RulePattern.Match(segment,
                @"^\s*你的所有单位具有\{\{S\}\}\+(\d+)。?\s*$", RegexOptions.CultureInvariant);
            if (allFriendlyPower.Success)
            {
                auras.Add(new(StaticAuraKinds.FriendlyUnitsPower, StaticAuraLayer, "WHILE_SOURCE_AND_TARGET_ON_PUBLIC_FIELD",
                    StaticAuraTargetScopes.FriendlyUnits, StaticAuraParticipantScopes.FriendlyPublicUnits,
                    int.Parse(allFriendlyPower.Groups[1].Value), segment, BehaviorImplementationStatuses.Unimplemented,
                    "All friendly public units receive the printed power bonus while this source remains on the field."));
                continue;
            }
            var runeThresholdPower = RulePattern.Match(segment,
                @"^如果你拥有不少于(?<runes>[0-9]+|[一两二三四五六七八九十])枚符文[，,]则我获得\{\{S\}\}\+(?<power>[0-9]+)[。.]?$",
                RegexOptions.CultureInvariant);
            if (runeThresholdPower.Success
                && TargetParser.ParseChineseNumber(runeThresholdPower.Groups["runes"].Value) is > 0 and var requiredRunes
                && int.TryParse(runeThresholdPower.Groups["power"].Value, out var runePower) && runePower > 0)
            {
                auras.Add(new(StaticAuraKinds.SourceObjectPower, StaticAuraLayer, "WHILE_SOURCE_ON_PUBLIC_FIELD",
                    StaticAuraTargetScopes.SourceObject, StaticAuraParticipantScopes.SourceObject, runePower, segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Recompute the source bonus from the current controller's public runes in play.",
                    RequiredControllerRuneCount: requiredRunes));
                continue;
            }
            var sameNameCount = RulePattern.Match(segment,
                @"你在此处每控制一名和我同名的其他单位，我便获得\{\{S\}\}\+(\d+)", RegexOptions.CultureInvariant);
            if (sameNameCount.Success)
            {
                auras.Add(new(StaticAuraKinds.SourceOtherSameNameUnitCountPower, StaticAuraLayer, "WHILE_SOURCE_ON_PUBLIC_FIELD",
                    StaticAuraTargetScopes.SourceObject, StaticAuraParticipantScopes.SameLocationOtherFriendlySameNameUnits,
                    int.Parse(sameNameCount.Groups[1].Value), segment, BehaviorImplementationStatuses.Unimplemented,
                    "Other visible friendly units with the current source name at its current location determine Might."));
                continue;
            }
            if (segment.TrimEnd('。', '.') == "把你的分数加到我的战力上")
            {
                auras.Add(new StaticAuraSpec(StaticAuraKinds.SourceControllerScorePower, StaticAuraLayer,
                    "WHILE_SOURCE_ON_PUBLIC_FIELD", StaticAuraTargetScopes.SourceObject,
                    StaticAuraParticipantScopes.SourceObject, 1, segment, BehaviorImplementationStatuses.Unimplemented,
                    "Recompute the source bonus from its current controller's score."));
                continue;
            }
            if (segment.Contains("提升我的战力，数值等同于你废牌堆的卡牌数量", StringComparison.Ordinal))
            {
                auras.Add(new StaticAuraSpec(StaticAuraKinds.SourceGraveyardCountPower, StaticAuraLayer,
                    "WHILE_SOURCE_ON_PUBLIC_FIELD", StaticAuraTargetScopes.SourceObject,
                    StaticAuraParticipantScopes.SourceObject, 1, segment, BehaviorImplementationStatuses.Unimplemented,
                    "Current controller graveyard count is recomputed by the shared power layer.", PowerMultiplierZone: "GRAVEYARD"));
                continue;
            }
            var sourceEnemyStatus = RulePattern.Match(segment,
                @"^如果此处有一名被眩晕的敌方单位[，,]则我获得\{\{S\}\}\+(?<delta>\d+)[。.]?$",
                RegexOptions.CultureInvariant);
            if (sourceEnemyStatus.Success && int.TryParse(sourceEnemyStatus.Groups["delta"].Value, out var sourceDelta) && sourceDelta > 0)
            {
                auras.Add(new(StaticAuraKinds.SourceObjectPowerWithSameLocationEnemy, StaticAuraLayer,
                    "WHILE_SOURCE_ON_PUBLIC_FIELD", StaticAuraTargetScopes.SourceObject,
                    StaticAuraParticipantScopes.SameLocationEnemyFilteredPublicUnits, sourceDelta, segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Recompute the fixed source bonus while at least one matching enemy occupies the same location.",
                    TargetFilter: StaticAuraTargetFilters.Stunned, RequiredParticipantCount: 1));
                continue;
            }
            var enemyStatusPower = RulePattern.Match(segment,
                @"^此处被眩晕的敌方单位\{\{S\}\}(?<delta>-\d+)[，,]\s*不得低于(?<minimum>\d+)\{\{S\}\}[。.]?$",
                RegexOptions.CultureInvariant);
            if (enemyStatusPower.Success && int.TryParse(enemyStatusPower.Groups["delta"].Value, out var enemyDelta)
                && enemyDelta < 0 && int.TryParse(enemyStatusPower.Groups["minimum"].Value, out var minimum) && minimum > 0) {
                auras.Add(new(StaticAuraKinds.SameLocationEnemyFilteredPower, StaticAuraLayer,
                    "WHILE_SOURCE_AND_TARGET_ON_PUBLIC_FIELD", StaticAuraTargetScopes.SameLocationEnemyFilteredUnits,
                    StaticAuraParticipantScopes.SameLocationEnemyFilteredPublicUnits, enemyDelta, segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Passive reduction is recomputed after the numeric effects it depends on; it never snapshots a turn modifier.",
                    TargetFilter: StaticAuraTargetFilters.Stunned, MinimumPowerAfterModifier: minimum));
                continue;
            }
            var levelSourceKeywordAdded = TryAddSourceObjectLevelKeywordAuras(auras, segment);

            var sourceObjectLevelPowerMatch = RulePattern.Match(
                segment,
                @"\{\{等级(\d+)>\}\}\s*我获得\{\{S\}\}\+(\d+)",
                RegexOptions.CultureInvariant);
            if (sourceObjectLevelPowerMatch.Success
                && int.TryParse(sourceObjectLevelPowerMatch.Groups[1].Value, out var sourceObjectLevelExperience)
                && int.TryParse(sourceObjectLevelPowerMatch.Groups[2].Value, out var sourceObjectLevelPowerDelta))
            {
                auras.Add(new StaticAuraSpec(
                    StaticAuraKinds.SourceObjectPower,
                    StaticAuraLayer,
                    "WHILE_SOURCE_ON_PUBLIC_FIELD",
                    StaticAuraTargetScopes.SourceObject,
                    StaticAuraParticipantScopes.SourceObject,
                    sourceObjectLevelPowerDelta,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Static aura parsed for B1 routing; execution is available when combat power calculation reads BehaviorSpec.StaticAuras.",
                    RequiredPlayerExperience: sourceObjectLevelExperience));
                continue;
            }

            if (levelSourceKeywordAdded)
            {
                continue;
            }

            var sourceObjectFilteredPowerMatch = RulePattern.Match(
                segment,
                @"如果我拥有([^，。]+)，则我(?:额外)?获得\{\{S\}\}\+(\d+)",
                RegexOptions.CultureInvariant);
            if (sourceObjectFilteredPowerMatch.Success
                && int.TryParse(sourceObjectFilteredPowerMatch.Groups[2].Value, out var sourceObjectFilteredPowerDelta))
            {
                var tag = sourceObjectFilteredPowerMatch.Groups[1].Value
                    .Replace("{{", string.Empty, StringComparison.Ordinal)
                    .Replace("}}", string.Empty, StringComparison.Ordinal)
                    .Trim();
                if (!string.IsNullOrWhiteSpace(tag))
                {
                    auras.Add(new StaticAuraSpec(
                        StaticAuraKinds.SourceObjectFilteredPower,
                        StaticAuraLayer,
                        "WHILE_SOURCE_ON_PUBLIC_FIELD",
                        StaticAuraTargetScopes.SourceObject,
                        StaticAuraParticipantScopes.SourceObject,
                        sourceObjectFilteredPowerDelta,
                        segment,
                        BehaviorImplementationStatuses.Unimplemented,
                        "Static aura parsed for B1 routing; execution remains gated until engine support reads BehaviorSpec.StaticAuras.",
                        StaticAuraTargetFilters.TagPrefix + tag));
                    continue;
                }
            }

            var sourceObjectFilteredKeywordMatch = RulePattern.Match(
                segment,
                @"如果我拥有([^，。]+)，则我(?:额外)?获得\{\{([^}]+)\}\}(?!\+)",
                RegexOptions.CultureInvariant);
            if (sourceObjectFilteredKeywordMatch.Success)
            {
                var tag = sourceObjectFilteredKeywordMatch.Groups[1].Value
                    .Replace("{{", string.Empty, StringComparison.Ordinal)
                    .Replace("}}", string.Empty, StringComparison.Ordinal)
                    .Trim();
                var grantedKeyword = sourceObjectFilteredKeywordMatch.Groups[2].Value.Trim();
                if (!string.IsNullOrWhiteSpace(tag)
                    && !string.IsNullOrWhiteSpace(grantedKeyword)
                    && !string.Equals(grantedKeyword, "S", StringComparison.Ordinal))
                {
                    auras.Add(new StaticAuraSpec(
                        StaticAuraKinds.SourceObjectFilteredKeyword,
                        RuleTextLayer,
                        "WHILE_SOURCE_ON_PUBLIC_FIELD",
                        StaticAuraTargetScopes.SourceObject,
                        StaticAuraParticipantScopes.SourceObject,
                        0,
                        segment,
                        BehaviorImplementationStatuses.Unimplemented,
                        "Static keyword aura parsed for B2 routing; execution is available when source-object filtered keyword checks read BehaviorSpec.StaticAuras.",
                        StaticAuraTargetFilters.TagPrefix + tag,
                        GrantedKeyword: grantedKeyword));
                    continue;
                }
            }

            var friendlyObjectThreshold = RulePattern.Match(segment,
                @"^只要我所在的战场(?:上)?有不少于(?<count>[0-9]+|[一两二三四五六七八九十])个其他友方单位和/或装备，我便具有\{\{S\}\}\+(?<delta>[0-9]+)。?$",
                RegexOptions.CultureInvariant);
            if (friendlyObjectThreshold.Success
                && int.TryParse(friendlyObjectThreshold.Groups["delta"].Value, out var thresholdDelta))
            {
                var rawCount = friendlyObjectThreshold.Groups["count"].Value;
                var required = int.TryParse(rawCount, out var numericCount) ? numericCount
                    : rawCount == "两" ? 2 : "一二三四五六七八九十".IndexOf(rawCount, StringComparison.Ordinal) + 1;
                if (required > 0)
                {
                    auras.Add(new(StaticAuraKinds.SourceBattlefieldFriendlyObjectThresholdPower, StaticAuraLayer,
                        "WHILE_SOURCE_ON_PUBLIC_FIELD", StaticAuraTargetScopes.SourceObject,
                        StaticAuraParticipantScopes.SameBattlefieldOtherFriendlyPublicUnitsOrEquipment,
                        thresholdDelta, segment, BehaviorImplementationStatuses.Unimplemented,
                        "A fixed bonus while enough other friendly public units or equipment occupy the source battlefield.",
                        RequiredParticipantCount: required));
                    continue;
                }
            }

            var sourceSameLocationOtherFriendlyUnitPowerMatch = RulePattern.Match(
                segment,
                @"如果你在此处有其他单位，则我获得\{\{S\}\}\+(\d+)",
                RegexOptions.CultureInvariant);
            if (sourceSameLocationOtherFriendlyUnitPowerMatch.Success
                && int.TryParse(sourceSameLocationOtherFriendlyUnitPowerMatch.Groups[1].Value, out var sameLocationPowerDelta))
            {
                auras.Add(new StaticAuraSpec(
                    StaticAuraKinds.SourceSameLocationOtherFriendlyUnitPower,
                    StaticAuraLayer,
                    "WHILE_SOURCE_ON_PUBLIC_FIELD",
                    StaticAuraTargetScopes.SourceObject,
                    StaticAuraParticipantScopes.SameLocationOtherFriendlyPublicUnits,
                    sameLocationPowerDelta,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Static aura parsed for B1 routing; execution remains gated until engine support reads BehaviorSpec.StaticAuras.",
                    RequiredParticipantCount: 1));
                continue;
            }

            var friendlySingleDefendingUnitPowerMatch = RulePattern.Match(
                segment,
                @"如果你只有一名友方单位防守一处战场，则该单位\{\{S\}\}\+(\d+)",
                RegexOptions.CultureInvariant);
            if (friendlySingleDefendingUnitPowerMatch.Success
                && int.TryParse(friendlySingleDefendingUnitPowerMatch.Groups[1].Value, out var singleDefenderPowerDelta))
            {
                auras.Add(new StaticAuraSpec(
                    StaticAuraKinds.FriendlySingleDefendingUnitPower,
                    StaticAuraLayer,
                    "WHILE_SINGLE_FRIENDLY_UNIT_DEFENDING_BATTLEFIELD",
                    StaticAuraTargetScopes.FriendlySingleDefendingBattlefieldUnit,
                    StaticAuraParticipantScopes.SingleFriendlyDefendingBattlefieldUnit,
                    singleDefenderPowerDelta,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Combat static aura parsed for B1 routing; execution is available when combat power calculation reads BehaviorSpec.StaticAuras.",
                    RequiredDefendingUnitCount: 1));
                continue;
            }

            var friendlyLevelUnitsPowerMatch = RulePattern.Match(
                segment,
                @"\{\{等级(\d+)>\}\}\s*你的单位获得\{\{S\}\}\+(\d+)",
                RegexOptions.CultureInvariant);
            if (friendlyLevelUnitsPowerMatch.Success
                && int.TryParse(friendlyLevelUnitsPowerMatch.Groups[1].Value, out var requiredPlayerExperience)
                && int.TryParse(friendlyLevelUnitsPowerMatch.Groups[2].Value, out var friendlyUnitsPowerDelta))
            {
                auras.Add(new StaticAuraSpec(
                    StaticAuraKinds.FriendlyUnitsPower,
                    StaticAuraLayer,
                    "WHILE_SOURCE_AND_TARGET_ON_PUBLIC_FIELD",
                    StaticAuraTargetScopes.FriendlyUnits,
                    StaticAuraParticipantScopes.FriendlyPublicUnits,
                    friendlyUnitsPowerDelta,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Static aura parsed for B1 routing; execution is available when combat power calculation reads BehaviorSpec.StaticAuras.",
                    RequiredPlayerExperience: requiredPlayerExperience));
                continue;
            }

            var sourceAttackingWithAnotherUnitPowerMatch = RulePattern.Match(
                segment,
                @"如果我和另一名单位一起进攻一处战场，则我获得\{\{S\}\}\+(\d+)",
                RegexOptions.CultureInvariant);
            if (sourceAttackingWithAnotherUnitPowerMatch.Success
                && int.TryParse(sourceAttackingWithAnotherUnitPowerMatch.Groups[1].Value, out var attackingPowerDelta))
            {
                auras.Add(new StaticAuraSpec(
                    StaticAuraKinds.SourceAttackingWithAnotherUnitPower,
                    StaticAuraLayer,
                    "WHILE_SOURCE_ATTACKING_WITH_REQUIRED_ATTACKER_COUNT",
                    StaticAuraTargetScopes.SourceObject,
                    StaticAuraParticipantScopes.AttackingBattlefieldPublicUnits,
                    attackingPowerDelta,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Combat static aura parsed for B1 routing; execution is available when combat power calculation reads BehaviorSpec.StaticAuras.",
                    RequiredAttackingUnitCount: 2));
                continue;
            }

            var sourceLoneBattlePowerMatch = RulePattern.Match(
                segment,
                @"如果我独自进攻或防守一处战场，则我获得\s*\{\{S\}\}\+(\d+)",
                RegexOptions.CultureInvariant);
            if (sourceLoneBattlePowerMatch.Success
                && int.TryParse(sourceLoneBattlePowerMatch.Groups[1].Value, out var loneBattlePowerDelta))
            {
                auras.Add(new StaticAuraSpec(
                    StaticAuraKinds.SourceLoneBattlePower,
                    StaticAuraLayer,
                    "WHILE_SOURCE_ATTACKING_OR_DEFENDING_ALONE",
                    StaticAuraTargetScopes.SourceObject,
                    StaticAuraParticipantScopes.BattlefieldPublicUnits,
                    loneBattlePowerDelta,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Combat static aura parsed for B1 routing; execution is available when combat power calculation reads BehaviorSpec.StaticAuras.",
                    RequiredAttackingUnitCount: 1,
                    RequiredDefendingUnitCount: 1));
                continue;
            }

            var sourceAttackingReadyEnemyUnitPowerMatch = RulePattern.Match(
                segment,
                @"当我进攻时，如果此处有处于活跃状态的敌方单位，则让我\{\{S\}\}\+(\d+)",
                RegexOptions.CultureInvariant);
            if (sourceAttackingReadyEnemyUnitPowerMatch.Success
                && int.TryParse(sourceAttackingReadyEnemyUnitPowerMatch.Groups[1].Value, out var readyEnemyPowerDelta))
            {
                auras.Add(new StaticAuraSpec(
                    StaticAuraKinds.SourceAttackingReadyEnemyUnitPower,
                    StaticAuraLayer,
                    "WHILE_SOURCE_ATTACKING_READY_ENEMY_UNIT_BATTLEFIELD",
                    StaticAuraTargetScopes.SourceObject,
                    StaticAuraParticipantScopes.ReadyEnemyBattlefieldPublicUnits,
                    readyEnemyPowerDelta,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Combat static aura parsed for B1 routing; execution is available when combat power calculation reads BehaviorSpec.StaticAuras.",
                    RequiredReadyEnemyUnitCount: 1));
                continue;
            }

            var currentBulwarkBattlefieldPowerMatch = RulePattern.Match(
                segment,
                @"^此处拥有\{\{壁垒\}\}的单位获得\{\{S\}\}\+(\d+)。?$",
                RegexOptions.CultureInvariant);
            if (currentBulwarkBattlefieldPowerMatch.Success
                && int.TryParse(currentBulwarkBattlefieldPowerMatch.Groups[1].Value, out var currentBulwarkPowerDelta))
            {
                auras.Add(new StaticAuraSpec(
                    StaticAuraKinds.BattlefieldFilteredUnitsPower,
                    StaticAuraLayer,
                    "WHILE_SOURCE_BATTLEFIELD_AND_PARTICIPANT_AT_BATTLEFIELD",
                    StaticAuraTargetScopes.SameBattlefieldFilteredUnits,
                    StaticAuraParticipantScopes.SameBattlefieldFilteredPublicUnits,
                    currentBulwarkPowerDelta,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Current Bulwark possession uses the shared battlefield power filter.",
                    StaticAuraTargetFilters.CurrentKeywordPrefix + "壁垒"));
                continue;
            }

            var battlefieldHeroPowerMatch = RulePattern.Match(
                segment,
                @"^此处的英雄单位具有\{\{S\}\}\+(?<delta>[0-9]+)。?$",
                RegexOptions.CultureInvariant);
            if (battlefieldHeroPowerMatch.Success)
            {
                auras.Add(new StaticAuraSpec(
                    StaticAuraKinds.BattlefieldFilteredUnitsPower,
                    StaticAuraLayer,
                    "WHILE_SOURCE_BATTLEFIELD_AND_PARTICIPANT_AT_BATTLEFIELD",
                    StaticAuraTargetScopes.SameBattlefieldFilteredUnits,
                    StaticAuraParticipantScopes.SameBattlefieldFilteredPublicUnits,
                    int.Parse(battlefieldHeroPowerMatch.Groups["delta"].Value, CultureInfo.InvariantCulture),
                    segment,
                    BehaviorImplementationStatuses.Implemented,
                    "RAD 星耀殿堂：此处的英雄单位获得战力加成。",
                    StaticAuraTargetFilters.TagPrefix + "CARD_CATEGORY:英雄单位"));
                continue;
            }

            var brushBattlefieldFilteredPowerMatch = RulePattern.Match(
                segment,
                @"此处的“鸟类”、“猫科”、“犬形”、“魄罗”属性单位和艾翁单位获得\{\{S\}\}\+(\d+)",
                RegexOptions.CultureInvariant);
            if (brushBattlefieldFilteredPowerMatch.Success
                && int.TryParse(brushBattlefieldFilteredPowerMatch.Groups[1].Value, out var brushPowerDelta))
            {
                auras.Add(new StaticAuraSpec(
                    StaticAuraKinds.BattlefieldFilteredUnitsPower,
                    StaticAuraLayer,
                    "WHILE_SOURCE_BATTLEFIELD_AND_PARTICIPANT_AT_BATTLEFIELD",
                    StaticAuraTargetScopes.SameBattlefieldFilteredUnits,
                    StaticAuraParticipantScopes.SameBattlefieldFilteredPublicUnits,
                    brushPowerDelta,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Static aura parsed for B1 routing; execution remains gated until engine support reads BehaviorSpec.StaticAuras.",
                    StaticAuraTargetFilters.AnyPrefix
                    + StaticAuraTargetFilters.TagPrefix + "鸟类"
                    + "|"
                    + StaticAuraTargetFilters.TagPrefix + "猫科"
                    + "|"
                    + StaticAuraTargetFilters.TagPrefix + "犬形"
                    + "|"
                    + StaticAuraTargetFilters.TagPrefix + "魄罗"
                    + "|"
                    + StaticAuraTargetFilters.CardNamePrefix + "艾翁"));
                continue;
            }

            var battlefieldAllUnitsKeywordMatch = RulePattern.Match(
                segment,
                @"此处的单位获得\{\{([^}]+)\}\}(?!\+)",
                RegexOptions.CultureInvariant);
            if (battlefieldAllUnitsKeywordMatch.Success)
            {
                var grantedKeyword = battlefieldAllUnitsKeywordMatch.Groups[1].Value.Trim();
                if (!string.IsNullOrWhiteSpace(grantedKeyword)
                    && !string.Equals(grantedKeyword, "S", StringComparison.Ordinal))
                {
                    auras.Add(new StaticAuraSpec(
                        StaticAuraKinds.BattlefieldAllUnitsKeyword,
                        RuleTextLayer,
                        "WHILE_SOURCE_BATTLEFIELD_AND_PARTICIPANT_AT_BATTLEFIELD",
                        StaticAuraTargetScopes.SameBattlefieldUnits,
                        StaticAuraParticipantScopes.SameBattlefieldPublicUnits,
                        0,
                        segment,
                        BehaviorImplementationStatuses.Unimplemented,
                        "Static keyword aura parsed for B2 routing; execution is available when the source card reaches a supported battlefield rule-domain path.",
                        GrantedKeyword: grantedKeyword));
                    continue;
                }
            }

            var equipmentCondition = RulePattern.Match(segment, @"只要我所在的战场上有拥有\{\{([^}]+)\}\}的友方装备，我便具有\{\{S\}\}\+(\d+)", RegexOptions.CultureInvariant);
            if (equipmentCondition.Success)
            {
                auras.Add(new StaticAuraSpec(StaticAuraKinds.SourceObjectPowerWithFriendlyEquipment, StaticAuraLayer,
                    "WHILE_SOURCE_ON_PUBLIC_FIELD", StaticAuraTargetScopes.SourceObject,
                    StaticAuraParticipantScopes.SameBattlefieldFriendlyFilteredEquipment,
                    int.Parse(equipmentCondition.Groups[2].Value, CultureInfo.InvariantCulture), segment,
                    BehaviorImplementationStatuses.Unimplemented, "Conditional equipment participant aura.",
                    TargetFilter: "TAG:" + equipmentCondition.Groups[1].Value, RequiredParticipantCount: 1));
                continue;
            }

            var battlefieldFilteredKeywordMatch = RulePattern.Match(
                segment,
                @"此处拥有(?:\{\{)?([^}，。]+)(?:\}\})?的单位获得\{\{([^}]+)\}\}(?!\+)",
                RegexOptions.CultureInvariant);
            if (battlefieldFilteredKeywordMatch.Success)
            {
                var targetTag = battlefieldFilteredKeywordMatch.Groups[1].Value.Trim();
                var grantedKeyword = battlefieldFilteredKeywordMatch.Groups[2].Value.Trim();
                if (!string.IsNullOrWhiteSpace(targetTag)
                    && !string.IsNullOrWhiteSpace(grantedKeyword)
                    && !string.Equals(grantedKeyword, "S", StringComparison.Ordinal))
                {
                    auras.Add(new StaticAuraSpec(
                        StaticAuraKinds.BattlefieldFilteredUnitsKeyword,
                        RuleTextLayer,
                        "WHILE_SOURCE_BATTLEFIELD_AND_PARTICIPANT_AT_BATTLEFIELD",
                        StaticAuraTargetScopes.SameBattlefieldFilteredUnits,
                        StaticAuraParticipantScopes.SameBattlefieldFilteredPublicUnits,
                        0,
                        segment,
                        BehaviorImplementationStatuses.Unimplemented,
                        "Static keyword aura parsed for B2 routing; execution remains gated until engine support reads BehaviorSpec.StaticAuras.",
                        StaticAuraTargetFilters.TagPrefix + targetTag,
                        GrantedKeyword: grantedKeyword));
                    continue;
                }
            }

            var battlefieldIsolatedDefenderKeywordModifierMatch = RulePattern.Match(
                segment,
                @"如果防守此处的单位落单，则该单位\{\{S\}\}-(\d+)",
                RegexOptions.CultureInvariant);
            if (battlefieldIsolatedDefenderKeywordModifierMatch.Success
                && int.TryParse(battlefieldIsolatedDefenderKeywordModifierMatch.Groups[1].Value, out var isolatedDefenderPenalty))
            {
                auras.Add(new StaticAuraSpec(
                    StaticAuraKinds.BattlefieldIsolatedDefenderKeywordModifier,
                    RuleTextLayer,
                    "WHILE_SOURCE_BATTLEFIELD_AND_PARTICIPANT_AT_BATTLEFIELD",
                    StaticAuraTargetScopes.SameBattlefieldIsolatedDefender,
                    StaticAuraParticipantScopes.SameBattlefieldIsolatedDefender,
                    -isolatedDefenderPenalty,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Battlefield isolated-defender keyword modifier parsed for B2 routing; execution remains gated until engine support reads BehaviorSpec.StaticAuras.",
                    GrantedKeyword: "坚守"));
                continue;
            }

            var sameBattlefieldFriendlyFilteredCountSourcePowerMatch = RulePattern.Match(
                segment,
                @"我所处的战场(?:你)?每有一名拥有(?:\{\{)?([^}，。]+)(?:\}\})?的(?:友方)?单位，我便获得\{\{S\}\}\+(\d+)",
                RegexOptions.CultureInvariant);
            if (sameBattlefieldFriendlyFilteredCountSourcePowerMatch.Success
                && int.TryParse(sameBattlefieldFriendlyFilteredCountSourcePowerMatch.Groups[2].Value, out var sameBattlefieldCountPowerDelta))
            {
                var targetTag = sameBattlefieldFriendlyFilteredCountSourcePowerMatch.Groups[1].Value.Trim();
                auras.Add(new StaticAuraSpec(
                    StaticAuraKinds.SameBattlefieldFriendlyFilteredUnitCountToSourcePower,
                    StaticAuraLayer,
                    "WHILE_SOURCE_ON_PUBLIC_FIELD",
                    StaticAuraTargetScopes.SourceObject,
                    StaticAuraParticipantScopes.SameBattlefieldFriendlyFilteredPublicUnits,
                    sameBattlefieldCountPowerDelta,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Static aura parsed for B1 routing; execution remains gated until engine support reads BehaviorSpec.StaticAuras.",
                    StaticAuraTargetFilters.TagPrefix + targetTag));
                continue;
            }

            var sameBattlefieldFriendlyKeywordMatch = RulePattern.Match(segment,
                @"^此处的友方单位具有(?<grants>[^。（]+)", RegexOptions.CultureInvariant);
            if (sameBattlefieldFriendlyKeywordMatch.Success)
            {
                foreach (Match keyword in RulePattern.Matches(sameBattlefieldFriendlyKeywordMatch.Groups["grants"].Value,
                    @"\{\{([^}]+)\}\}", RegexOptions.CultureInvariant))
                    auras.Add(new StaticAuraSpec(StaticAuraKinds.SameBattlefieldFriendlyUnitsKeyword,
                        RuleTextLayer, "WHILE_SOURCE_AND_TARGET_AT_SAME_BATTLEFIELD",
                        StaticAuraTargetScopes.SameBattlefieldFriendlyUnits,
                        StaticAuraParticipantScopes.SameBattlefieldFriendlyPublicUnits, 0, segment,
                        BehaviorImplementationStatuses.Implemented, "Shared same-battlefield friendly keyword aura.",
                        GrantedKeyword: keyword.Groups[1].Value.Trim()));
                continue;
            }

            var conditionalSameBattlefieldOtherFriendlyKeywordMatch = RulePattern.Match(
                segment,
                @"如果我位于战场上，则你此处的其他单位获得(?<grants>[^。（]+)",
                RegexOptions.CultureInvariant);
            if (conditionalSameBattlefieldOtherFriendlyKeywordMatch.Success
                && TryAddSameBattlefieldOtherFriendlyUnitsKeywordAuras(
                    auras,
                    segment,
                    conditionalSameBattlefieldOtherFriendlyKeywordMatch.Groups["grants"].Value,
                    "WHILE_SOURCE_AND_TARGET_AT_SAME_BATTLEFIELD"))
            {
                continue;
            }

            var sameBattlefieldOtherFriendlyKeywordMatch = RulePattern.Match(
                segment,
                @"此处的其他友方单位获得(?<grants>[^。（]+)",
                RegexOptions.CultureInvariant);
            if (sameBattlefieldOtherFriendlyKeywordMatch.Success
                && TryAddSameBattlefieldOtherFriendlyUnitsKeywordAuras(
                    auras,
                    segment,
                    sameBattlefieldOtherFriendlyKeywordMatch.Groups["grants"].Value,
                    "WHILE_SOURCE_AND_TARGET_ON_PUBLIC_FIELD"))
            {
                continue;
            }

            var sameBattlefieldOtherFriendlyPowerMatch = RulePattern.Match(
                segment,
                @"此处的其他友方单位获得\{\{S\}\}\+(\d+)",
                RegexOptions.CultureInvariant);
            if (sameBattlefieldOtherFriendlyPowerMatch.Success
                && int.TryParse(sameBattlefieldOtherFriendlyPowerMatch.Groups[1].Value, out var otherFriendlyPowerDelta))
            {
                auras.Add(new StaticAuraSpec(
                    StaticAuraKinds.SameBattlefieldOtherFriendlyUnitsPowerPlusOne,
                    StaticAuraLayer,
                    "WHILE_SOURCE_AND_TARGET_AT_SAME_BATTLEFIELD",
                    StaticAuraTargetScopes.SameBattlefieldOtherFriendlyUnits,
                    StaticAuraParticipantScopes.SameBattlefieldOtherFriendlyPublicUnits,
                    otherFriendlyPowerDelta,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Static aura parsed for B1 routing; execution remains gated until engine support reads BehaviorSpec.StaticAuras."));
                continue;
            }

            var otherFriendlyPowerMatch = RulePattern.Match(
                segment,
                @"其他友方单位获得\{\{S\}\}\+(\d+)",
                RegexOptions.CultureInvariant);
            if (otherFriendlyPowerMatch.Success
                && int.TryParse(otherFriendlyPowerMatch.Groups[1].Value, out var globalOtherFriendlyPowerDelta))
            {
                auras.Add(new StaticAuraSpec(
                    StaticAuraKinds.OtherFriendlyUnitsPower,
                    StaticAuraLayer,
                    "WHILE_SOURCE_AND_TARGET_ON_PUBLIC_FIELD",
                    StaticAuraTargetScopes.OtherFriendlyUnits,
                    StaticAuraParticipantScopes.OtherFriendlyPublicUnits,
                    globalOtherFriendlyPowerDelta,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Static aura parsed for B1 routing; execution remains gated until engine support reads BehaviorSpec.StaticAuras."));
                continue;
            }

            var otherFriendlyKeywordMatch = RulePattern.Match(
                segment,
                @"其他友方单位获得\{\{([^}]+)\}\}(?!\+)",
                RegexOptions.CultureInvariant);
            if (otherFriendlyKeywordMatch.Success)
            {
                var grantedKeyword = otherFriendlyKeywordMatch.Groups[1].Value.Trim();
                if (!string.IsNullOrWhiteSpace(grantedKeyword)
                    && !string.Equals(grantedKeyword, "S", StringComparison.Ordinal))
                {
                    auras.Add(new StaticAuraSpec(
                        StaticAuraKinds.OtherFriendlyUnitsKeyword,
                        RuleTextLayer,
                        "WHILE_SOURCE_AND_TARGET_ON_PUBLIC_FIELD",
                        StaticAuraTargetScopes.OtherFriendlyUnits,
                        StaticAuraParticipantScopes.OtherFriendlyPublicUnits,
                        0,
                        segment,
                        BehaviorImplementationStatuses.Unimplemented,
                        "Static keyword aura parsed for B2 routing; execution remains gated until engine support reads BehaviorSpec.StaticAuras.",
                        GrantedKeyword: grantedKeyword));
                    continue;
                }
            }

            var sameBattlefieldOtherFriendlyBoonPowerMatch = RulePattern.Match(
                segment,
                @"我所在战场上其他拥有增益的友方单位获得\{\{S\}\}\+(\d+)",
                RegexOptions.CultureInvariant);
            if (sameBattlefieldOtherFriendlyBoonPowerMatch.Success
                && int.TryParse(sameBattlefieldOtherFriendlyBoonPowerMatch.Groups[1].Value, out var sameBattlefieldBoonPowerDelta))
            {
                auras.Add(new StaticAuraSpec(
                    StaticAuraKinds.SameBattlefieldOtherFriendlyFilteredUnitsPower,
                    StaticAuraLayer,
                    "WHILE_SOURCE_AND_TARGET_AT_SAME_BATTLEFIELD",
                    StaticAuraTargetScopes.SameBattlefieldOtherFriendlyFilteredUnits,
                    StaticAuraParticipantScopes.SameBattlefieldOtherFriendlyFilteredPublicUnits,
                    sameBattlefieldBoonPowerDelta,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Static aura parsed for B1 routing; execution remains gated until engine support reads BehaviorSpec.StaticAuras.",
                    StaticAuraTargetFilters.TagPrefix + "增益"));
                continue;
            }

            var missingFriendlyKeywordMatch = RulePattern.Match(segment,
                @"^所有拥有(?<tag>[^，。]+)的友方单位如未拥有\{\{(?<keyword>法盾)\}\}，则额外获得\{\{\k<keyword>\}\}",
                RegexOptions.CultureInvariant);
            if (missingFriendlyKeywordMatch.Success) {
                auras.Add(new StaticAuraSpec(StaticAuraKinds.FriendlyFilteredUnitsKeyword,
                    RuleTextLayer, "WHILE_SOURCE_AND_TARGET_ON_PUBLIC_FIELD",
                    StaticAuraTargetScopes.FriendlyFilteredUnits, StaticAuraParticipantScopes.FriendlyFilteredPublicUnits,
                    0, segment, BehaviorImplementationStatuses.Implemented, "Shared missing-keyword friendly aura.",
                    StaticAuraTargetFilters.TagPrefix + missingFriendlyKeywordMatch.Groups["tag"].Value,
                    GrantedKeyword: missingFriendlyKeywordMatch.Groups["keyword"].Value, OnlyIfMissingKeyword: true));
                continue;
            }

            var friendlyUnitsKeywordMatch = RulePattern.Match(segment,
                @"^友方单位(?:具有|获得)(?<grants>[^。（]+)", RegexOptions.CultureInvariant);
            if (friendlyUnitsKeywordMatch.Success && TryAddFriendlyKeywordAuras(auras, segment,
                StaticAuraTargetFilters.Unit, friendlyUnitsKeywordMatch.Groups["grants"].Value)) continue;

            var providedArmamentKeywordMatch = RulePattern.Match(segment,
                @"^你的每件武装都会提供(?<grants>\{\{[^{}]+\}\}(?:[、和]\{\{[^{}]+\}\})*)。?(?:（[^）]*）)?$",
                RegexOptions.CultureInvariant);
            if (providedArmamentKeywordMatch.Success)
            {
                foreach (Match keyword in RulePattern.Matches(providedArmamentKeywordMatch.Groups["grants"].Value,
                    @"\{\{(?<keyword>[^{}]+)\}\}", RegexOptions.CultureInvariant))
                {
                    var grantedKeyword = keyword.Groups["keyword"].Value.Trim();
                    if (string.IsNullOrWhiteSpace(grantedKeyword) || grantedKeyword == "S") continue;
                    auras.Add(new StaticAuraSpec(StaticAuraKinds.FriendlyArmamentProvidedKeyword,
                        RuleTextLayer, "WHILE_SOURCE_AND_TARGET_ON_PUBLIC_FIELD",
                        StaticAuraTargetScopes.FriendlyEquipment, StaticAuraParticipantScopes.FriendlyPublicFieldEquipment,
                        0, segment, BehaviorImplementationStatuses.Implemented,
                        "Friendly weapons provide each keyword to their attached host through the shared keyword layer.",
                        StaticAuraTargetFilters.TagPrefix + "武装",
                        GrantedKeyword: grantedKeyword));
                }
                continue;
            }

            var friendlyEquipmentKeywordMatch = RulePattern.Match(segment,
                @"^你的装备(?:具有|获得)(?<grants>[^。（]+)", RegexOptions.CultureInvariant);
            if (friendlyEquipmentKeywordMatch.Success
                && TryAddFriendlyKeywordAuras(auras, segment, "", friendlyEquipmentKeywordMatch.Groups["grants"].Value,
                    StaticAuraKinds.FriendlyEquipmentKeyword, StaticAuraTargetScopes.FriendlyEquipment,
                    StaticAuraParticipantScopes.FriendlyPublicFieldEquipment)) continue;

            var friendlyTokenUnitsKeywordMatch = RulePattern.Match(
                segment,
                @"你的指示物单位获得(?<grants>[^。（]+)",
                RegexOptions.CultureInvariant);
            if (friendlyTokenUnitsKeywordMatch.Success)
            {
                if (TryAddFriendlyKeywordAuras(
                        auras,
                        segment,
                        StaticAuraTargetFilters.UnitToken,
                        friendlyTokenUnitsKeywordMatch.Groups["grants"].Value))
                {
                    continue;
                }
            }

            var friendlyTaggedUnitsKeywordMatch = RulePattern.Match(
                segment,
                @"你的“([^”]+)”属性单位获得(?<grants>[^。（]+)",
                RegexOptions.CultureInvariant);
            if (friendlyTaggedUnitsKeywordMatch.Success)
            {
                var targetTag = friendlyTaggedUnitsKeywordMatch.Groups[1].Value.Trim();
                if (!string.IsNullOrWhiteSpace(targetTag)
                    && TryAddFriendlyKeywordAuras(
                        auras,
                        segment,
                        StaticAuraTargetFilters.TagPrefix + targetTag,
                        friendlyTaggedUnitsKeywordMatch.Groups["grants"].Value))
                {
                    continue;
                }
            }

            var friendlyTokenUnitsPowerMatch = RulePattern.Match(
                segment,
                @"你的指示物单位获得\{\{S\}\}\+(\d+)",
                RegexOptions.CultureInvariant);
            if (friendlyTokenUnitsPowerMatch.Success
                && int.TryParse(friendlyTokenUnitsPowerMatch.Groups[1].Value, out var friendlyTokenUnitsPowerDelta))
            {
                auras.Add(new StaticAuraSpec(
                    StaticAuraKinds.FriendlyFilteredUnitsPower,
                    StaticAuraLayer,
                    "WHILE_SOURCE_AND_TARGET_ON_PUBLIC_FIELD",
                    StaticAuraTargetScopes.FriendlyFilteredUnits,
                    StaticAuraParticipantScopes.FriendlyFilteredPublicUnits,
                    friendlyTokenUnitsPowerDelta,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Static aura parsed for B1 routing; execution remains gated until engine support reads BehaviorSpec.StaticAuras.",
                    StaticAuraTargetFilters.UnitToken));
                continue;
            }

            var friendlyTaggedUnitsPowerMatch = RulePattern.Match(
                segment,
                @"你的“([^”]+)”属性单位获得\{\{S\}\}\+(\d+)",
                RegexOptions.CultureInvariant);
            if (friendlyTaggedUnitsPowerMatch.Success
                && int.TryParse(friendlyTaggedUnitsPowerMatch.Groups[2].Value, out var friendlyTaggedUnitsPowerDelta))
            {
                auras.Add(new StaticAuraSpec(
                    StaticAuraKinds.FriendlyFilteredUnitsPower,
                    StaticAuraLayer,
                    "WHILE_SOURCE_AND_TARGET_ON_PUBLIC_FIELD",
                    StaticAuraTargetScopes.FriendlyFilteredUnits,
                    StaticAuraParticipantScopes.FriendlyFilteredPublicUnits,
                    friendlyTaggedUnitsPowerDelta,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Static aura parsed for B1 routing; execution remains gated until engine support reads BehaviorSpec.StaticAuras.",
                    StaticAuraTargetFilters.TagPrefix + friendlyTaggedUnitsPowerMatch.Groups[1].Value));
                continue;
            }

            var otherExhaustedPower = RulePattern.Match(segment,
                @"^你每控制一名其他休眠的单位，我便具有\{\{S\}\}\+(?<delta>[1-9][0-9]*)[。.]?$",
                RegexOptions.CultureInvariant);
            if (otherExhaustedPower.Success)
            {
                auras.Add(new(StaticAuraKinds.FriendlyFilteredUnitCountToSourcePower, StaticAuraLayer,
                    "WHILE_SOURCE_ON_PUBLIC_FIELD", StaticAuraTargetScopes.SourceObject,
                    StaticAuraParticipantScopes.OtherFriendlyFilteredPublicUnits,
                    int.Parse(otherExhaustedPower.Groups["delta"].Value, CultureInfo.InvariantCulture), segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Count other controlled public exhausted units across the field.", StaticAuraTargetFilters.Exhausted));
                continue;
            }

            var controlledTokenCount = RulePattern.Match(segment,
                @"^你每控制一[名个]指示物单位，我便获得\{\{S\}\}\+(?<delta>[1-9][0-9]*)。?$",
                RegexOptions.CultureInvariant);
            if (controlledTokenCount.Success && int.TryParse(controlledTokenCount.Groups["delta"].Value, out var tokenDelta))
            {
                auras.Add(new(StaticAuraKinds.FriendlyFilteredUnitCountToSourcePower, StaticAuraLayer,
                    "WHILE_SOURCE_ON_PUBLIC_FIELD", StaticAuraTargetScopes.SourceObject,
                    StaticAuraParticipantScopes.FriendlyFilteredPublicUnits, tokenDelta, segment,
                    BehaviorImplementationStatuses.Unimplemented, "Count controlled public token units across the board.",
                    StaticAuraTargetFilters.UnitToken));
                continue;
            }

            if (segment.Contains("每有一件友方装备", StringComparison.Ordinal)
                && segment.Contains("{{S}}+1", StringComparison.Ordinal))
            {
                auras.Add(new StaticAuraSpec(
                    StaticAuraKinds.FriendlyFieldEquipmentCountToSourceUnitPower,
                    StaticAuraLayer,
                    "WHILE_SOURCE_ON_PUBLIC_FIELD",
                    StaticAuraTargetScopes.SourceObject,
                    StaticAuraParticipantScopes.FriendlyPublicFieldEquipment,
                    1,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Static aura parsed for B1 routing; execution remains gated until engine support reads BehaviorSpec.StaticAuras."));
                continue;
            }

            var battlefieldAllUnitsPowerMatch = RulePattern.Match(
                segment,
                @"此处的所有单位获得\{\{S\}\}\+(\d+)",
                RegexOptions.CultureInvariant);
            if (battlefieldAllUnitsPowerMatch.Success
                && int.TryParse(battlefieldAllUnitsPowerMatch.Groups[1].Value, out var battlefieldAllUnitsPowerDelta))
            {
                auras.Add(new StaticAuraSpec(
                    StaticAuraKinds.BattlefieldAllUnitsPowerPlusOne,
                    StaticAuraLayer,
                    "WHILE_SOURCE_BATTLEFIELD_AND_PARTICIPANT_AT_BATTLEFIELD",
                    StaticAuraTargetScopes.SameBattlefieldUnits,
                    StaticAuraParticipantScopes.SameBattlefieldPublicUnits,
                    battlefieldAllUnitsPowerDelta,
                    segment,
                    BehaviorImplementationStatuses.Unimplemented,
                    "Static aura parsed for B1 routing; execution remains gated until engine support reads BehaviorSpec.StaticAuras."));
            }
        }

        return auras
            .GroupBy(
                aura => $"{aura.Kind}\n{aura.TargetFilter}\n{aura.GrantedKeyword}\n{aura.PowerDeltaPerParticipant}\n{aura.Text}",
                StringComparer.Ordinal)
            .Select(group => group.First())
            .ToArray();
    }

    private static bool TryAddFriendlyKeywordAuras(
        List<StaticAuraSpec> auras,
        string segment,
        string targetFilter,
        string grantsText,
        string kind = StaticAuraKinds.FriendlyFilteredUnitsKeyword,
        string targetScope = StaticAuraTargetScopes.FriendlyFilteredUnits,
        string participantScope = StaticAuraParticipantScopes.FriendlyFilteredPublicUnits)
    {
        var added = false;
        foreach (Match keywordMatch in RulePattern.Matches(
            grantsText,
            @"\{\{([^}]+)\}\}(?!\+)",
            RegexOptions.CultureInvariant))
        {
            var grantedKeyword = keywordMatch.Groups[1].Value.Trim();
            if (string.IsNullOrWhiteSpace(grantedKeyword)
                || string.Equals(grantedKeyword, "S", StringComparison.Ordinal))
            {
                continue;
            }

            auras.Add(new StaticAuraSpec(
                kind,
                RuleTextLayer,
                "WHILE_SOURCE_AND_TARGET_ON_PUBLIC_FIELD",
                targetScope,
                participantScope,
                0,
                segment,
                BehaviorImplementationStatuses.Unimplemented,
                "Static keyword aura parsed for B2 routing; execution remains gated until engine support reads BehaviorSpec.StaticAuras.",
                targetFilter,
                GrantedKeyword: grantedKeyword));
            added = true;
        }

        return added;
    }

    private static bool TryAddSourceObjectLevelKeywordAuras(List<StaticAuraSpec> auras, string segment)
    {
        var levelSourceKeywordMatch = RulePattern.Match(
            segment,
            @"\{\{等级(?<experience>\d+)>\}\}\s*我获得(?<grants>[^。]+)",
            RegexOptions.CultureInvariant);
        if (!levelSourceKeywordMatch.Success
            || !int.TryParse(levelSourceKeywordMatch.Groups["experience"].Value, out var requiredExperience))
        {
            return false;
        }

        var added = false;
        foreach (Match keywordMatch in RulePattern.Matches(
            levelSourceKeywordMatch.Groups["grants"].Value,
            @"\{\{([^}]+)\}\}(?!\+)",
            RegexOptions.CultureInvariant))
        {
            var grantedKeyword = keywordMatch.Groups[1].Value.Trim();
            if (string.IsNullOrWhiteSpace(grantedKeyword)
                || string.Equals(grantedKeyword, "S", StringComparison.Ordinal))
            {
                continue;
            }

            auras.Add(new StaticAuraSpec(
                StaticAuraKinds.SourceObjectLevelKeyword,
                RuleTextLayer,
                "WHILE_SOURCE_ON_PUBLIC_FIELD",
                StaticAuraTargetScopes.SourceObject,
                StaticAuraParticipantScopes.SourceObject,
                0,
                segment,
                BehaviorImplementationStatuses.Unimplemented,
                "Static keyword aura parsed for B2 routing; execution is available when source-object keyword checks read BehaviorSpec.StaticAuras.",
                GrantedKeyword: grantedKeyword,
                RequiredPlayerExperience: requiredExperience));
            added = true;
        }

        return added;
    }

    private static bool TryAddSameBattlefieldOtherFriendlyUnitsKeywordAuras(
        List<StaticAuraSpec> auras,
        string segment,
        string grantsText,
        string duration)
    {
        var added = false;
        foreach (Match keywordMatch in RulePattern.Matches(
            grantsText,
            @"\{\{([^}]+)\}\}(?!\+)",
            RegexOptions.CultureInvariant))
        {
            var grantedKeyword = keywordMatch.Groups[1].Value.Trim();
            if (string.IsNullOrWhiteSpace(grantedKeyword)
                || string.Equals(grantedKeyword, "S", StringComparison.Ordinal))
            {
                continue;
            }

            auras.Add(new StaticAuraSpec(
                StaticAuraKinds.SameBattlefieldOtherFriendlyUnitsKeyword,
                RuleTextLayer,
                duration,
                StaticAuraTargetScopes.SameBattlefieldOtherFriendlyUnits,
                StaticAuraParticipantScopes.SameBattlefieldOtherFriendlyPublicUnits,
                0,
                segment,
                BehaviorImplementationStatuses.Unimplemented,
                "Static keyword aura parsed for B2 routing; execution remains gated until engine support reads BehaviorSpec.StaticAuras.",
                GrantedKeyword: grantedKeyword));
            added = true;
        }

        return added;
    }
}

public static class EffectPhraseParser
{
    public static IReadOnlyList<EffectPhraseSpec> Parse(string text)
    {
        return ParseTemplateIds(text)
            .Select(templateId => BuildEffectPhrase(text, templateId))
            .ToArray();
    }

    public static IReadOnlyList<string> ParseTemplateIds(string text)
    {
        var templateIds = new List<string>();
        AddIf(templateIds, text, BehaviorTemplateIds.Draw, "抽");
        AddIf(templateIds, text, BehaviorTemplateIds.Damage, "伤害");
        AddIf(templateIds, text, BehaviorTemplateIds.Destroy, "摧毁");
        AddMoveIf(templateIds, text);
        AddIf(templateIds, text, BehaviorTemplateIds.Recall, "返回", "召回");
        AddIf(templateIds, text, BehaviorTemplateIds.Recycle, "回收");
        AddIf(templateIds, text, BehaviorTemplateIds.Banish, "放逐");
        AddIf(templateIds, text, BehaviorTemplateIds.Stun, "眩晕");
        AddTempMightIf(templateIds, text);
        AddIf(templateIds, text, BehaviorTemplateIds.Boon, "增益");
        AddIf(templateIds, text, BehaviorTemplateIds.GainExperience, "经验");
        AddIf(templateIds, text, BehaviorTemplateIds.Assemble, "装配", "百炼");
        AddIf(templateIds, text, BehaviorTemplateIds.Echo, "回响");
        AddIf(templateIds, text, BehaviorTemplateIds.Ambush, "伏击");
        AddIf(templateIds, text, BehaviorTemplateIds.Control, "控制权");
        return templateIds.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
    }

    private static void AddIf(
        List<string> templateIds,
        string text,
        string templateId,
        params string[] needles)
    {
        if (needles.Any(needle => (text ?? string.Empty).Contains(needle, StringComparison.Ordinal)))
        {
            templateIds.Add(templateId);
        }
    }

    private static void AddTempMightIf(List<string> templateIds, string text)
    {
        foreach (var segment in TargetParser.SplitRulesText(text ?? string.Empty))
        {
            var hasPowerMarker = segment.Contains("{{S}}+", StringComparison.Ordinal)
                || segment.Contains("{{S}}-", StringComparison.Ordinal)
                || segment.Contains("战力", StringComparison.Ordinal);
            if (!hasPowerMarker)
            {
                continue;
            }

            if (segment.Contains("增益", StringComparison.Ordinal)
                && !segment.Contains("战力", StringComparison.Ordinal))
            {
                continue;
            }

            templateIds.Add(BehaviorTemplateIds.TempMight);
            return;
        }
    }

    private static void AddMoveIf(List<string> templateIds, string text)
    {
        foreach (var segment in TargetParser.SplitRulesText(text ?? string.Empty))
        {
            if (!segment.Contains("移动", StringComparison.Ordinal))
            {
                continue;
            }

            var positiveMovementText = segment
                .Replace("不算作移动", string.Empty, StringComparison.Ordinal)
                .Replace("不被视为移动", string.Empty, StringComparison.Ordinal);
            if (positiveMovementText.Contains("移动", StringComparison.Ordinal))
            {
                templateIds.Add(BehaviorTemplateIds.Move);
                return;
            }
        }
    }

    private static string FirstPhraseForTemplate(string text, string templateId)
    {
        if (string.Equals(templateId, BehaviorTemplateIds.GainExperience, StringComparison.Ordinal))
        {
            return TargetParser.SplitRulesText(text)
                .FirstOrDefault(segment => IsGainExperiencePhrase(segment))
                ?? string.Empty;
        }

        string[] needles = templateId switch
        {
            BehaviorTemplateIds.Draw => ["抽"],
            BehaviorTemplateIds.Damage => ["伤害"],
            BehaviorTemplateIds.Destroy => ["摧毁"],
            BehaviorTemplateIds.Move => ["移动"],
            BehaviorTemplateIds.Recall => ["返回", "召回"],
            BehaviorTemplateIds.Recycle => ["回收"],
            BehaviorTemplateIds.Banish => ["放逐"],
            BehaviorTemplateIds.Stun => ["眩晕"],
            BehaviorTemplateIds.TempMight => ["{{S}}+", "{{S}}-", "战力"],
            BehaviorTemplateIds.Boon => ["增益"],
            BehaviorTemplateIds.GainExperience => ["经验"],
            BehaviorTemplateIds.Assemble => ["装配", "百炼"],
            BehaviorTemplateIds.Echo => ["回响"],
            BehaviorTemplateIds.Ambush => ["伏击"],
            BehaviorTemplateIds.Control => ["控制权"],
            _ => [templateId]
        };

        return TargetParser.SplitRulesText(text)
            .FirstOrDefault(segment => needles.Any(needle => segment.Contains(needle, StringComparison.Ordinal)))
            ?? string.Empty;
    }

    private static bool IsGainExperiencePhrase(string phrase)
    {
        return RulePattern.IsMatch(
                phrase,
                @"获得[0-9一两二三四五六七八九十]+经验",
                RegexOptions.CultureInvariant)
            && !phrase.Contains("{{狩猎}}", StringComparison.Ordinal)
            && !phrase.Contains("征服或据守", StringComparison.Ordinal);
    }

    private static EffectPhraseSpec BuildEffectPhrase(string text, string templateId)
    {
        var phrase = FirstPhraseForTemplate(text, templateId);
        var spec = new EffectPhraseSpec(
            templateId,
            phrase,
            BehaviorImplementationStatuses.Unimplemented,
            "Template parser candidate; execution is skeleton-only until explicitly mapped.");

        return templateId switch
        {
            BehaviorTemplateIds.Move => spec with
            {
                TargetScope = ResolveMoveTargetScope(phrase),
                MovesTarget = phrase.Contains("移动", StringComparison.Ordinal),
                MoveCount = ParseMoveCount(phrase),
                MoveDestination = ResolveMoveDestination(phrase)
            },
            BehaviorTemplateIds.Damage => spec with
            {
                TargetScope = ResolveUnitTargetScope(phrase),
                DamageAmount = ParseDamageAmount(phrase),
                ConditionKind = BehaviorEffectConditionKinds.None
            },
            BehaviorTemplateIds.Destroy => spec with
            {
                TargetScope = ResolveUnitTargetScope(phrase),
                DestroysTarget = phrase.Contains("摧毁", StringComparison.Ordinal)
            },
            BehaviorTemplateIds.Banish => spec with
            {
                TargetScope = ResolveUnitTargetScope(phrase),
                BanishesTarget = phrase.Contains("放逐", StringComparison.Ordinal),
                PlayDestinationZone = ResolvePlayDestinationZone(phrase),
                IgnoreCosts = phrase.Contains("无视费用", StringComparison.Ordinal)
            },
            BehaviorTemplateIds.Recall => spec with
            {
                TargetScope = ResolveUnitTargetScope(phrase),
                ReturnsTargetToHand = phrase.Contains("返回", StringComparison.Ordinal)
                    && phrase.Contains("手牌", StringComparison.Ordinal),
                ReturnDestinationZone = ResolveReturnDestinationZone(phrase)
            },
            BehaviorTemplateIds.Recycle => spec with
            {
                TargetScope = ResolveRecycleTargetScope(phrase),
                RecyclesTarget = phrase.Contains("回收", StringComparison.Ordinal),
                RecycleSourceZone = ResolveRecycleSourceZone(phrase),
                RecycleDestinationZone = ResolveRecycleDestinationZone(phrase),
                TargetForbiddenTag = ResolveTargetForbiddenTag(phrase)
            },
            BehaviorTemplateIds.Boon => spec with
            {
                TargetScope = ResolveUnitTargetScope(phrase),
                GrantsBoon = phrase.Contains("给予", StringComparison.Ordinal)
                    && phrase.Contains("增益", StringComparison.Ordinal),
                BoonPowerBonusAmount = ParsePowerModifierAmount(phrase) ?? ParsePowerModifierAmount(text)
            },
            BehaviorTemplateIds.Draw => spec with
            {
                DrawCount = ParseDrawCount(phrase),
                ConditionKind = phrase.Contains("从手牌中打出此牌", StringComparison.Ordinal)
                    ? BehaviorEffectConditionKinds.PlayedFromHand
                    : null
            },
            BehaviorTemplateIds.GainExperience => spec with
            {
                ExperienceCount = ParseExperienceCount(phrase),
                ExperienceCountFormula = ResolveExperienceCountFormula(phrase),
                ExperienceCountMultiplier = ParseExperienceCountMultiplier(phrase)
            },
            BehaviorTemplateIds.Control => spec with
            {
                TargetScope = ResolveControlTargetScope(phrase),
                GainsControl = phrase.Contains("获得", StringComparison.Ordinal)
                    && phrase.Contains("控制权", StringComparison.Ordinal),
                ControlDestinationZone = ResolveControlDestinationZone(text, phrase),
                ReadiesTarget = phrase.Contains("活跃状态", StringComparison.Ordinal)
                    || text.Contains("活跃状态", StringComparison.Ordinal),
                ExhaustsControlledTarget = phrase.Contains("休眠状态", StringComparison.Ordinal)
                    || text.Contains("休眠状态", StringComparison.Ordinal),
                ControlDuration = ResolveControlDuration(text),
                ControlReturnDestinationZone = ResolveControlReturnDestinationZone(text),
                ControlReturnCountsAsMove = ResolveControlReturnCountsAsMove(text)
            },
            BehaviorTemplateIds.Stun => spec with
            {
                TargetScope = ResolveUnitTargetScope(phrase),
                StatusEffectId = phrase.Contains("眩晕", StringComparison.Ordinal)
                    ? "STUNNED"
                    : null
            },
            BehaviorTemplateIds.TempMight => spec with
            {
                TargetScope = ResolveUnitTargetScope(phrase) ?? ResolveUnitTargetScope(text),
                PowerModifierAmount = ParsePowerModifierAmount(phrase),
                ConditionKind = ResolvePowerModifierConditionKind(phrase)
            },
            _ => spec
        };
    }

    private static int? ParseExperienceCount(string phrase)
    {
        if (phrase.Contains("每有", StringComparison.Ordinal)
            || phrase.Contains("每当", StringComparison.Ordinal))
        {
            return null;
        }

        var match = RulePattern.Match(
            phrase ?? string.Empty,
            @"获得(?<count>[一二两三四五六七八九十\d]+)经验",
            RegexOptions.CultureInvariant);
        if (!match.Success)
        {
            return null;
        }

        return ParseSmallChineseNumber(match.Groups["count"].Value);
    }

    private static string? ResolveExperienceCountFormula(string phrase)
    {
        return phrase.Contains("场上每有一名友方单位", StringComparison.Ordinal)
            ? BehaviorEffectFormulaKinds.FriendlyFieldUnitCount
            : null;
    }

    private static int? ParseExperienceCountMultiplier(string phrase)
    {
        if (ResolveExperienceCountFormula(phrase) is null)
        {
            return null;
        }

        var match = RulePattern.Match(
            phrase ?? string.Empty,
            @"获得(?<count>[一二两三四五六七八九十\d]+)经验",
            RegexOptions.CultureInvariant);
        if (!match.Success)
        {
            return null;
        }

        return ParseSmallChineseNumber(match.Groups["count"].Value);
    }

    private static string? ResolveControlTargetScope(string phrase)
    {
        if (string.IsNullOrWhiteSpace(phrase)
            || !phrase.Contains("单位", StringComparison.Ordinal))
        {
            return null;
        }

        if (phrase.Contains("敌方", StringComparison.Ordinal)
            && phrase.Contains("战场", StringComparison.Ordinal))
        {
            return "ENEMY_BATTLEFIELD_UNIT";
        }

        return ResolveUnitTargetScope(phrase);
    }

    private static string? ResolveControlDestinationZone(string text, string phrase)
    {
        if (phrase.Contains("召回", StringComparison.Ordinal)
            || phrase.Contains("基地", StringComparison.Ordinal))
        {
            return "BASE";
        }

        if (phrase.Contains("战场", StringComparison.Ordinal))
        {
            return "BATTLEFIELD";
        }

        if (text.Contains("获得战场上一名", StringComparison.Ordinal)
            || text.Contains("获得战场上的", StringComparison.Ordinal))
        {
            return "BATTLEFIELD";
        }

        return null;
    }

    private static string? ResolveControlDuration(string text)
    {
        return text.Contains("回合结束时", StringComparison.Ordinal)
            && (text.Contains("失去", StringComparison.Ordinal)
                || text.Contains("取回", StringComparison.Ordinal))
            ? "UNTIL_END_OF_TURN"
            : null;
    }

    private static string? ResolveControlReturnDestinationZone(string text)
    {
        return text.Contains("回合结束时", StringComparison.Ordinal)
            && (text.Contains("召回", StringComparison.Ordinal)
                || text.Contains("送回基地", StringComparison.Ordinal))
            ? "BASE"
            : null;
    }

    private static bool? ResolveControlReturnCountsAsMove(string text)
    {
        if (text.Contains("不算作移动", StringComparison.Ordinal)
            || text.Contains("不被视为移动", StringComparison.Ordinal))
        {
            return false;
        }

        return null;
    }

    private static int? ParseDamageAmount(string phrase)
    {
        var match = RulePattern.Match(
            phrase ?? string.Empty,
            @"造成(?<amount>[一二两三四五六七八九十\d]+)点伤害",
            RegexOptions.CultureInvariant);
        if (!match.Success)
        {
            return null;
        }

        return ParseSmallChineseNumber(match.Groups["amount"].Value);
    }

    private static int? ParseDrawCount(string phrase)
    {
        var match = RulePattern.Match(
            phrase ?? string.Empty,
            @"抽(?<count>[一二两三四五六七八九十\d]+)张牌",
            RegexOptions.CultureInvariant);
        if (!match.Success)
        {
            return null;
        }

        return ParseSmallChineseNumber(match.Groups["count"].Value);
    }

    private static int? ParsePowerModifierAmount(string phrase)
    {
        var match = RulePattern.Match(
            phrase ?? string.Empty,
            @"\{\{S\}\}(?<sign>[+-])(?<amount>\d+)",
            RegexOptions.CultureInvariant);
        if (!match.Success)
        {
            return null;
        }

        var amount = int.Parse(match.Groups["amount"].Value, CultureInfo.InvariantCulture);
        return string.Equals(match.Groups["sign"].Value, "-", StringComparison.Ordinal)
            ? -amount
            : amount;
    }

    private static string? ResolvePowerModifierConditionKind(string phrase)
    {
        if (phrase.Contains("进攻方", StringComparison.Ordinal))
        {
            return "TARGET_IS_ATTACKING";
        }

        if (phrase.Contains("防守方", StringComparison.Ordinal))
        {
            return "TARGET_IS_DEFENDING";
        }

        return null;
    }

    private static string? ResolveReturnDestinationZone(string phrase)
    {
        return phrase.Contains("手牌", StringComparison.Ordinal)
            ? "HAND"
            : null;
    }

    private static string? ResolveRecycleSourceZone(string phrase)
    {
        return phrase.Contains("手牌", StringComparison.Ordinal)
            ? TriggerZones.Hand
            : null;
    }

    private static string? ResolveRecycleDestinationZone(string phrase)
    {
        return phrase.Contains("回收", StringComparison.Ordinal)
            ? TriggerZones.MainDeck
            : null;
    }

    private static int? ParseMoveCount(string phrase)
    {
        var match = RulePattern.Match(
            phrase ?? string.Empty,
            @"(?<count>[一二两三四五六七八九十\d]+)名",
            RegexOptions.CultureInvariant);
        if (!match.Success)
        {
            return null;
        }

        return ParseSmallChineseNumber(match.Groups["count"].Value);
    }

    private static string? ResolveMoveDestination(string phrase)
    {
        return phrase.Contains("所属的基地", StringComparison.Ordinal)
            || phrase.Contains("移动到基地", StringComparison.Ordinal)
            || phrase.Contains("移动至基地", StringComparison.Ordinal)
                ? TriggerMoveDestinations.OwnerBase
                : null;
    }

    private static string? ResolveMoveTargetScope(string phrase)
    {
        if (!phrase.Contains("单位", StringComparison.Ordinal))
        {
            return null;
        }

        var referencesBattlefield = phrase.Contains("战场", StringComparison.Ordinal);
        if (phrase.Contains("友方单位", StringComparison.Ordinal)
            && referencesBattlefield)
        {
            return "FRIENDLY_BATTLEFIELD_UNIT";
        }

        if (phrase.Contains("敌方单位", StringComparison.Ordinal)
            && referencesBattlefield)
        {
            return "ENEMY_BATTLEFIELD_UNIT";
        }

        if (referencesBattlefield)
        {
            return "BATTLEFIELD_UNIT";
        }

        if (phrase.Contains("友方单位", StringComparison.Ordinal))
        {
            return "FRIENDLY_UNIT";
        }

        if (phrase.Contains("敌方单位", StringComparison.Ordinal))
        {
            return "ENEMY_UNIT";
        }

        return "ANY_UNIT";
    }

    private static string? ResolveRecycleTargetScope(string phrase)
    {
        if (phrase.Contains("对手", StringComparison.Ordinal)
            && phrase.Contains("手牌", StringComparison.Ordinal))
        {
            return "OPPONENT_HAND_CARD";
        }

        if (phrase.Contains("手牌", StringComparison.Ordinal))
        {
            return "ANY_HAND_CARD";
        }

        return ResolveUnitTargetScope(phrase);
    }

    private static string? ResolveTargetForbiddenTag(string phrase)
    {
        return phrase.Contains("非单位", StringComparison.Ordinal)
            ? "CARD_TYPE:UNIT"
            : null;
    }

    private static string? ResolvePlayDestinationZone(string phrase)
    {
        if (phrase.Contains("基地", StringComparison.Ordinal))
        {
            return "BASE";
        }

        if (phrase.Contains("战场", StringComparison.Ordinal))
        {
            return "BATTLEFIELD";
        }

        return null;
    }

    private static string? ResolveUnitTargetScope(string phrase)
    {
        if (string.IsNullOrWhiteSpace(phrase)
            || !phrase.Contains("单位", StringComparison.Ordinal))
        {
            return null;
        }

        if (phrase.Contains("友方战场单位", StringComparison.Ordinal))
        {
            return "FRIENDLY_BATTLEFIELD_UNIT";
        }

        if (phrase.Contains("友方单位", StringComparison.Ordinal))
        {
            return "FRIENDLY_UNIT";
        }

        if (phrase.Contains("敌方战场单位", StringComparison.Ordinal))
        {
            return "ENEMY_BATTLEFIELD_UNIT";
        }

        if (phrase.Contains("敌方单位", StringComparison.Ordinal))
        {
            return "ENEMY_UNIT";
        }

        if (phrase.Contains("战场单位", StringComparison.Ordinal)
            || phrase.Contains("战场上的", StringComparison.Ordinal)
            || phrase.Contains("战场上", StringComparison.Ordinal))
        {
            return "BATTLEFIELD_UNIT";
        }

        if (phrase.Contains("进攻单位", StringComparison.Ordinal)
            || phrase.Contains("攻击单位", StringComparison.Ordinal))
        {
            return "ATTACKING_UNIT";
        }

        return "ANY_UNIT";
    }

    private static int? ParseSmallChineseNumber(string raw)
    {
        if (int.TryParse(raw, out var value))
        {
            return value;
        }

        return raw switch
        {
            "一" => 1,
            "两" => 2,
            "二" => 2,
            "三" => 3,
            "四" => 4,
            "五" => 5,
            "六" => 6,
            "七" => 7,
            "八" => 8,
            "九" => 9,
            "十" => 10,
            _ => null
        };
    }
}

// The parser cycles through hundreds of fixed patterns per card. Keep these literals
// here rather than evicting them from the process-wide Regex cache on every card.
// Neither card text nor player input is ever a pattern.
file static class RulePattern
{
    private static readonly ConcurrentDictionary<(string Pattern, RegexOptions Options), Regex> Patterns = new();

    private static Regex Get(string pattern, RegexOptions options) =>
        Patterns.GetOrAdd((pattern, options), static key => new Regex(key.Pattern, key.Options));

    public static Match Match(string input, string pattern, RegexOptions options) => Get(pattern, options).Match(input);
    public static MatchCollection Matches(string input, string pattern, RegexOptions options) => Get(pattern, options).Matches(input);
    public static bool IsMatch(string input, string pattern, RegexOptions options) => Get(pattern, options).IsMatch(input);
}
