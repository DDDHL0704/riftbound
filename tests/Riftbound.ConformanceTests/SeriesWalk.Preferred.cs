using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

// Assign scarce slots first. A seed always owns the same pair, independent of shard and completion order.
public sealed class ConstructedTargets
{
    private const OfficialDeckFormat Format = OfficialDeckFormat.ChinaStandard20260724;
    private readonly OfficialCard[] legal, requested, roles;
    private readonly HashSet<string>[] assigned;
    private readonly OfficialCardCatalog catalog;
    internal IReadOnlySet<string> Targets { get; }
    private static bool Exclusive(OfficialCard c) => c.CardCategoryNameList.Any(t => t.StartsWith("专属", StringComparison.Ordinal));
    private static bool Fits(OfficialCard legend, OfficialCard card) =>
        (!Exclusive(card) || card.Hero == legend.Hero) &&
        card.CardColorList.All(t => RuneTrait.IsNeutral(t) || legend.CardColorList.Contains(t));

    public ConstructedTargets(OfficialCardCatalog catalog, IReadOnlySet<string> targets)
    {
        this.catalog = catalog;
        Targets = targets;
        legal = catalog.Cards.Where(c => ChinaStandardBanList.IsAllowed(c, Format)
            && !OfficialRuleDomainBehaviorCatalog.IsTokenCard(c)).ToArray();
        var byNo = legal.ToDictionary(c => c.CardNo);
        var wanted = targets.Order(StringComparer.Ordinal).Select(n => byNo.TryGetValue(n, out var c) ? c
            : throw new ArgumentException($"Unknown or illegal card: {n}")).ToArray();
        requested = wanted.Where(c => c.CardCategoryName is not ("传奇" or "符文" or "战场")).ToArray();
        var candidates = legal.Where(c => c.CardCategoryName == "传奇" && c.CardColorList.Count == 2 && c.Hero.Length > 0)
            .OrderBy(c => c.CardNo, StringComparer.Ordinal).ToArray();
        var selected = wanted.Where(c => c.CardCategoryName == "传奇").ToList();
        // CN 103.2.b, 103.3.d. Include each required hero before choosing colors for ordinary cards.
        foreach (var card in wanted.Where(c => c.CardCategoryName != "传奇").OrderByDescending(Exclusive))
            if (!selected.Any(l => Fits(l, card)))
                selected.Add(candidates.Where(l => Fits(l, card)).MaxBy(l => requested.Count(c => Fits(l, c)))
                    ?? throw new ArgumentException($"No compatible legend for {card.CardNo}"));
        var slots = selected.Select(_ => new HashSet<string>()).ToList();
        foreach (var c in requested.OrderByDescending(Exclusive))
        {
            var seat = Enumerable.Range(0, selected.Count).Where(i => Fits(selected[i], c)).MinBy(i => slots[i].Count);
            if (slots[seat].Count >= (Exclusive(c) ? 3 : 39))
            {
                selected.Add(selected[seat]);
                seat = slots.Count;
                slots.Add([]);
            }
            slots[seat].Add(c.CardNo);
        }
        roles = selected.ToArray();
        assigned = slots.ToArray();
    }

    public (int Games, int Included) Coverage(int first)
    {
        var games = (roles.Length + 1) / 2;
        HashSet<string> included = [];
        for (int i = 0; i < games; i++)
        for (int seat = 0; seat < 2; seat++)
        {
            var deck = Deck(first + i, seat);
            included.Add(deck.LegendCardNo);
            included.UnionWith(deck.MainDeck);
            included.UnionWith(deck.RuneDeck);
            included.UnionWith(deck.Battlefields);
        }
        return (games, included.Count(Targets.Contains));
    }

