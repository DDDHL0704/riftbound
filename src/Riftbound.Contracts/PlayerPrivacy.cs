using System.Text.Json.Serialization;

namespace Riftbound.Contracts;

public static class InvitePolicies
{
    public const string All = "all";
    public const string Friends = "friends";
}

public sealed record PlayerPrivacyDto(
    bool FriendsMaySpectate = true, string InvitesFrom = InvitePolicies.All, bool ShowInOnlineList = true);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PlayerPrivacyUpdateDto(
    bool? FriendsMaySpectate = null, string? InvitesFrom = null, bool? ShowInOnlineList = null);
