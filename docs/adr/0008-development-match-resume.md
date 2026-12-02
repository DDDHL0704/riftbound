# ADR 0008：开发环境从旧对局续开

试玩时后端升级会让旧对局无法按原规则程序集恢复。开发环境提供“续开”时，从旧局最新的 `state_snapshots` 复制完整服务端状态到新房间，给新房间写一条恢复基线。续开时只读取旧房间，等新房间可用后再清理原局。新房间沿用手牌、牌库顺序、场面、分数、回合、阶段和随机数位置，后续事件从新房间自己的日志开始记录。

`SeedScenario` 只负责从代码内置的测试场景造局面，不能导入任意对局的隐藏状态，也不能作为新局的恢复起点，所以续开直接读取快照。读不成当前 `MatchState` 时返回 `SNAPSHOT_INCOMPATIBLE`，不猜测字段含义。

接口只在 `Development` 环境开放，生产环境返回 404。需要配置 PostgreSQL 存档。三个 HTTP 请求都发送 `Authorization: Bearer <playerKey>`，沿用网页登录已登记的玩家密钥。

`GET /dev/players/{playerId}/unfinished-matches` 列出该玩家参与的未结束对局。每项包含 `roomId`、`status`、`updatedAt`、`players`（玩家和座位）、`canResume` 、`resumeError` 和 `canRecoverDirectly`。当 `canRecoverDirectly` 为 `true` 且浏览器保存了该房的重连令牌，页面用 SignalR `Reconnect` 返回原房。`canResume` 为 `true` 时可以从快照另开房间。快照缺失或结构不兼容时按钮关闭，并通过 `resumeError` 返回 `SNAPSHOT_MISSING` 或 `SNAPSHOT_INCOMPATIBLE`。

`POST /dev/matches/{roomId}/resume` 的 JSON 参数是 `{ "playerId": "dhl" }`。只有旧局参与者可以发起。成功返回 `roomId`（新房间号）、`sourceRoomId` 和发起玩家的 `playerSession`，网页随后调用 `Reconnect(roomId, playerId, playerSession.reconnectToken)` 并保存 `Joined` 返回的新令牌。另一名原参与者加入新房间时会取得自己的新重连令牌。房间相关的提示 ID 会按新房间重新生成，网页提交时要使用新提示里的 `promptId` 和 `snapshotTick`。

错误响应包含 `errorCode` 和 `message`。`PLAYER_ID_REQUIRED` 表示没有玩家名，HTTP 400。`AUTHENTICATION_REQUIRED` 表示玩家凭证缺失或不匹配，HTTP 401。`NOT_A_PARTICIPANT` 表示发起者不在旧房间，HTTP 403。`MATCH_NOT_FOUND` 表示旧房间不存在或已结束，HTTP 404。`SNAPSHOT_MISSING` 和 `SNAPSHOT_INCOMPATIBLE` 表示快照不可用，HTTP 409。`PERSISTENCE_UNAVAILABLE` 表示没有配置 PostgreSQL，HTTP 503。

续开会生成新房间，不复制旧房间的历史，也不尝试迁移旧事件。新快照会写入当前构建的规则指纹，作为新房恢复和重放的起点。所有 API 都只返回房间摘要，不返回牌局状态或对手隐藏信息。


## 清理未完成的对局

配置了 PostgreSQL 的开发服启动后清理一次，之后每小时清理一次。没人继续玩的空房（`SEATING`，最多一人入座）超过一小时就清掉。所有未完成对局超过三天没更新也会清掉。对旧构建的对局，只有所有参与者都遇到 `SNAPSHOT_MISSING` 或 `SNAPSHOT_INCOMPATIBLE` 时才会提前清掉。如果还能用原卡池开现开房，保留到三天期限或手动移除。续开成功后立即尝试清掉原局，清理失败时新房仍可用。

已结束或已有战绩的对局会保留。房里还有玩家连着时先跳过。离线房间会从内存移出，再从数据库删除对局和附属记录。只保留已删除的房间号，避免旧邀请在重启后用原号开出空房。

参与者可以用 `POST /dev/matches/{roomId}/remove` 移除未完成的对局。发送和续开相同的 Bearer 凭证以及 JSON `{ "playerId": "dhl" }`。成功返回 HTTP 204，双方的列表随即都看不到这局。错误仍用 `errorCode` 和 `message`。

- 401 `AUTHENTICATION_REQUIRED` 表示玩家凭证缺失或不匹配。
- 403 `NOT_A_PARTICIPANT` 表示发起者不在对局中。
- 404 `MATCH_NOT_FOUND` 表示找不到未完成的对局，包括已经结束或已有战绩的房间。
- 409 `MATCH_IN_USE` 表示仍有玩家连在房间里。
