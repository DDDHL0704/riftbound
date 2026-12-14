using Riftbound.Api;
using Riftbound.Contracts;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
    [Fact]
    public async Task HomeAnnouncementsRequireAdminAndPreservePostReceipts()
    {
        var fixture = new SocialLobbyFixture();
        var anonymous = fixture.Connect("anonymous").Hub;
        var (alice, _) = await fixture.Register("alice");
        var (admin, _) = await fixture.Register("admin");
        var now = fixture.Clock.GetUtcNow();
        foreach (var hub in new[] { anonymous, alice, admin })
        {
            Assert.Equal(ErrorCodes.AdminOnly, (await hub.AdminPostAnnouncement("post", "rejected", null)).ErrorCode);
            Assert.Equal(ErrorCodes.AdminOnly, (await hub.AdminListAnnouncements()).ErrorCode);
            Assert.Equal(ErrorCodes.AdminOnly, (await hub.AdminDeleteAnnouncement(1)).ErrorCode);
        }

        Assert.True((await admin.SignIn("admin", SocialLobbyFixture.Key)).Authenticated);
        Assert.Empty((await admin.AdminListAnnouncements()).Value!);
        Assert.Equal(ErrorCodes.InvalidPayload, (await admin.AdminPostAnnouncement(" ", "有效", null)).ErrorCode);
        Assert.Equal(ErrorCodes.InvalidPayload, (await admin.AdminPostAnnouncement("post", "  ", null)).ErrorCode);
        Assert.Equal(ErrorCodes.InvalidPayload, (await admin.AdminPostAnnouncement("post", new string('字', 301), null)).ErrorCode);
        Assert.Equal(ErrorCodes.InvalidPayload, (await admin.AdminPostAnnouncement("post", "已过期", now.ToUnixTimeMilliseconds())).ErrorCode);
        Assert.Equal(ErrorCodes.InvalidPayload, (await admin.AdminPostAnnouncement("overflow", "时间越界", long.MaxValue)).ErrorCode);

        var posted = (await admin.AdminPostAnnouncement("post", "  大厅公告  ", now.AddSeconds(1).ToUnixTimeMilliseconds())).Value!;
        Assert.Equal("大厅公告", posted.Text);
        Assert.Equal(now.ToUnixTimeMilliseconds(), posted.CreatedAtUtc);
        Assert.Equal(posted, Assert.Single(await HomeEndpoints.GetAnnouncementsAsync(fixture.Announcements, fixture.Clock, default)));
        Assert.Equal(ErrorCodes.AdminOnly, (await alice.AdminDeleteAnnouncement(posted.Id)).ErrorCode);

        fixture.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(posted, (await admin.AdminPostAnnouncement("post", "替换文本", posted.ExpiresAtUtc)).Value);
        Assert.Empty(await HomeEndpoints.GetAnnouncementsAsync(fixture.Announcements, fixture.Clock, default));
        Assert.Equal(posted, Assert.Single((await admin.AdminListAnnouncements()).Value!));

        Assert.True((await admin.AdminDeleteAnnouncement(posted.Id)).Success);
        Assert.True((await admin.AdminDeleteAnnouncement(posted.Id)).Success);
        Assert.Equal(posted, (await admin.AdminPostAnnouncement("post", "再次发布", null)).Value);
        Assert.Empty((await admin.AdminListAnnouncements()).Value!);
    }

    [Fact]
    public async Task HomeAnnouncementsShowOnlyThreeNewestUnexpiredPosts()
    {
        var fixture = new SocialLobbyFixture();
        var (admin, _) = await fixture.Register("admin");
        Assert.True((await admin.SignIn("admin", SocialLobbyFixture.Key)).Authenticated);
        for (var index = 1; index <= 4; index++)
            Assert.True((await admin.AdminPostAnnouncement($"post-{index}", $"公告 {index}", null)).Success);
        var expiring = await admin.AdminPostAnnouncement("expiring", "到期公告", fixture.Clock.GetUtcNow().AddSeconds(1).ToUnixTimeMilliseconds());
        Assert.True(expiring.Success);
        fixture.Clock.Advance(TimeSpan.FromSeconds(1));

        var visible = await HomeEndpoints.GetAnnouncementsAsync(fixture.Announcements, fixture.Clock, default);
        Assert.Equal(["公告 4", "公告 3", "公告 2"], visible.Select(item => item.Text));
        Assert.Equal(5, (await admin.AdminListAnnouncements()).Value!.Count);
    }
}
