# Re:World v1 公共契约

## 事件和时间

[JSON schema](reality-event.v1.schema.json)定义事件信封与按类型变化的必填 payload，[共享测试向量](fixtures/reality-events.v1.json)是模拟输入。Kotlin 和 Unity 使用相同向量验证 ID、序列号、enum、时间、事件和错误码。字段名区分大小写，enum 是明确的 wire 字符串。允许附加字段。UUID 使用小写带连字符，序号是正的有符号 64 位整数，由持久事件库按模式单调分配。UTC 用 RFC3339 的 Z 写法，毫秒或亚秒可省略。gameDate 是会话按保存时区计算的 YYYY-MM-DD，由生产端确定。离线回放时保留原日期。

- ACTIVITY_CHECKPOINT 的 activeSeconds 为该 sessionId 与 gameDate 下的累计有效秒数。重复事件以 eventId 去重，累计值按上界更新。
- DISCOVERY_CONFIRMED 的 classificationScore 取 0～1。duplicateStatus 采用 UNIQUE、SUSPECTED、EXACT。普通模式始终按原始拍摄日期消耗其配额；GPS 不可用时 regionId 可省略或为 null。photoRef 为 private/discoveries 下的一个应用私有引用。
- 地理格 ID 为 grid-v1:x:y，整数索引来自 WP04 的稳定格网；虚拟 tileCoord 是对象 {x,z}，零起点，与 GPS 无关。
- 原生持久化事件成功后才可供 Unity 读取。Unity 提交游戏存档后才 ack；ack 重试需幂等。NORMAL / DEBUG 各有独立队列和存档。

## JNI 与 C# provider

Android 静态调用 edu.dku.reworld.reality.NativeBridge.request(operation, argumentsJson)，Unity IRealityProvider.Request 使用相同 operation。统一响应含 code、message、data，data 为对象或 null。仅 OK 表示成功。错误包括 INVALID_FIELD、UNSUPPORTED_VERSION、UNKNOWN_OPERATION、NOT_IMPLEMENTED、INVALID_STATE、NATIVE_UNAVAILABLE、INVALID_RESPONSE、INTERNAL_ERROR。后续原生行为沿用 PERMISSION_DENIED、CANCELED、BUSY、NO_CANDIDATE、PENDING_CONFIRMATION、STORAGE_ERROR。暂未实现的正式操作返回 NOT_IMPLEMENTED。

| operation | 请求 args | 成功 data |
|---|---|---|
| initialize | schemaVersion、mode | provider、mode |
| getCapabilities | 空 | provider、eventSchemaVersion、captureAvailable、eventStoreAvailable |
| requestPermissions | permissions 字符串数组 | 请求已受理的状态或后续查询结果 |
| beginVerificationCapture / captureDiscovery | 空 | captureId，结果通过后续状态或事件读取 |
| startSession | verificationId | sessionId |
| pauseSession / resumeSession / endSession | sessionId | sessionId |
| confirmCandidate | captureId、essence | captureId |
| cancelCapture | captureId | captureId |
| getSessionSnapshot | 空 | snapshot |
| getVisitedRegions | 可选 bounds {minX,minY,maxX,maxY} | snapshot |
| getDiscoveryRecords | limit（1～128）、可选 cursor | records、nextCursor |
| readPendingEvents | limit（1～128） | events，按 sequence 升序 |
| ackEvents | ids 字符串数组 | 空 |
| getDiagnostics | 空 | snapshot |

初始化普通 Android 玩家通过真实 AAR，Editor 可显式初始化 DEBUG Provider。Mock 只保留 DEBUG 向量。WP02 已接入 SQLite 持久队列、读取与确认。初始化可立即返回 OK，存储打开期间读事件返回 BUSY。ACK 首次提交或提交中返回 BUSY；调用方以相同 ids 重试直到 OK，事务失败则返回 STORAGE_ERROR。诊断的 eventStoreAvailable 在存储可用后为 true。WP03 接入相机，WP04 接入实际会话和定位。发现请求要求当前会话为 ACTIVE，且前台服务已就绪。

## 查询、状态和资产接入协议

下列为包间 wire 字段，已存在的事件和 JNI 信封见代码。除明确为空或可选者外字段必填。枚举精确匹配以下值。

