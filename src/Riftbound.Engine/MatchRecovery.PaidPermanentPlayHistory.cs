namespace Riftbound.Engine;

public static partial class MatchRecoveryValidator
{
    private static void ValidatePaidPermanentPlayHistory(MatchState state,
        IReadOnlyList<RecoveredCommand> commands, IReadOnlyList<RecoveredEvent> events, List<string> errors)
    {
        var current = CoreRuleEngine.PaidPermanentPlaySkills(state).ToArray();
        var boundary = CurrentGameAcceptedEventBoundary(state, commands, events);
        var receipts = events.Where(record => record.Sequence > boundary
            && record.Event.Kind is CoreRuleEngine.PaidPermanentPlayCaptured or CoreRuleEngine.PaidPermanentPlayRetired).ToArray();
        if (current.Length == 0 && receipts.Length == 0) return;
        var captured = new Dictionary<string, (string Proof, long Tick)>(StringComparer.Ordinal);
        var pending = new HashSet<string>(StringComparer.Ordinal);
        static bool Hash(string? value) => value is { Length: 64 }
            && value.All(c => c >= '0' && c <= '9' || c >= 'a' && c <= 'f');
        foreach (var record in receipts)
        {
            if (!TryReadObjectString(record.Event.Payload, CoreRuleEngine.PaidPermanentPlaySkillKey, out var key)
                || !Hash(key) || !commands.Any(command => command.Accepted && command.CompletedTick == record.Tick
                    && command.StartedEventSequence < record.Sequence && command.CompletedEventSequence >= record.Sequence))
            {
                errors.Add("paid permanent play skill receipt lacks its original accepted command");
                continue;
            }
            if (record.Event.Kind == CoreRuleEngine.PaidPermanentPlayCaptured)
            {
                if (!TryReadObjectString(record.Event.Payload, CoreRuleEngine.PaidPermanentPlayChoicesKey, out var proof)
                    || !Hash(proof) || !captured.TryAdd(key!, (proof!, record.Tick)) || !pending.Add(key!))
                    errors.Add("paid permanent play skill capture is invalid or duplicated");
            }
            else if (!pending.Remove(key!))
                errors.Add("paid permanent play skill retirement lacks a pending original capture");
        }
        foreach (var item in current)
        {
            var key = MatchStateHasher.HashValue(item.StackItemId);
            var (proof, tick) = captured.GetValueOrDefault(key);
            // CN 805.2.b: the accepted entry consumed the grant before this skill could resolve.
            bool ConsumedHaste() => events.Any(e => e.Sequence > boundary && e.Tick == tick
                && e.Event.Kind is "UNIT_PLAYED_TO_BASE" or "UNIT_PLAYED_TO_BATTLEFIELD"
                && TryReadObjectString(e.Event.Payload, "unitObjectId", out var unit) && unit == item.SourceObjectId
                && TryReadObjectString(e.Event.Payload, "playerId", out var player) && player == item.ControllerId
                && TryReadObjectBool(e.Event.Payload, "hasteReadyOptionalCostPaid", out var haste) && haste
                && TryReadObjectStringList(e.Event.Payload, CoreRuleEngine.NextUnitPlayConsumedKey, out var grants)
                && grants.Any(marker => CoreRuleEngine.ReadNextUnitPlayGrant(marker) is { Kind: "HASTE" } grant
                    && grant.ControllerId == player));
            if (!CoreRuleEngine.ValidPaidPermanentPlayChoices(item) || !pending.Contains(key)
                || proof != CoreRuleEngine.PaidPermanentPlayChoicesHash(item)
                || CoreRuleEngine.RequiresHandHasteGrant(item) && !ConsumedHaste())
                errors.Add("paid permanent play skill differs from original accepted payment choices");
        }
        if (state.Status == MatchStatuses.InProgress
            && !pending.SetEquals(current.Select(item => MatchStateHasher.HashValue(item.StackItemId))))
            errors.Add("pending paid permanent play skills differ from original accepted capture and retirement history");
    }
}
