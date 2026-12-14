using System.Globalization;
using System.Text;
using Riftbound.Contracts;

namespace Riftbound.Api.Hubs;

public sealed partial class GameHub
{
    public async Task<AdminResultDto<AnnouncementDto>> AdminPostAnnouncement(
        string? clientId, string? text, long? expiresAtUtcUnixMilliseconds)
    {
        if (!IsAdmin()) return new(false, null, ErrorCodes.AdminOnly);
        if (announcements is null) return new(false, null, ErrorCodes.UnsupportedCommand);
        if (string.IsNullOrWhiteSpace(clientId) || clientId.Length > 128 || clientId.Contains('\0'))
            return new(false, null, ErrorCodes.InvalidPayload);

        // Look up the original receipt first. An expiry valid on the first attempt may have passed by the retry.
        var token = Context.ConnectionAborted;
        var announcement = await announcements.FindPostAsync(clientId, token);
        if (announcement is null)
        {
            var now = (clock ?? TimeProvider.System).GetUtcNow();
            DateTimeOffset? expiresAtUtc = null;
            if (expiresAtUtcUnixMilliseconds is { } expires)
            {
                try { expiresAtUtc = DateTimeOffset.FromUnixTimeMilliseconds(expires); }
                catch (ArgumentOutOfRangeException) { return new(false, null, ErrorCodes.InvalidPayload); }
            }
            var trimmed = text?.Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed.Contains('\0')
                || trimmed.EnumerateRunes().Count() > 300 || expiresAtUtc is { } expiry && expiry <= now)
                return new(false, null, ErrorCodes.InvalidPayload);

            announcement = await announcements.PostAsync(clientId, trimmed, now, expiresAtUtc, token);
        }
        LogAdmin("post-announcement", announcement.Id.ToString(CultureInfo.InvariantCulture), "ok");
        return new(true, announcement);
    }

    public async Task<AdminResultDto<IReadOnlyList<AnnouncementDto>>> AdminListAnnouncements()
    {
        if (!IsAdmin()) return new(false, null, ErrorCodes.AdminOnly);
        if (announcements is null) return new(false, null, ErrorCodes.UnsupportedCommand);
        return new(true, await announcements.ListAllAsync(Context.ConnectionAborted));
    }

    public async Task<AdminResultDto<object>> AdminDeleteAnnouncement(long id)
    {
        if (!IsAdmin()) return new(false, null, ErrorCodes.AdminOnly);
        if (announcements is null) return new(false, null, ErrorCodes.UnsupportedCommand);
        await announcements.DeleteAsync(id, Context.ConnectionAborted);
        LogAdmin("delete-announcement", id.ToString(CultureInfo.InvariantCulture), "ok");
        return new(true, null);
    }
}
