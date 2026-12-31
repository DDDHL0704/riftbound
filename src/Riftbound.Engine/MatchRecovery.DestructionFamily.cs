using System.Text.Json;

namespace Riftbound.Engine;

public static partial class MatchRecoveryValidator
{
    private static T? ReadDestructionFamilyView<T>(object? payload, string property) where T : class
    {
        try {
            var json = JsonSerializer.SerializeToElement(payload);
            return json.ValueKind == JsonValueKind.Object && json.TryGetProperty(property, out var raw)
                && raw.ValueKind != JsonValueKind.Null ? raw.Deserialize<T>(new JsonSerializerOptions(JsonSerializerDefaults.Web)) : null;
        }
        catch (JsonException) { return null; }
    }

    private static bool ValidateDestructionFamilyView(object? payload, string? effect, string? actor, string? source, List<string> errors)
    {
        static bool ValidGeneration(string id, long generation) => id == "HIDDEN" ? generation == -1 : generation >= 0;
        var damage = ReadDestructionFamilyView<DamageDestructionContext>(payload, "damageDestruction");
        var graveyard = ReadDestructionFamilyView<GraveyardPlayContext>(payload, "graveyardPlay");
        var json = JsonSerializer.SerializeToElement(payload);
        foreach (var property in new[] { "damageDestruction", "graveyardPlay" })
            if (json.ValueKind == JsonValueKind.Object && json.TryGetProperty(property, out var raw) && raw.ValueKind != JsonValueKind.Null
                && (property == "damageDestruction" ? damage is null : graveyard is null)) errors.Add("malformed public destruction-family context");
        if (damage is not null || effect == CoreRuleEngine.DamageDestructionEffect)
        {
            if (damage?.Source is not { } origin || !ValidGeneration(origin.ObjectId, origin.Generation)
                || damage.DamagedUnit is not { } damaged || !ValidGeneration(damaged.ObjectId, damaged.Generation)
                || effect != CoreRuleEngine.DamageDestructionEffect || source != damage.Source.ObjectId
                || actor != damage.ControllerId || damage.CreatedAtTick <= 0 || damage.DamagedAtTick < damage.CreatedAtTick)
                errors.Add("invalid public damage destruction context");
            return true;
        }
        if (graveyard is not null || effect == CoreRuleEngine.GraveyardPlayEffect)
        {
            if (graveyard?.Source is not { } origin || !ValidGeneration(origin.ObjectId, origin.Generation)
                || graveyard.Attribution is not { FromSpell: true }
                || graveyard.Destroyed is not { } destroyed || !ValidGeneration(destroyed.ObjectId, destroyed.Generation)
                || effect != CoreRuleEngine.GraveyardPlayEffect
                || source != graveyard.Source.ObjectId || actor != graveyard.ControllerId
                || actor != graveyard.Attribution.ResponsiblePlayerId || graveyard.CreatedAtTick <= 0)
                errors.Add("invalid public graveyard play context");
            return true;
        }
        return false;
    }

    private static void ValidateDestructionFamilyStackViews(IReadOnlyList<object?> payloads, MatchState state, List<string> errors)
    {
        foreach (var payload in payloads)
        {
            var json = JsonSerializer.SerializeToElement(payload);
            string? Read(string name) => json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var value)
                && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            var id = Read("stackItemId");
            var item = state.StackItems.FirstOrDefault(i => i.StackItemId == id);
            var effect = Read("effectKind");
            if (item?.DamageDestruction is null && item?.GraveyardPlay is null
                && effect != CoreRuleEngine.DamageDestructionEffect && effect != CoreRuleEngine.GraveyardPlayEffect
                && !(json.ValueKind == JsonValueKind.Object && (json.TryGetProperty("damageDestruction", out var d) && d.ValueKind != JsonValueKind.Null
                    || json.TryGetProperty("graveyardPlay", out var g) && g.ValueKind != JsonValueKind.Null))) continue;
            var actor = Read("controllerId"); var source = Read("sourceObjectId");
            ValidateDestructionFamilyView(payload, effect, actor, source, errors);
            if (item?.DamageDestruction is not null || item?.GraveyardPlay is not null)
            {
                var cardNo = Read("cardNo");
                if (cardNo != item.CardNo) errors.Add("public destruction-family printing differs from authoritative state");
            }
        }
    }

    private static void ValidateDestructionFamilyState(MatchState state, List<string> errors)
    {
        if (!CoreRuleEngine.ValidDamageDestructionState(state)) errors.Add("invalid delayed damage destruction instruction");
        foreach (var item in state.TriggerQueue)
        {
            if (item.DamageDestruction is { } d ? item.EffectKind != CoreRuleEngine.DamageDestructionEffect
                    || d.DamagedUnit is null || item.TriggeredByEventKind != "DAMAGE_APPLIED"
                    || !CoreRuleEngine.MatchesDamageDestructionId(d, item.TriggerId)
                    || d.DamagedAtTick != item.EnqueuedAtTick
                    || !CoreRuleEngine.ValidDamageDestruction(state, d, item.SourceObjectId, item.ControllerId, item.SourceCardNo)
                : item.EffectKind == CoreRuleEngine.DamageDestructionEffect) errors.Add("invalid captured damage destruction trigger");
            if (item.GraveyardPlay is { } g ? item.EffectKind != CoreRuleEngine.GraveyardPlayEffect
                    || item.TriggeredByEventKind != "UNIT_DESTROYED" || g.CreatedAtTick != item.EnqueuedAtTick
                    || !CoreRuleEngine.ValidGraveyardPlay(state, g, item.SourceObjectId, item.ControllerId, item.SourceCardNo)
                    || !CoreRuleEngine.MatchesGraveyardPlayId(g, item.TriggerId)
                : item.EffectKind == CoreRuleEngine.GraveyardPlayEffect) errors.Add("invalid captured graveyard play trigger");
        }
        foreach (var item in state.StackItems)
        {
            if (item.DamageDestruction is { } d ? item.EffectKind != CoreRuleEngine.DamageDestructionEffect
                    || d.DamagedUnit is null || !CoreRuleEngine.MatchesDamageDestructionId(d, item.StackItemId, "ordered-")
                    || !CoreRuleEngine.ValidDamageDestruction(state, d, item.SourceObjectId, item.ControllerId, item.CardNo)
                : item.EffectKind == CoreRuleEngine.DamageDestructionEffect) errors.Add("invalid captured damage destruction stack");
            if (item.GraveyardPlay is { } g ? item.EffectKind != CoreRuleEngine.GraveyardPlayEffect
                    || item.EffectPlayCompleted
                    || !CoreRuleEngine.ValidGraveyardPlay(state, g, item.SourceObjectId, item.ControllerId, item.CardNo)
                    || !CoreRuleEngine.MatchesGraveyardPlayId(g, item.StackItemId, "ordered-")
                : item.EffectKind == CoreRuleEngine.GraveyardPlayEffect) errors.Add("invalid captured graveyard play stack");
        }
    }
}
