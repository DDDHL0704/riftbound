using Npgsql;
using Riftbound.Engine;
using Riftbound.Persistence;

internal static class SocialStoreSqlAcceptance
{
    public static async Task RunAsync(NpgsqlDataSource dataSource, string output)
    {
        var suffix = Guid.NewGuid().ToString("N");
        var alice = "social-a-" + suffix;
        var bob = "social-b-" + suffix;
        var charlie = "social-c-" + suffix;
        try
        {
            await using (var connection = await dataSource.OpenConnectionAsync())
            await using (var command = new NpgsqlCommand("insert into player_identity(handle,key_hash,is_registered) values(@a,'test',true),(@b,'test',true),(@c,'test',true)", connection))
            {
                command.Parameters.AddWithValue("a", alice); command.Parameters.AddWithValue("b", bob); command.Parameters.AddWithValue("c", charlie);
                await command.ExecuteNonQueryAsync();
            }

            var first = new PostgresSocialStore(dataSource);
            Check(await first.RequestFriendAsync(alice, bob, DateTimeOffset.UnixEpoch, default) == FriendRequestResult.Added,
                "friend request was not stored");
            Check(await first.RequestFriendAsync(alice, bob, DateTimeOffset.UnixEpoch, default) == FriendRequestResult.AlreadyPending,
                "duplicate friend request was not idempotent");
            Check(await first.RespondFriendAsync(bob, alice, false, default) == FriendResponseResult.Declined,
                "friend request decline failed");
            Check((await first.ListFriendRequestsAsync(alice, default)).Outgoing.Count == 0,
                "declined request remained stored");
            await first.RequestFriendAsync(alice, bob, DateTimeOffset.UnixEpoch, default);
            Check(await first.RequestFriendAsync(bob, alice, DateTimeOffset.UnixEpoch, default) == FriendRequestResult.BecameFriends,
                "mutual request did not become friendship");
            Check(await first.RequestFriendAsync(alice, charlie, DateTimeOffset.UnixEpoch, default) == FriendRequestResult.Added,
                "second request was not stored");
            Check(await first.RespondFriendAsync(charlie, alice, false, default) == FriendResponseResult.Declined,
                "second decline failed");

            for (var index = 0; index < 201; index++)
            {
                var inserted = await first.SendDirectMessageAsync(alice, bob, "client-" + index,
                    "message-" + index, DateTimeOffset.UnixEpoch.AddSeconds(index), default);
                Check(inserted.IsFriend && !inserted.Duplicate, "direct message insert did not commit as a friend");
            }
            var retry = await first.SendDirectMessageAsync(alice, bob, "client-200", "changed text", DateTimeOffset.UtcNow, default);
            Check(retry is { IsFriend: true, Duplicate: true, Message.Text: "message-200" },
                "direct message retry changed its original result");

            var restored = new PostgresSocialStore(dataSource);
            Check(await restored.AreFriendsAsync(bob, alice, default), "friendship did not survive a new store instance");
            var messages = await restored.GetDirectMessagesAsync(bob, alice, null, 50, default);
            Check(messages.Messages.Count == 50 && messages.Messages[0].Text == "message-200"
                && messages.Messages[^1].Text == "message-151", "private-message page was not newest-first");
            var older = await restored.GetDirectMessagesAsync(bob, alice, messages.NextBeforeMessageId, 50, default);
            Check(older.Messages.Count == 50 && older.Messages[0].Text == "message-150", "private-message cursor skipped or repeated rows");
            Check((await restored.ListFriendsAsync(bob, default)).Single().Unread == 200, "unread count did not reflect retained messages");
            await restored.MarkDirectMessagesReadAsync(bob, alice, default);
            Check((await new PostgresSocialStore(dataSource).ListFriendsAsync(bob, default)).Single().Unread == 0,
                "read marker did not survive a new store instance");
            Check(await restored.RemoveFriendAsync(alice, bob, default), "friendship removal failed");
            Check(!(await restored.SendDirectMessageAsync(alice, bob, "after-remove", "no", DateTimeOffset.UtcNow, default)).IsFriend,
                "removed friend was still allowed to message");
            Check((await restored.GetDirectMessagesAsync(bob, alice, null, 50, default)).Messages.Count == 50,
                "removing a friend deleted conversation history");
            Directory.CreateDirectory(output);
            await File.WriteAllTextAsync(Path.Combine(output, "receipt.json"), "{\"status\":\"SOCIAL_FRIENDS_MESSAGES_PASSED\"}\n");
        }
        finally
        {
            await using var cleanup = dataSource.CreateCommand("delete from direct_messages where player_id=any(@handles) or handle=any(@handles); delete from friend_requests where player_id=any(@handles) or handle=any(@handles); delete from friends where player_id=any(@handles) or handle=any(@handles); delete from player_identity where handle=any(@handles)");
            cleanup.Parameters.AddWithValue("handles", new[] { alice, bob, charlie });
            await cleanup.ExecuteNonQueryAsync();
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
