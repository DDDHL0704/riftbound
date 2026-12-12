using Npgsql;
using Riftbound.Engine;
using Riftbound.Persistence;

internal static class SocialStoreSqlAcceptance
{
    public static async Task RunAsync(NpgsqlDataSource dataSource, string output)
    {
        var suffix = Guid.NewGuid().ToString("N");
        var alice = "social--" + suffix;
        var bob = "social-😀-" + suffix;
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
            var restored = new PostgresSocialStore(dataSource);
            Check(await first.RequestFriendAsync(alice, bob, DateTimeOffset.UnixEpoch, default) == FriendRequestResult.Added,
                "friend request was not stored");
            Check(await first.RequestFriendAsync(alice, bob, DateTimeOffset.UnixEpoch, default) == FriendRequestResult.AlreadyPending,
                "duplicate friend request was not idempotent");
            var pending = await restored.ListFriendRequestsAsync(bob, default);
            Check(pending.Incoming.Count == 1 && pending.Incoming[0].Handle == alice,
                "friend request did not survive a new store instance");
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

            await CheckConcurrentFriendResponseAsync(dataSource, first, alice, charlie);

            long? firstMessageId = null;
            for (var index = 0; index < 201; index++)
            {
                var inserted = await first.SendDirectMessageAsync(alice, bob, "client-" + index,
                    () => "message-" + index, DateTimeOffset.UnixEpoch.AddSeconds(index), default);
                Check(inserted is { MessageId: not null, Message: not null }, "direct message did not commit");
                firstMessageId ??= inserted.MessageId;
            }

            Check(await restored.AreFriendsAsync(bob, alice, default), "Unicode friendship did not survive a new store instance");
            var retry = await restored.SendDirectMessageAsync(alice, bob, "client-0",
                () => throw new InvalidOperationException("A committed retry must skip validation."), DateTimeOffset.UnixEpoch, default);
            Check(retry.MessageId == firstMessageId && retry.Message is null, "trimmed message lost its original receipt");
            var trimmed = await restored.GetDirectMessagesAsync(bob, alice, firstMessageId + 1, 50, default);
            Check(trimmed.Messages.Count == 0, "the oldest message was retained past the 200 message cap");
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
            Check(!await restored.RemoveFriendAsync(alice, bob, default), "repeated removal changed the friendship again");
            Check((await restored.SendDirectMessageAsync(alice, bob, "after-remove", () => "no", DateTimeOffset.UtcNow, default)).NotFriends,
                "removed friend was still allowed to message");
            Check((await restored.GetDirectMessagesAsync(bob, alice, null, 50, default)).Messages.Count == 50,
                "removing a friend deleted conversation history");
            await CheckConcurrentSendsAsync(dataSource, first, alice, charlie);

            Directory.CreateDirectory(output);
            await File.WriteAllTextAsync(Path.Combine(output, "receipt.json"), "{\"status\":\"SOCIAL_FRIENDS_MESSAGES_PASSED\"}\n");
        }
        finally
        {
            await using var cleanup = dataSource.CreateCommand("""
                delete from direct_message_receipts where player_id=any(@handles) or handle=any(@handles);
                delete from direct_messages where player_id=any(@handles) or handle=any(@handles);
                delete from friend_requests where player_id=any(@handles) or handle=any(@handles);
                delete from friends where player_id=any(@handles) or handle=any(@handles);
                delete from player_identity where handle=any(@handles)
                """);
            cleanup.Parameters.AddWithValue("handles", new[] { alice, bob, charlie });
            await cleanup.ExecuteNonQueryAsync();
        }
    }

    private static async Task CheckConcurrentFriendResponseAsync(NpgsqlDataSource dataSource, ISocialStore first,
        string requester, string recipient)
    {
        await first.RequestFriendAsync(requester, recipient, DateTimeOffset.UnixEpoch, default);
        var second = new PostgresSocialStore(dataSource);
        await using var connection = await dataSource.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var lockPair = new NpgsqlCommand(
            "select pg_advisory_xact_lock(hashtextextended(@pair, 0))", connection, transaction);
        AddLockKey(lockPair, requester, recipient);
        await lockPair.ExecuteNonQueryAsync();
        var response = first.RespondFriendAsync(recipient, requester, true, default).AsTask();
        try
        {
            await WaitForPairLockAsync(dataSource, requester, recipient, response);
        }
        finally
        {
            await transaction.RollbackAsync();
        }
        var retry = second.RequestFriendAsync(requester, recipient, DateTimeOffset.UnixEpoch, default).AsTask();
        await Task.WhenAll(response, retry);
        Check(response.Result == FriendResponseResult.Accepted
            && retry.Result is FriendRequestResult.AlreadyPending or FriendRequestResult.AlreadyExists,
            "concurrent request and accept did not converge");
        Check((await second.ListFriendRequestsAsync(recipient, default)).Incoming.Count == 0
            && await second.RespondFriendAsync(recipient, requester, true, default) == FriendResponseResult.AlreadyFriends,
            "concurrent accept left an incoming request or changed a successful response on retry");
    }

    private static async Task CheckConcurrentSendsAsync(NpgsqlDataSource dataSource, ISocialStore first,
        string sender, string recipient)
    {
        var second = new PostgresSocialStore(dataSource);
        var sends = await Task.WhenAll(
            first.SendDirectMessageAsync(sender, recipient, "same-id", () => "one", DateTimeOffset.UnixEpoch, default).AsTask(),
            second.SendDirectMessageAsync(sender, recipient, "same-id", () => "two", DateTimeOffset.UnixEpoch, default).AsTask());
        Check(sends[0].MessageId is not null && sends[0].MessageId == sends[1].MessageId
            && sends.Count(send => send.Message is not null) == 1, "concurrent retry committed more than one message");

        // Keep the send inside its pair lock while a second connection attempts
        // removal. The removal may commit only after the send has finished.
        var preparing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var send = Task.Run(async () => await first.SendDirectMessageAsync(sender, recipient, "while-removing", () =>
        {
            preparing.SetResult();
            release.Task.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
            return "before removal";
        }, DateTimeOffset.UnixEpoch, default));
        await preparing.Task.WaitAsync(TimeSpan.FromSeconds(15));
        var remove = second.RemoveFriendAsync(recipient, sender, default).AsTask();
        try
        {
            await WaitForPairLockAsync(dataSource, sender, recipient, remove);
        }
        finally
        {
            release.SetResult();
        }
        Check((await send).Message is not null && await remove, "send and removal did not commit in pair lock order");
        Check((await second.SendDirectMessageAsync(sender, recipient, "after-removal", () => "no",
            DateTimeOffset.UnixEpoch, default)).NotFriends, "send after concurrent removal was accepted");
    }

    private static async Task WaitForPairLockAsync(NpgsqlDataSource dataSource, string sender, string recipient, Task operation)
    {
        await using var command = dataSource.CreateCommand("""
            select exists (
                select 1 from pg_locks
                where locktype = 'advisory' and not granted and objsubid = 1
                  and (classid::bigint << 32 | objid::bigint) = hashtextextended(@pair, 0)
            )
            """);
        AddLockKey(command, sender, recipient);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!operation.IsCompleted)
        {
            if (await command.ExecuteScalarAsync(timeout.Token) is true) return;
            await Task.Delay(20, timeout.Token);
        }
        throw new InvalidOperationException("The social operation did not wait for the pair transaction lock.");
    }

    private static void AddLockKey(NpgsqlCommand command, string first, string second)
    {
        var pair = SocialPair.Ordered(first, second);
        command.Parameters.AddWithValue("pair", System.Text.Json.JsonSerializer.Serialize(new[] { pair.First, pair.Second }));
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
