namespace Riftbound.Contracts;

public sealed record PublishedDeckReceiptDto(string Id, DateTimeOffset PublishedAtUtc);

public sealed record PublishDeckResultDto(bool Accepted, PublishedDeckReceiptDto? Publication = null,
    string? ErrorCode = null, string? Message = null);

public sealed record WithdrawDeckResultDto(bool Accepted, string Id, string? ErrorCode = null, string? Message = null);

public sealed record PublishedDeckSummaryDto(string Id, string Title, string Author, string LegendCardNo,
    IReadOnlyList<string> MainColors, int Matches, int Wins, double? WinRate, DateTimeOffset PublishedAtUtc);

public sealed record PublishedDeckDetailDto(PublishedDeckSummaryDto Summary, string Description, MatchmakingDeckDto Deck);

public sealed record DeckPlazaPageDto(IReadOnlyList<PublishedDeckSummaryDto> Items, string? NextCursor);