    public OfficialDecklist Deck(int seed, int seat)
    {
        var index = (int)((2L * (uint)seed + seat) % roles.Length);
        var legend = roles[index];
        var random = new Random(unchecked(seed * 2 + seat));
        var pool = legal.Where(c => Fits(legend, c)).OrderBy(_ => random.Next()).ToArray();
        var champion = pool.Where(c => c.CardCategoryName == "英雄单位" && c.Hero == legend.Hero)
            .OrderBy(c => Targets.Contains(c.CardNo)).First();
        var main = new List<string>();
        var copies = new Dictionary<string, int>();
        int exclusive = 0;
        void Add(OfficialCard c)
        {
            if (main.Count >= 40 || Exclusive(c) && exclusive == 3) return;
            var name = OfficialCardSourceIdentityGroups.DisplayName(c);
            var limit = c.CardGroupLimit == 1 || c.CardEffect.Contains("{{唯我}}") ? 1 : 3;
            if (copies.GetValueOrDefault(name) >= limit) return;
            if (Exclusive(c)) exclusive++;
            copies[name] = copies.GetValueOrDefault(name) + 1;
            main.Add(c.CardNo);
        }
        Add(champion);
        var choices = requested.Where(c => Fits(legend, c)).OrderBy(_ => random.Next()).ToArray();
        // CN 103.3.b–d. Cover assigned names, then fill the scarce signature slots before ordinary duplicates.
        foreach (var c in choices.Where(c => assigned[index].Contains(c.CardNo))) Add(c);
        for (int i = 0; i < 2; i++)
        foreach (var c in choices.Where(Exclusive)) Add(c);
        for (int i = 0; i < 3; i++)
        foreach (var c in choices)
            if (main.Count < 29 && (i != 0 || !assigned[index].Contains(c.CardNo))) Add(c);
        var cheap = pool.Where(c => c.CardCategoryName == "单位" && c.Energy <= 3 && (c.ReturnEnergy ?? 0) == 0);
        foreach (var c in cheap)
            for (int i = 0; i < 3 && main.Count < 40; i++) Add(c);
        var runes = legend.CardColorList.Select(color => pool.First(c => SealedDeckRules.IsBasicRune(c)
            && c.CardColorList.Contains(color)).CardNo).ToArray();
        var fields = pool.Where(c => c.CardCategoryName == "战场").OrderByDescending(c => Targets.Contains(c.CardNo))
            .DistinctBy(c => c.CardName).Take(3).Select(c => c.CardNo).ToArray();
        var deck = new OfficialDecklist(legend.CardNo, champion.CardNo, main,
            Enumerable.Range(0, 12).Select(i => runes[i % runes.Length]).ToArray(), fields);
        var result = OfficialDeckValidator.Validate(deck, catalog, Format);
        if (!result.IsValid) throw new InvalidOperationException(string.Join(" ", result.Errors));
        return deck;
    }
}

public sealed class ConstructedTargetsTests
{
    [Fact]
    public async Task TwoLegendsCoverFiveSignaturesAndDualTypeInOnePair()
    {
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        string[] ids = ["OGS·019/024", "UNL-192/219", "OGS·020/024",
            "SFD·191/221", "SFD·190/221", "SFD·192/221", "VEN·058"];
        var plan = new ConstructedTargets(catalog, ids.ToHashSet());
        Assert.Equal((1, ids.Length), plan.Coverage(42));
        var replay = new ConstructedTargets(catalog, ids.Reverse().ToHashSet());
        for (int seat = 0; seat < 2; seat++)
            Assert.Equal(plan.Deck(42, seat).MainDeck.ToArray(), replay.Deck(42, seat).MainDeck.ToArray());
    }
}

public sealed partial class SeriesWalk
{
    private ConstructedTargets? targetPlan;

    public Task PlayPreferred(ConstructedTargets plan, Action<int, MatchState, string, GameCommand, ResolutionResult> onStep)
    {
        targetPlan = plan;
        return PlayStandard(false, onStep);
    }

    // Try each preferred skill once per turn so repeatable free actions cannot stall a walk.
    private readonly HashSet<(int Turn, string Source, string Ability)> usedPreferred = [];

    private async Task<GameCommand?> PreferredAction(MatchState state, ActionPromptDto prompt)
    {
        var engine = new CoreRuleEngine();
        foreach (var candidate in (prompt.Candidates ?? []).Where(c => c.Enabled && c.Action is
            CommandTypes.PlayCard or CommandTypes.ActivateAbility or CommandTypes.LegendAct or CommandTypes.AssembleEquipment)
            .OrderByDescending(c => c.Action == CommandTypes.PlayCard))
        {
            var rows = Rows(candidate).Where(r => r.GetValueOrDefault("composable") is true
                && r.GetValueOrDefault("sourceObjectId") is string id
                && targetPlan!.Targets.Contains(state.CardObjects[id].CardNo!))
                .Select(r => JsonSerializer.SerializeToElement(r, JsonSerializerOptions.Web)).ToArray();
            foreach (var row in rows)
            {
                var key = (state.TurnNumber, row.GetProperty("sourceObjectId").ToString(),
                    row.TryGetProperty("abilityId", out var ability) ? ability.ToString() : candidate.Action);
                if (usedPreferred.Contains(key)) continue;
                foreach (var option in PromptCommandAuditTests.RowCommands(candidate.Action, row, rows, state, prompt.PlayerId).Take(8))
                {
                    var choice = Fund(option, row);
                    if (!(await ProbePayment(engine, state, prompt, choice, "walk")).Accepted) continue;
                    if (choice is not PlayCardCommand) usedPreferred.Add(key);
                    return choice;
                }
            }
        }
        return null;
    }
}
