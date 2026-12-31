using System.Collections;
using System.Diagnostics.CodeAnalysis;

namespace Riftbound.Engine;

// A resolution pipeline may advance through several states that it never
// publishes. Each view keeps the state selected by its original caller.
internal static class DeferredResolutionViews
{
    private static readonly AsyncLocal<bool> Defer = new();
    private static readonly AsyncLocal<bool> Replay = new();

    internal static Scope DuringResolution() => new(Defer);
    internal static Scope DuringReplay() => new(Replay);
    internal static bool Replaying => Replay.Value;

    internal static IReadOnlyDictionary<string, T> Build<T>(
        MatchState state, Func<MatchState, IReadOnlyDictionary<string, T>> build)
        => Defer.Value || Replaying ? new DeferredView<T>(() => build(state), state.Seats.Count) : build(state);

    // Each projection has one entry per seat. Clock and rewind decorations preserve those keys.
    internal static IReadOnlyDictionary<string, T> Project<T>(IReadOnlyDictionary<string, T> views, Func<T, T> map)
    {
        IReadOnlyDictionary<string, T> Apply() =>
            views.ToDictionary(pair => pair.Key, pair => map(pair.Value), StringComparer.Ordinal);
        return views is DeferredView<T> ? new DeferredView<T>(Apply, views.Count) : Apply();
    }

    // A retry receipt only needs the counts, even when the original views were large.
    internal static IReadOnlyDictionary<string, T> ForRetry<T>(int count, Func<IReadOnlyDictionary<string, T>> build)
        => new DeferredView<T>(build, count);

    // Private answers change one seated player's view at the same tick. Enumerating the
    // earlier receipt here would build and retain both seats' projections during replay.
    internal static IReadOnlyDictionary<string, T> ReplacePlayer<T>(IReadOnlyDictionary<string, T> views,
        IReadOnlyDictionary<string, T> current, string player)
    {
        // Multiple cards can be kept in sequence. Skip the superseded answer.
        if (views is PlayerUpdate<T> update && update.Player == player && update.Original is { } original)
            views = original;
        IReadOnlyDictionary<string, T> Apply() =>
            new Dictionary<string, T>(views, StringComparer.Ordinal) { [player] = current[player] };
        if (views is not DeferredView<T> && current is not DeferredView<T>) return Apply();

        // Seat projections are complete, but a preference-only receipt starts empty.
        var count = views.Count;
        if (count < current.Count && (views is PlayerUpdate<T> prior ? prior.Player != player : !views.ContainsKey(player)))
            count++;
        return new PlayerUpdate<T>(views, player, Apply, count);
    }

    internal static ResolutionResult Materialize(ResolutionResult result)
    {
        // Verification compares commands, events and final state. Only a later retry may need these views.
        if (Replaying) return result;
        var previous = Defer.Value;
        Defer.Value = false;
        try
        {
            return result with
            {
                Snapshots = Materialize(result.Snapshots),
                Prompts = Materialize(result.Prompts)
            };
        }
        finally
        {
            Defer.Value = previous;
        }
    }

    private static IReadOnlyDictionary<string, T> Materialize<T>(IReadOnlyDictionary<string, T> view)
        => view is DeferredView<T> deferred ? deferred.Value : view;

    internal readonly struct Scope : IDisposable
    {
        private readonly AsyncLocal<bool> setting;
        private readonly bool previous;

        internal Scope(AsyncLocal<bool> setting)
        {
            this.setting = setting;
            previous = setting.Value;
            setting.Value = true;
        }

        public void Dispose() => setting.Value = previous;
    }

    private sealed class PlayerUpdate<T>(IReadOnlyDictionary<string, T> original, string player,
        Func<IReadOnlyDictionary<string, T>> build, int count) : DeferredView<T>(build, count)
    {
        private IReadOnlyDictionary<string, T>? previous = original;
        internal string Player => player;
        internal IReadOnlyDictionary<string, T>? Original => Volatile.Read(ref previous);

        internal override IReadOnlyDictionary<string, T> Value
        {
            get
            {
                // A concurrent replacement can use either the original or the published dictionary.
                var value = base.Value;
                Volatile.Write(ref previous, null);
                return value;
            }
        }
    }

    private class DeferredView<T>(Func<IReadOnlyDictionary<string, T>> build, int count)
        : IReadOnlyDictionary<string, T>
    {
        private readonly Lazy<IReadOnlyDictionary<string, T>> projection = new(build);
        internal virtual IReadOnlyDictionary<string, T> Value => projection.Value;

        public int Count => count;
        public IEnumerable<string> Keys => Value.Keys;
        public IEnumerable<T> Values => Value.Values;
        public T this[string key] => Value[key];
        public bool ContainsKey(string key) => Value.ContainsKey(key);
        public bool TryGetValue(string key, [MaybeNullWhen(false)] out T value) => Value.TryGetValue(key, out value);
        public IEnumerator<KeyValuePair<string, T>> GetEnumerator() => Value.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
