using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using static Page;

sealed partial class Walk
{
    private async Task Draft(Page[] pair, string room)
    {
        var switchAt = rng.Next(2, 12);
        for (int i = 1; ; i++)
        {
            var order = Order(pair);
            foreach (var page in order)
            {
                var snapshot = await page.Read(room);
                if (snapshot.Draft is not { } draft)
                {
                    Check(page == order[0] && snapshot.SealedPool is not null, "unexpected end of draft");
                    return;
                }
                Check(draft.PickNumber == i && !draft.Confirmed && draft.Picked.Count == i - 1, "wrong draft step");
                int index = rng.Next(draft.Cards.Count);
                Log($"pick {i} index {index}");
                await Act(page, room, new
                {
                    cmdType = "DRAFT_PICK", draft.PickNumber, draft.Cards[index].CopyId,
                    promptId = page.PromptId, snapshotTick = snapshot.Tick
                });
                if (i == switchAt && page == order[0]) await SwitchDevice(page, room);
            }
        }
    }

    // Assemble a legal deck from this seat's visible cards, including the final draft trait limit.
    private async Task<object> Build(SealedPoolDto pool, int bestOf)
    {
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync(ct);
        var counts = pool.Pool.ToDictionary(c => c.CardNo, c => c.Count);
        var owned = catalog.Cards.Where(c => counts.ContainsKey(c.CardNo)).ToArray();
        string[] colors = ["red", "green", "blue", "orange", "purple", "yellow"];
        for (var mask = 1; mask < 64; mask++)
        {
            if (int.PopCount(mask) != (pool.TraitLimit ?? 3)) continue;
            var allowed = colors.Where((_, i) => (mask & (1 << i)) != 0).ToHashSet();
            bool Fits(OfficialCard card) => card.CardColorList.Select(RuneTrait.Normalize)
                .All(color => color is "colorless" or "neutral" || allowed.Contains(color));
            var cards = owned.Where(Fits).ToArray();
            foreach (var legend in cards.Where(c => c.CardCategoryName == "传奇").Cast<OfficialCard?>().Prepend(null))
            {
                var main = cards.Where(c => c.CardCategoryName is "单位" or "英雄单位" or "法术" or "专属法术" or "装备"
                        || c.CardCategoryName.StartsWith("专属", StringComparison.Ordinal) && c.Hero == legend?.Hero)
                    .SelectMany(c => Enumerable.Repeat(c.CardNo, counts[c.CardNo])).Take(25).ToArray();
                if (main.Length < 25) continue;
                var rune = catalog.Cards.First(c => SealedDeckRules.IsBasicRune(c) && Fits(c));
                return new
                {
                    cmdType = "SUBMIT_DECK", legendCardNo = legend?.CardNo, championCardNo = (string?)null,
                    mainDeck = main, runeDeck = Enumerable.Repeat(rune.CardNo, 12).ToArray(),
                    battlefields = Enumerable.Repeat(SealedDeckRules.BlankBattlefieldCardNo, bestOf == 1 ? 3 : 1).ToArray()
                };
            }
        }
        throw new InvalidOperationException("No legal color set for this pool");
    }
}
