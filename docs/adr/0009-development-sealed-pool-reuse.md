# ADR 0009 开发现开房复用卡池

在 `Development` 环境，登录后调用 SignalR 的 `CreatePublicMatchWithOptions(playerId, options)`。传入 `format: "sealed"`、`reuseSealedPoolsFromRoomId`、旧房的 `setCode` 或有序 `packs`，以及新房的 `bestOf`（1 或 3）。带入已组好的卡组时，沿用旧房的局制，以便沿用相同的战场数量要求。

旧房须有两位玩家和两份完整卡池。服务端从 PostgreSQL 中读取最新快照，已结束的现开房也可以用。发起者和加入新房的对手都必须是旧房参与者。按玩家身份分配原来的卡包和卡牌。打完后改过账号名的，按座位找回原卡池，新房里记现在的名字，旧房不变。双方继续使用各自的 `Snapshot.sealedPool`。客户端可以照常用 `CHOOSE_PLAY_ORDER`、`SUBMIT_DECK` 和 `READY` 开局。新房使用新随机种子选首局先后手决定者并洗牌。

成功时仍返回 `{ match, playerSession }`，并发送 `Joined`、`Snapshot` 和 `Prompt`。邀请对手时使用新房号。公开房间列表和返回结果只带普通建房字段。

失败时调用返回 `null`，SignalR 的 `Error.payload` 提供 `code` 和 `message`。

- `INVALID_PAYLOAD` 表示建房参数无效，例如构筑房提交复用参数。
- `AUTHENTICATION_REQUIRED` 和 `IDENTITY_MISMATCH` 表示需要登录或登录身份与请求不同。
- `SEALED_POOL_REUSE_DEVELOPMENT_ONLY` 表示当前环境没有开放卡池复用。
- `SEALED_POOL_SOURCE_UNAVAILABLE` 表示服务端没有配置 PostgreSQL 存档。
- `SEALED_POOL_SOURCE_INVALID` 表示旧房没有可读取的完整卡池，或新房的卡包配置与旧房不同。
- `SEALED_POOL_REUSE_NOT_ALLOWED` 表示发起者或加入者没有参加旧房。

新房把原卡池记在自己的服务端房间配置里。新房重启后从自己的配置和日志恢复，后续回放也从该配置分配卡池。
