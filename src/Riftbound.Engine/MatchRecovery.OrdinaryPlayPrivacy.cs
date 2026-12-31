namespace Riftbound.Engine;

public static partial class MatchRecoveryValidator
{
    private static void ValidateStackSourceViews(
        RecoveredPlayerView view, MatchState state, List<string> errors)
    {
        if (view.SnapshotTick != state.Tick) return;
        var rows = view.Snapshot.Stack ?? [];
        if (rows.Count != state.StackItems.Count)
        {
            errors.Add($"snapshot for {view.PlayerId} ordinary play skill stack count differs from authoritative state");
            return;
        }
        for (var index = 0; index < rows.Count; index++)
        {
            var skill = state.StackItems[index];
            var source = ResolutionResult.SkillSourceForViewer(state, skill, view.PlayerId);
            var payload = rows[index];
            void Require(string key, string value)
            {
                if (!TryReadObjectString(payload, key, out var actual) || actual != value)
                    errors.Add($"snapshot for {view.PlayerId} ordinary play skill {skill.StackItemId} {key} disagrees with authoritative public skill");
            }
            Require("stackItemId", skill.StackItemId);
            Require("sourceObjectId", source.ObjectId);
            Require("sourceVisibility", source.Visibility);
            Require("cardNo", source.Face(skill.CardNo));
            Require("effectKind", source.Face(skill.EffectKind));
            Require("controllerId", skill.ControllerId);
            if (!source.HideFace && skill.SourceConfirmed
                && (!TryReadObjectBool(payload, "playAbility", out var playAbility) || !playAbility))
                errors.Add($"snapshot for {view.PlayerId} ordinary play skill {skill.StackItemId} must retain playAbility");
        }
    }
}
