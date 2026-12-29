using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Riftbound.Contracts;

namespace Riftbound.Api.Hubs;

internal static class PromptWireProjection
{
    internal static void Configure(JsonSerializerOptions options)
    {
        var resolver = options.TypeInfoResolver ?? new DefaultJsonTypeInfoResolver();
        var naming = options.PropertyNamingPolicy;
        var diagnosticProperties = new[]
        {
            nameof(ActionPromptDto.Inspection),
            nameof(ActionPromptDto.ObjectContexts),
            nameof(ActionPromptDto.ServerFlow)
        }.Select(name => naming?.ConvertName(name) ?? name).ToHashSet(StringComparer.Ordinal);

        // Apply only to hub serialization. The same projected prompt remains available
        // for diagnostics, command validation, persistence and replay.
        options.TypeInfoResolver = resolver.WithAddedModifier(info =>
        {
            if (info.Type != typeof(ActionPromptDto))
                return;
            foreach (var property in info.Properties.Where(property => diagnosticProperties.Contains(property.Name)))
                property.ShouldSerialize = (_, _) => false;
            // A reconnecting player needs an explicit off value even at the same tick.
            var stop = naming?.ConvertName(nameof(ActionPromptDto.StopAtEveryWindow)) ?? nameof(ActionPromptDto.StopAtEveryWindow);
            info.Properties.Single(property => property.Name == stop).ShouldSerialize = (_, _) => true;
            // Keep the draft out of both journal and resume JSON by default. Only live prompts carry it.
            var name = naming?.ConvertName(nameof(ActionPromptDto.SpellChoiceRemake)) ?? nameof(ActionPromptDto.SpellChoiceRemake);
            if (info.Properties.FirstOrDefault(property => property.Name == name) is { } ignored)
                info.Properties.Remove(ignored);
            var draft = info.CreateJsonPropertyInfo(typeof(SpellChoiceRemakeDto), name);
            draft.Get = prompt => ((ActionPromptDto)prompt).SpellChoiceRemake;
            draft.ShouldSerialize = (_, value) => value is not null;
            info.Properties.Add(draft);
        });
    }
}
