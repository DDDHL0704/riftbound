using System.Text.Json.Serialization;

namespace Riftbound.Contracts;

public sealed record DeckDto(
    string Id,
    string Name,
    string LegendCardNo,
    string ChampionCardNo,
    IReadOnlyList<string> Battlefields,
    IReadOnlyList<string> RuneDeck,
    IReadOnlyList<string> MainDeck,
    IReadOnlyList<string> Sideboard,
    IReadOnlyList<string>? AdditionalLegendCardNos = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] DateTimeOffset UpdatedAtUtc = default);

public sealed record SaveDecksResultDto(
    bool Accepted,
    IReadOnlyList<DeckDto> Decks,
    string? ErrorCode = null,
    string? Message = null);

public sealed record MyDecksDto(
    IReadOnlyList<DeckDto> Decks,
    string? ErrorCode = null,
    string? Message = null);

public sealed record DeleteDeckResultDto(
    bool Accepted,
    string Id,
    string? ErrorCode = null,
    string? Message = null);
