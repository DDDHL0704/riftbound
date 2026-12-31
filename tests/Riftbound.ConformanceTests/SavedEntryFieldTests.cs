using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using Riftbound.Contracts;
using Riftbound.Engine;
using Riftbound.Persistence;
using Xunit;

namespace Riftbound.ConformanceTests;

// A save is read back entry by entry, and every field is copied by name. A field that is forgotten there is lost as soon as
// the server restarts, and the match can no longer be restored.
public sealed class SavedEntryFieldTests
{
    [Fact]
    public void EverySerializablePromptPropertyIsStoredOrRebuiltExactlyOnce()
    {
        // Conditional ignores still need an owner even when a particular prompt omits the value.
        var serializable = typeof(ActionPromptDto).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanRead && p.GetCustomAttribute<JsonIgnoreAttribute>()?.Condition != JsonIgnoreCondition.Always)
            .Select(p => p.Name);
        var stored = typeof(PostgresMatchJournal).Assembly.GetTypes()
            .Single(t => t.GetProperty("rebuildDisplay") is not null)
            .GetProperties().Select(p => p.Name).Where(name => name != "rebuildDisplay");
        // MatchRecoveryFrame.WithRebuiltPromptDisplays supplies these after validation.
        string[] rebuilt = [nameof(ActionPromptDto.View), nameof(ActionPromptDto.Contract),
            nameof(ActionPromptDto.ObjectContexts), nameof(ActionPromptDto.Inspection), nameof(ActionPromptDto.ServerFlow)];

        Assert.Equal(serializable.Order(), stored.Concat(rebuilt).Order());
    }

    [Theory]
    [InlineData("NormalizeStackItems", typeof(StackItemState), nameof(StackItemState.StackItemId))]
    [InlineData("NormalizeTriggerQueue", typeof(TriggerQueueItemState), nameof(TriggerQueueItemState.TriggerId))]
    public void EveryFieldOfAWaitingEntryIsReadBack(string reader, Type entry, string id)
    {
        var read = typeof(MatchState).GetMethod(reader, BindingFlags.NonPublic | BindingFlags.Static)!;
        var create = entry.GetConstructors().Single();
        var fields = entry.GetProperties().Where(field => field.CanWrite && field.Name != id).ToArray();
        Assert.True(fields.Length > 50);

        var lost = fields.Where(field =>
        {
            var entries = Array.CreateInstance(entry, 1);
            entries.SetValue(create.Invoke(create.GetParameters().Select(p => p.DefaultValue).ToArray()), 0);
            entry.GetProperty(id)!.SetValue(entries.GetValue(0), "ENTRY");
            var value = Sample(field.PropertyType);
            field.SetValue(entries.GetValue(0), value);
            var kept = field.GetValue(((IEnumerable)read.Invoke(null, [entries])!).Cast<object>().Single());
            return !(value is string[] texts ? kept is IEnumerable<string> list && texts.SequenceEqual(list) : Equals(kept, value));
        }).Select(field => field.Name).ToArray();
        Assert.True(lost.Length == 0, "Lost when a save is read: " + string.Join(", ", lost));
    }

    // Instructions such as "first your unit, then theirs" go by the position, so a target that is gone must leave its place empty.
    [Fact]
    public void ATargetThatIsGoneLeavesItsPlaceEmpty()
    {
        var read = typeof(MatchState).GetMethod("NormalizeStackItems", BindingFlags.NonPublic | BindingFlags.Static)!;
        var entry = new StackItemState("ENTRY", "P1", "SPELL", "EFFECT", "CARD", ["MINE", "THEIRS"]) with { TargetObjectIds = ["", "THEIRS"] };
        Assert.Equal(["", "THEIRS"], Assert.Single((IEnumerable<StackItemState>)read.Invoke(null, [new[] { entry }])!).TargetObjectIds);
    }

    // Any value other than the one a new entry starts with.
    private static object Sample(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type == typeof(string)) return "SAMPLE";
        if (type == typeof(bool)) return true;
        if (type == typeof(int)) return 7;
        if (type == typeof(long)) return 7L;
        if (!type.IsGenericType) return RuntimeHelpers.GetUninitializedObject(type);
        var of = type.GetGenericArguments();
        if (of.Length == 2) return Activator.CreateInstance(typeof(Dictionary<,>).MakeGenericType(of))!;
        var list = Array.CreateInstance(of[0], 1);
        list.SetValue(Sample(of[0]), 0);
        return list;
    }
}
