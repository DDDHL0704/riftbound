using System.Text.Json.Serialization;

namespace Riftbound.Contracts;

public static class MatchFormats
{
    public const string Constructed = "constructed";
    public const string Sealed = "sealed";
}

// Both hub protocols deserialize this write-only member. It must stay out of JSON and record printing.
public abstract record RoomPasswordInput
{
    private readonly string? password;
    public string? Password { init => password = value; }
    public string? ReadPassword() => password;
}

public sealed record JoinRoomOptionsDto : RoomPasswordInput;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreatePublicMatchOptionsDto(
    string Format = MatchFormats.Constructed,
    string? SetCode = null,
    int BestOf = 1,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<SealedPackChoiceDto>? Packs = null,
    string OpeningRule = OpeningRules.Standard,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ReuseSealedPoolsFromRoomId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Practice = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool TwoPlayerDraft = false,
    bool AllowSpectators = true,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Access = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? DraftSets = null) : RoomPasswordInput;

public sealed record SealedPackChoiceDto(string SetCode, int Count);

public sealed record DraftCardDto(string CopyId, string CardNo, string SetCode, bool Foil);
public sealed record DraftPickedCardDto(string CardNo, string SetCode, bool Foil);
public sealed record DraftDto(int PackNumber, int PickInPack, int PickNumber, int PicksPerPlayer,
    bool Confirmed, bool OpponentConfirmed, int MaxMainDeckCount,
    IReadOnlyList<DraftCardDto> Cards, IReadOnlyList<DraftPickedCardDto> Picked);

public sealed record SealedSetDto(
    string SetCode,
    string Name);

public sealed record SealedPackCardDto(
    string CardNo,
    string Slot,
    bool Foil);

public sealed record SealedPackDto(
    string SetCode,
    IReadOnlyList<SealedPackCardDto> Cards);

public sealed record SealedPoolCardDto(
    string CardNo,
    int Count);

public sealed record SealedPoolDto(
    string SetCode,
    IReadOnlyList<SealedPackDto> Packs,
    IReadOnlyList<SealedPoolCardDto> Pool,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? TraitLimit = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? MaxMainDeckCount = null);

public sealed record SealedLockedDeckDto(
    string LegendCardNo,
    string ChampionCardNo,
    IReadOnlyList<string> MainDeck,
    IReadOnlyList<string> RuneDeck,
    IReadOnlyList<string> Battlefields,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? AdditionalLegendCardNos = null);

public sealed record MatchSeriesDto(
    int BestOf,
    int GameNumber,
    IReadOnlyDictionary<string, int> Wins,
    string Phase,
    IReadOnlyDictionary<string, IReadOnlyList<string>> UsedBattlefields,
    string? PlayOrderChooserPlayerId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SealedLockedDeckDto? LockedDeck = null);

public static class MatchSeriesPhases
{
    public const string ChoosingPlayOrder = "choosing_play_order";
    public const string SubmittingDecks = "submitting_decks";
    public const string Playing = "playing";
    public const string Finished = "finished";
}
