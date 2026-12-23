# 斗地主服务端离线验证

运行：

```powershell
dotnet run --project tools/DoudizhuVerification/DoudizhuVerification.csproj -c Release
```

该项目直接编译服务器、协议与流量日志源码，使用真实 `ClientSession` 出站队列和真实 `ChannelRoom`，不启动监听端口、不依赖游戏进程。规则测试采用独立构造的牌型；发牌和完整回合使用生产随机洗牌。

覆盖内容：全部主要牌型与长度/主牌比较、炸弹/王炸、飞机单翅与对翅、四带两单/两对、非法牌和非法请求的原子性；三人发牌及竞叫、全不叫重发、30 秒超时、地主/农民获胜；逐连接私牌、同频道局外/其他局访问拒绝、无主动目录泄露；两桌交错完整打完；退出和断线、等待房主转移、旧局 60 秒回收不影响新局、blocks 默认行为和事件目录隔离。

公开元数据仅包括等待中的斗地主房间。成员快照把自己的 `hand` 放在 `arcade.ddz`，其他玩家仅暴露人数、头像和剩余牌数。竞叫结束前底牌不可见，竞叫期间取消也不会公开底牌。洗牌使用系统加密随机数且快照不含种子。

原消失方块回归另外运行：

```powershell
dotnet run --project tools/ArcadeRoomsVerification/Verify.csproj -c Release
dotnet run --project tools/ArcadeProtocolVerification/ArcadeProtocolVerification.csproj -c Release
```