| 数据 | v1 字段约定 |
|---|---|
| SessionSnapshot | sessionId（无会话为 null）、mode、state（IDLE/VERIFYING/ACTIVE/PAUSED/ENDING/ENDED/FAILED）、activeSeconds、verificationStatus（NONE/MODEL_SUPPORTED/USER_CONFIRMED）、locationQuality（UNAVAILABLE/WEAK/GOOD）、reason（无为 null） |
| RegionRecord | regionId、gridVersion、x、y、firstVisitedAtUtc、lastVisitedAtUtc、visitCount（进入次数）、可选 sessionId |
| RegionSnapshot | gridVersion、currentRegionId（无为 null）、records、totalVisited、newRegionsThisSession |
| DiscoveryRecord | captureId、sessionId、mode、gameDate、occurredAtUtc、photoRef（删除后为 null）、primaryEssence、candidates（essence/score）、contextTags、duplicateStatus、classificationScore、regionId（可空）；有可用位置时用 regionId 与可选 accuracyMeters 向外传递 |
| GameState | schemaVersion、mode、revision、balance（vitality、land、以 Essence 命名的 essence 表）、dailyTasks、unlockedBlueprintIds、pinnedBlueprintIds、world、inventory、saveStatus（IDLE/PENDING/SAVED/FAILED） |
| GameCommand / CommandResult | commandId、type、expectedRevision、payload；结果含 code、revision、saveStatus、可选 message。余额、放置、库存和消费事件 ID 在同一状态提交。 |
| AssetDefinition | 见 Config/assets.json。统一 assetId、blueprintId、费用、collection、rarity、availability、footprint、compatibleTerrain、tags。 |
| AssetVisualRegistry | assetId、prefab 引用、thumbnail 引用、footprint、pivot、可选 effectId。WP06 输出 Unity 资源引用，逻辑目录由 WP05 维护。 |
| HabitatState / HabitatAchievement | state 有 ruleId、anchorPlacementId、bounds、active、可选 effectId；achievement 另存 ruleId、firstActivatedAtUtc、mode。 |
| DiagnosticsSnapshot | workers 数组含 name、threadId、state、queueDepth、queueCapacity、lastDurationMs、lastError、可选 errorCount；另有 saveRevision、可选 fps。errorCount 为当前运行时内每个 Worker 任务的累计异常次数，排除取消、正常中断及未受理的提交。不可取得的测量值用 null。 |

蓝图 ID 目前与 assetId 一致。tileSizeMeters 为 Unity 世界 1 单位，资产 pivot 位于锚点格中心地面。多格 footprint 的 width/depth 分别沿 +X/+Z，旋转由 WP07 按占地契约统一转换。配置窗口影响解锁证据归属，已解锁资格永久有效。WP01 为带歧义的木屋、节日之树、冬日仙境选择较小的占地基线。正式施工前 WP06/07 共用同一合同。

### WP03 视觉操作扩展

- `getCaptureStatus` 接受 `captureId`，返回 state、mode、candidates、可用的 raw labels、环境证据和结果。`MATCH`／`PENDING_CONFIRMATION` 只接受返回的候选；`confirmCandidate` 的 OK 表示已受理，最终以 `CONFIRMED` 为准。
- `confirmOutdoor` 接受 `captureId`，仅处理两次不确定场景后的 `OUTDOOR_CONFIRMATION`。`VERIFIED` 包含一次性 `verificationId` 与 `verificationStatus`，由 `VisionCoordinator.consumeVerification` 提供给 WP04。
- `deleteDiscoveryMedia` 接受 `captureId`。与 `getDiscoveryRecords` 一样，BUSY 后用同一参数轮询。删除后仍可看到记录，photoRef 为 null，保留去重键。
- 真机独立测试包的 DEBUG 会话和媒体用于验收。正常 Unity Player 沿用 ACTIVE 会话门控。

### WP04 会话与格网扩展

