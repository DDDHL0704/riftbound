# ADR 0008：开发环境从旧对局续开

试玩时后端升级会让旧对局无法按原规则程序集恢复。开发环境提供“续开”时，从旧局最新的 `state_snapshots` 复制完整服务端状态到新房间，给新房间写一条恢复基线。旧房间的事件、命令和快照不改。新房间沿用手牌、牌库顺序、场面、分数、回合、阶段和随机数位置，后续事件从新房间自己的日志开始记录。

`SeedScenario` 只负责从代码内置的测试场景造局面，不能导入任意对局的隐藏状态，也不能作为新局的恢复起点，所以续开直接读取快照。读不成当前 `MatchState` 时返回 `SNAPSHOT_INCOMPATIBLE`，不猜测字段含义。

接口只在 `Development` 环境开放，生产环境返回 404。需要配置 PostgreSQL 存档。

`GET /dev/players/{playerId}/unfinished-matches` 列出该玩家参与的未结束对局。每项包含 `roomId`、`status`、`updatedAt`、`players`（玩家和座位）、`canResume` 和 `resumeError`。页面仅在 `canResume` 为 `true` 时显示续开按钮。快照缺失或结构不兼容时按钮关闭，并通过 `resumeError` 返回 `SNAPSHOT_MISSING` 或 `SNAPSHOT_INCOMPATIBLE`。

`POST /dev/matches/{roomId}/resume` 的 JSON 参数是 `{ "playerId": "dhl" }`。只有旧局参与者可以发起。成功返回 `roomId`（新房间号）、`sourceRoomId` 和发起玩家的 `playerSession`，网页随后用 `playerSession` 的座位与重连令牌连接新房间。另一名原参与者加入新房间时会取得自己的新重连令牌。房间相关的提示 ID 会按新房间重新生成，网页提交时要使用新提示里的 `promptId` 和 `snapshotTick`。

错误响应包含 `errorCode` 和 `message`。`PLAYER_ID_REQUIRED` 表示没有玩家名，HTTP 400。`NOT_A_PARTICIPANT` 表示发起者不在旧房间，HTTP 403。`MATCH_NOT_FOUND` 表示旧房间不存在或已结束，HTTP 404。`SNAPSHOT_MISSING` 和 `SNAPSHOT_INCOMPATIBLE` 表示快照不可用，HTTP 409。`PERSISTENCE_UNAVAILABLE` 表示没有配置 PostgreSQL，HTTP 503。

续开会生成新房间，不复制旧房间的历史，也不尝试迁移旧事件。新快照会写入当前构建的规则指纹，作为新房恢复和重放的起点。所有 API 都只返回房间摘要，不返回牌局状态或对手隐藏信息。
