using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Riftbound.Contracts;
using Riftbound.Engine;
namespace Riftbound.ConformanceTests;
internal static class OrderProbe
{
    private static readonly object gate = new();
    private static JsonNode? Turn(JsonNode? node, bool reverse) => node switch {
        JsonObject o => new JsonObject((reverse ? o.Reverse() : o.OrderBy(p => p.Key, StringComparer.Ordinal))
            .Select(p => new KeyValuePair<string, JsonNode?>(p.Key, Turn(p.Value, reverse)))),
        JsonArray a => new JsonArray(a.Select(x => Turn(x, reverse)).ToArray()),
        null => null, _ => node.DeepClone() };
    private static string Text(object? value, JsonSerializerOptions json) => Turn(JsonSerializer.SerializeToNode(value, json), false)?.ToJsonString() ?? "";
    internal static async Task Compare(MatchState before, string player, string id, GameCommand command, ResolutionResult live, JsonSerializerOptions json)
    {
        if (!live.Accepted) return;
        try {
            var turned = Turn(JsonSerializer.SerializeToNode(before, json), true).Deserialize<MatchState>(json)!;
            var session = new MatchSession(turned, new CoreRuleEngine(), NoopMatchJournal.Instance);
            var raw = JsonSerializer.SerializeToNode(command, command.GetType(), json)!.AsObject();
            var prompt = session.PromptFor(player);
            raw.Remove("promptId"); raw.Remove("snapshotTick");
            var wire = JsonSerializer.SerializeToElement(raw, json);
            var again = await session.SubmitAsync(player, id, GameCommandJsonMapper.Map(wire), wire, default);
            if (!again.Accepted) { Note("REJECTED", command, again.ErrorMessage ?? "", ""); return; }
            Check("EVENTS", command, Text(live.Events, json), Text(again.Events, json));
            Check("STATE", command, Text(live.State, json), Text(again.State, json));
            foreach (var p in live.State.Seats.Keys) {
                Check("PROMPT", command, Text(live.Prompts[p], json), Text(again.Prompts[p], json));
                Check("SNAPSHOT", command, Text(live.Snapshots[p], json), Text(again.Snapshots[p], json));
            }
        } catch (Exception e) { Note("THROWN", command, e.GetType().Name + " " + e.Message, e.StackTrace?.Split('\n').FirstOrDefault() ?? ""); }
    }
    internal static void Validate(Func<MatchState, IReadOnlyList<string>> validate, MatchState state, JsonSerializerOptions json)
    {
        try {
            var errors = validate(Turn(JsonSerializer.SerializeToNode(state, json), true).Deserialize<MatchState>(json)!);
            foreach (var error in errors.Take(3)) lock (gate) File.AppendAllText("/tmp/rb-order-probe.txt", $"VALIDATE {Regex.Replace(error, "[0-9A-Fa-f]{8,}", "#")}\t{errors.Count}\n");
        } catch (Exception e) { lock (gate) File.AppendAllText("/tmp/rb-order-probe.txt", $"VALIDATE-THROWN {e.GetType().Name} {e.Message.Split('\n')[0]}\t\n"); }
    }
    private static void Check(string what, GameCommand command, string a, string b)
    {
        a = Ids(a); b = Ids(b);
        if (a == b) return;
        var at = a.Zip(b).TakeWhile(p => p.First == p.Second).Count();
        string Around(string t) => t[Math.Max(0, at - 170)..Math.Min(t.Length, at + 90)];
        Note(what, command, Around(a), Around(b));
    }
    private static string Ids(string t) => Regex.Replace(t, "\"(promptId|createdAt|occurredAt|timestamp)\":\"[^\"]*\"", "\"$1\":\"\"");
    private static void Note(string what, GameCommand command, string a, string b)
    {
        var test = new System.Diagnostics.StackTrace().ToString();
        lock (gate) File.AppendAllText("/tmp/rb-order-probe.txt", $"{what} {command.CmdType}\t{a}\t{b}\n");
    }
}
