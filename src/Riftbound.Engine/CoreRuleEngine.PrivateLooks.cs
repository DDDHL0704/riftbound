using Riftbound.Contracts;

namespace Riftbound.Engine;

// A card that its owner finds while looking at their own deck in private may let them banish it (Nocturne, OGN·194). Nobody
// else may notice that such a card is there. So while the question is open the match stands where it does when the card is
// kept, as after any other look, and only the player who looked is shown the question. Keeping the card then changes nothing.
public sealed partial class CoreRuleEngine
{
    private const string KeepObservedCard = "KEEP";

    // What the accepted commands so far have made public of a command that is still being decided. Kept is every event up to
    // the position beside the latest private look; the first ResourcesBefore steps are among them.
    private sealed record PublishedRuleChoice(IReadOnlyList<RuleChoiceResourceStep> Resources,
        IReadOnlyList<GameEvent>? Kept = null, int ResourcesBefore = 0);

    // Where the command leads once everything found is kept. Without a result it stops there at a choice that all may know of.
    private sealed record KeptLook(MatchState State, ResolutionResult? Result, RuleChoiceContinuation? Stop, int ResourcesBefore);

    // A look because of "before you reveal" is known to everyone, and so is what it stops for.
    private static bool IsPrivateLook(RuleChoiceRequest request)
        => request is { Kind: "DECK_OBSERVATION_BANISH", Preview.DeckObservationView: { Public: false, BeforeReveal: null } };

    internal static string? PrivateLooker(MatchState state)
        => state.PendingRuleChoice?.Request is { } request && IsPrivateLook(request) ? request.PlayerId : null;

    internal static MatchState WithoutPrivateLook(MatchState state)
        => PrivateLooker(state) is null ? state : state with { PendingRuleChoice = state.PendingRuleChoice!.IfKept };

    private static RuleChoiceAnswer AnswerTo(RuleChoiceRequest request, string option)
        => new(RuleChoiceHash(request), option, IsPrivateLook(request));

    private static int StepsBeforePrivateLook(IReadOnlyList<RuleChoiceAnswer> answers)
    {
        for (var index = 0; index < answers.Count; index++)
            if (answers[index].PrivateLook) return index;
        return answers.Count;
    }

    private static KeptLook? KeepPrivateLook(RuleChoiceContinuation asked)
    {
        int? before = null;
        while (true)
        {
            if (ReplayRuleChoice(asked) is not { } run) return null;
            var resources = GetCompletedRuleChoiceResources(run.Frame);
            before ??= resources.Count;
            if (run.Request is not { } request) return new(run.Result!.State, run.Result, null, before.Value);
            if (!IsPrivateLook(request))
                return new(PausedForRuleChoice(asked.Origin, resources), null, asked with { Request = request, IfKept = null }, before.Value);
            asked = asked with { Answers = [.. asked.Answers, AnswerTo(request, KeepObservedCard)] };
        }
    }

    // Everyone has seen this position already, so there is no event and no step. At most the next such card is asked about.
    private static ResolutionResult KeepLookedAtCard(MatchState state, RuleChoiceContinuation pending, IReadOnlyList<RuleChoiceAnswer> answers)
    {
        var asked = pending with { Answers = answers };
        var next = ReplayRuleChoice(asked) is { Request: { } request } && IsPrivateLook(request)
            ? state with { PendingRuleChoice = asked with { Request = request } } : WithoutPrivateLook(state);
        return new(true, null, next, [], ResolutionResult.BuildSnapshots(next), BuildCorePrompts(next));
    }

    // A saved match can come from a version that stopped everyone where the command began.
    internal static MatchState? ResumeBeside(MatchState saved, RuleChoiceContinuation choice)
        => !IsPrivateLook(choice.Request) ? saved with { PendingRuleChoice = choice }
            : KeepPrivateLook(choice) is { } kept ? kept.State with { Tick = saved.Tick, CurrentGameStats = saved.CurrentGameStats,
                PendingRuleChoice = choice with { IfKept = kept.Stop } } : null;

    private static IReadOnlyList<GameEvent> UnpublishedRuleChoiceEvents(IReadOnlyList<GameEvent> events, PublishedRuleChoice published)
    {
        if (published.Kept is not { } kept) return UncommittedRuleChoiceEvents(events, published.Resources);
        var remaining = events.Select(item => (Event: item, Hash: MatchStateHasher.HashValue(item))).ToList();
        var cursor = 0;
        foreach (var seen in kept.Select(item => MatchStateHasher.HashValue(item)))
        {
            // The window opened for the kept card can be missing here: banishing it leads to another one.
            var index = remaining.FindIndex(cursor, item => item.Hash == seen);
            if (index < 0) continue;
            remaining.RemoveAt(index); cursor = index;
        }
        return UncommittedRuleChoiceEvents(remaining.Select(item => item.Event).ToArray(),
            published.Resources.Skip(published.ResourcesBefore).ToArray());
    }
}
