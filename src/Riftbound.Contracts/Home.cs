namespace Riftbound.Contracts;

public sealed record LobbySummaryDto(int OnlinePlayers, int ActiveMatches);

public sealed record LegendStatsDto(string Season, int TotalMatches, IReadOnlyList<PlayerLegendDto> Legends);
public sealed record LegendMatchDto(string RoomId, DateTimeOffset FinishedAtUtc, IReadOnlyList<LegendMatchPlayerDto> Players);
public sealed record LegendMatchPlayerDto(string PlayerId, string? LegendCardNo, bool Won, int? RatingDelta);

public sealed record AnnouncementDto(long Id, string Text, DateTimeOffset CreatedAtUtc, DateTimeOffset? ExpiresAtUtc);