- `startSession` 用 WP03 的 `verificationId`，应从可见的前台页面发起。使用 `requestPermissions` 的 `LOCATION` 请求精确定位。若 `preciseLocationGranted` 为 false，请在系统授权界面完成操作，并在返回后重新查询。
- 会话控制和视口请求可能返回 `BUSY`，使用原操作和同一组参数轮询。会话控制成功结果附 `state`；ACTIVE 且 `serviceReady=true` 表示服务已就绪，可以计时和发起发现。
- `SessionSnapshot` 增加 `currentRegionId`、`newRegionsThisSession`、`serviceReady` 及结束后的 `summary`。摘要含全会话 `activeSeconds`、`newRegions`、`endedAtUtc`。
- `getVisitedRegions` 的整数视口上下界均包含边缘。每次最多返回 512 条，`hasMoreWithinBounds=true` 时应分块查询。全局 `totalVisited` 与视口大小无关。
- `REGION_DISCOVERED` 按格 ID 发首次事件；回访更新格记录。 `ACTIVITY_CHECKPOINT` 继续使用既定的按会话和日期累计语义。

### WP05 游戏状态与建造事务

- Unity 从 `RealityBootstrap.Game` 读取 `GameEngine`。 `Snapshot()` 返回独立副本，含持久 revision、saveStatus、固定时区、当前日期、每日累计时间、余额、世界地块、摆放和库存。蓝图详情分别提供未解锁的条件缺口、已解锁后的资源缺口和视觉可用性。
- `GameCommand` 使用小写带连字符的 UUID、type、expectedRevision 及 payload。提交后的 PENDING 代表仍在写盘，用 `LastCommandId` 和 `LastCommandResult` 读取完成结果。已提交同 ID 的重试返回 REPLAY，过期 revision 返回 STALE_REVISION。
- `BUILD`／`REDEPLOY` 接受 assetId、x、z 及可选 quarterTurns。新摆放用 commandId 作为 placementId。`MOVE` 接受 placementId、x、z，`ROTATE` 使用 placementId 和 quarterTurns，`REMOVE` 将物件移至库存。`EXPAND`、`TERRAFORM` 用 x/z，改地形另传 terrain。`PIN`／`UNPIN` 用 blueprintId；`RECORD_HABITAT` 用 ruleId。
- WP07 的 `IWorldRules` 注册可渲染资产并校验草稿中的空间或生态条件。放置成功后由 WP07 根据已保存的世界渲染。一次事务写入余额、世界、库存、日计数和已消费事件，保存完成才确认 Native 事件。普通模式遇到序号缺口会停在该事件。

### WP06 视觉注册表

Unity 的视觉入口为 `Assets/GeneratedAssets/Art/AssetVisualRegistry.asset`。按逻辑 ID 查询 `FindAsset(assetId)` 得到 Prefab、缩略图 Sprite、整数占地、地面 pivot 和可选 effectId。 `FindTerrain(id)` 提供地形外观，`FindIcon(id)` 提供资源 Sprite。 `FindEffect(id)` 提供局部特效 Prefab、活动边界和实例建议上限。

对象原点落在锚点地面，矩形占地沿 +X/+Z。Prefab 的触发型选择框供点选。WP07 使用逻辑占地做校验，并负责局部效果启用和回收；霜地样板是外观变体。

### WP07 沙盘控制与局部生态

- 主场景的 `WorldRuntime` 提供 `SetVisible`、`Controller` 及 `IslandCamera`。界面层可用 `BlocksPointer` 注册额外输入拦截，并用控制器的 PreviewCode、Feedback、LastFinished 与 Habitats 显示操作结果。
- WP07 生成的占地预览使用 `GameEngine.PreviewWorld` 校验草稿。确认调用既有提交接口，成功保存后增量刷新镜头中的地形与物件。多格 Prefab 以逻辑占地为基准修正视觉旋转锚点。
- `IWorldAchievements` 可从候选布局提供达到条件的生态 ID。WP05 在同一次保存事务持久化首次成就，WP07 以当前布局提供活动生态和有边界的局部效果。


### WP08 收益显示

- Unity 已提交快照可带 captureRewards，按 captureId 查询 essence、amount、land、duplicateStatus。相机和 Journal 从同一份已保存结果显示收益。
- sessionRewards 按 sessionId 汇总 vitality、land、essence、discoveries 和新增的 blueprints。活动、首次格与有效采集产生的增量归属到触发该结算的事件会话。
- 旧 v1 游戏存档可缺少这两个字典，加载时初始化为空。原先已消费的采集只有历史记录时，界面显示收益明细不可用。SQLite、事件和 JNI 仍使用既有合同。
