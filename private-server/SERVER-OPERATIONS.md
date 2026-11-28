# 坐椅子、邮件、公告与活动（local-sandbox-19）

## 坐椅子

坐椅子响应现在回传实际 SeatId；请求在房间线程完成成员校验、占座和状态更新后才回复，本人只收到一次带原 PacketId 的响应，其他房间成员收到同步。相同椅子的不同座位可以同时使用，同座位不能被两人占用。无效请求、过期连接和对旧座位的起身请求不会覆盖当前状态。正常离场及同 UID 替换连接清理占座；载具坐席沿用同样的处理链。

## 启动器可视化管理

双击仓库根目录的启动服务器.cmd，在新版启动器中操作：

- **发送邮件**：填写游戏 UID、发件人、标题、正文及有效天数；附件表格可添加物品 ID 和数量，空邮件无需附件。点击“预览并发送”核对后投递。发送成功或失败均在结果区域显示。结果不明时保留原投递编号重试；发送另一封时先点“生成新投递编号”。首次使用可点“启用邮件管理”，如服务尚未启用需正常关服再启动。
- **公告与活动 → 公告**：选择已有公告或新增，编辑标题、类型、排序、时间、正文多段、图片、跳转及弹窗选项。正文表格末行可新增一段。修改仅影响草稿。
- **公告与活动 → 活动**：从资源表选择合法活动 ID，设置启用及有效期。停用或删除后仍需发布才能关闭。部分资源没有名称，只能显示 ID 和 TextID；活动专属玩法仍受服务端实现范围限制。
- 时间字段使用 **Unix 秒**，0表示不限制；例如开始0、结束0表示不限时。有效期开始包含该秒、结束不包含该秒。可以先保持0做常驻内容。
- “保存草稿”只保存本地JSON；“校验内容”不发布；“校验并发布”确认后发布整份公告与活动配置，删除的条目会被撤下。已有正式配置发布前自动备份到 backups 目录。外部修改配置后需重新加载，先保存草稿以免丢失编辑。
- 高级 JSON 页可处理完整字段，修改后先“应用 JSON 到表单”。服务端会拒绝不认识的字段，表单不会静默丢弃它们。校验失败保留编辑，结果区域显示原因。

编译运行 Build-Launcher.ps1；若旧启动器打开，会生成候选程序，关闭旧窗口后再替换正式程序。关闭启动器保留服务器运行。运营功能隔离验证使用 [Test-Operations.ps1](Launcher/Test-Operations.ps1)，不接触真实数据库或发布目录。

## 管理入口

在仓库根目录使用 [Manage-Server.ps1](Manage-Server.ps1)。公告与活动操作只发布本机文件；邮件通过运行中服务的本机鉴权接口投递。示例内容不会自动发布或发送。

首次启用邮件管理：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\private-server\Manage-Server.ps1 -Action InitMail
```

脚本生成本机随机令牌，存入被 Git 忽略的 runtime-tools 目录。随后使用 [Start-Server.ps1](Start-Server.ps1) 启动新版服务；已有服务需正常关闭再启动。未配置令牌时邮件管理接口不注册。接口同时要求 TCP 来源为回环地址及至少32字符 Bearer 令牌，不信任转发 IP 请求头。

复制并编辑 [邮件示例](examples/mail.example.json)：填写游戏 UID、发件人、标题、正文、有效天数和 request_id。有效天数为1至365；附件格式为 `{"item_id": 配置物品ID, "num": 正整数}`。当前支持基础堆叠背包物品，不支持角色、装备实例及需额外状态变更的奖励。空附件列表可发送纯文字邮件。示例 UID 为0，必须编辑后才可发送。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\private-server\Manage-Server.ps1 -Action SendMail -InputFile 'C:\运营\mail.json'
```

`state=queued` 表示投递队列已持久化；在线玩家立即或在下次心跳收到通知，离线玩家下次登录收到。重试同一次发送必须使用同一 request_id：相同内容不重复投递，改收件人或内容会拒绝；新的邮件使用新ID。收件、已读、收藏、领取及批量删除保存在玩家存档；附件领取和背包增量同快照提交，重复领取不增发。收藏及未领取附件的邮件不被批量删除。邮件列表过滤过期邮件，过期附件不能领取。

## 公告与活动

复制并编辑 [公告活动示例](examples/server-content.example.json)。先检查再发布：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\private-server\Manage-Server.ps1 -Action CheckContent -InputFile 'C:\运营\content.json'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\private-server\Manage-Server.ps1 -Action PublishContent -InputFile 'C:\运营\content.json'
```

构建脚本会同时生成本机内容管理工具。发布校验成功才原子替换 Resources.DataPath 下的 ServerContent.json；失败保留原配置。优先读取该文件，不存在时兼容原 NoticeList.json。公告下次客户端查询生效，活动下次登录或心跳生效。

公告支持排序、标题、正文段落、图片/跳转、登录前后弹窗及红点等已有字段。`startTime`、`endTime` 使用 Unix 秒（不是毫秒），开始包含、结束不包含；0表示没有边界。到期公告自动从查询中过滤。空 notices 列表撤下公告。

活动示例：

```json
{"activityId": 12345, "enabled": true, "startTime": 0, "endTime": 0}
```

将对象放入 activities 数组，并把示例数字12345替换为实际有效ID。activityId 必须匹配本机 Resource/Excel/Activity.json 的 **ID** 列；不要填嵌套的 ActivityID。未开始、禁用和到期活动不会下发开放状态，曾开放后到期或撤下的活动会同步关闭；重复心跳不重复通知。空 activities 数组撤下本次运营配置开放的活动。

此处实现已有客户端活动的开放展示管理。每种活动专属的战斗、任务、兑换和领奖逻辑仍需单独实现，开放面板不代表全部活动玩法已支持。真实客户端的椅子动画、公告排版与活动面板仍需实际游玩确认。

## 验证和部署

回归测试使用临时 SQLite、内存玩家和合成配置，不投递真实邮件、不修改真实公告活动。累计补丁与独立测试由 [Build-Server.ps1](Build-Server.ps1) 验证；`-Stage` 生成候选服务端，正常关闭后由启动脚本安装。数据库新建邮件投递队列表，旧玩家没有 mail 字段时按空邮箱兼容。

2026-11-26 验证：全量 `go test ./... -count=1 -timeout 180s` 通过；累计补丁反向检查及干净基线应用检查通过；管理脚本语法和示例只读验证通过。确认游戏网关无在线连接后正常关服，备份原程序及数据库，再安装并启动 local-sandbox-19；HTTP、调度和游戏/日志TCP监听检查通过，邮件接口未鉴权请求返回401。未向真实玩家发送测试邮件，未发布示例公告活动。
