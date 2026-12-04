# r20 直连同屏调查状态

目标已在0.9.6实机验证：2026-12-05用户明确确认“看到了加上我一共4个人”，与本次SceneWire下发players=4一致。当前保留0.9.6为交付版本，不再扩大修复范围。代理未启动游戏、认证账号或修改已安装游戏/远端服务。

## 当前运行证据

2026-12-05 01:49:51本机MelonLoader日志确认加载0.9.5，SHA256 C34CC5CB5356FF96EF39007815E41A26C39561E679A03E83D057D23F4679A321。01:51:01 SceneWire收到scene=9999/channel=1/players=8，01:51:50加载Home_Day_001_Modify。没有恢复SceneDiagnostics快照。

此前仅检查MelonLoader日志不足。Unity日志位于C:/Users/86156/AppData/LocalLow/Inutan/开放空间/Player.log：

- 350–360：CarryItem.OnEnable重复家具ID 266，调用经过HomeSystem.Initialize和EnterCurrentSceneOver。暂不修改家具或服务端。
- 420–428：NullReferenceException位于CharacterModel.UpdateOtherFashion，调用经过PlayerModel.UpdateOtherPlayer / InitModel、PlayerSystem.AddPlayerEntity / OnSceneDataUpdate、EnterCurrentSceneOver。说明人物消息已进入客户端创建流程，服装处理异常是当前优先调查目标。

## 0.9.6修复候选

静态反汇编及真实interop元数据证据保存在scratch/FashionSchemaReadOnly/FINDINGS.md和signatures-evidence.txt。

- public Il2CppInutan.CharacterModel.UpdateOtherFashion(Il2CppPb.SceneCharacter)；原始native RVA0x1986B20。
- SceneCharacter.OutfitPreset字段偏移0x20，preset为空时正常返回。
- SceneCharacterOutfitPreset.HideInfo偏移0x48，0x1986F98读取后若null跳0x1986FFF抛异常。
- OutfitHideInfo仅两个bool HideOrn/HideBraid，默认false；无参ctor为ret，没有特殊非零初始化。
- CreateFashionModel在ID=0或配置缺失时正常返回null，缺染色消息也有处理分支，不会在本方法解引用其返回值。
- 其他可能空值仍包括null character/null Fashions字典；方法检查IFix patch ID0x11496，实际动态patch路径未验证。不能把HideInfo候选当已证实唯一根因。

新增SceneFashionCompatibility，限定OFSFDirect，在上述具体其他玩家服装消费者前，仅当preset存在而HideInfo缺失时补真实空消息。已有子消息、ID、染色均保留；不补整个preset，不跳过原方法，不吞原方法异常，不访问游戏系统singleton。原生入口继续经NativeHookGuard校验。日志只说明修复事件，最多3条，不输出人物/外观ID。独立SceneFashion.Verify验证18项，包括复现空子消息NRE、默认值、现有隐藏标志、幂等、真实interop签名和生产DLL无singleton getter；后端23项通过。0.9.6已通过下文所记实机同屏验收。

参考服务端app/upstream/utils/pb_create.py:189已执行sc.hide_info.CopyFrom(outfit.outfit_hide_info)，可能建立空消息存在性。因此本地参考源码不能证明实际远端一定发缺失消息。下次运行需要观察SceneFashion修复日志是否出现、原UpdateOtherFashion异常是否消失，及两位玩家是否在同场景同频道正常可见。

## 补充静态核查（不改交付版本）

scratch/SceneEntryReadOnly/FINDINGS.md补充确认：正常原生CharacterModel(false)路径调用InitOtherCharacterModel，在0x1986351–0x198635F初始化Fashions(+0x198)，可排除该正常构造路径遗漏字典初始化；IFix替换仍未核查。CarryItem历史重复key来自CarrySystem携带物注册字典，并非fashion字典。Unity回调边界可能捕获OnEnable异常，不以该历史栈断言整个入场中断。用户同屏成功后停止扩大调查，不增加家具补丁。

## 已排除或尚未证实的方向

r20标签v1.1.12-r20，提交eeced054f3bc9d6108ffd12924a85e8e7dbad0a2。PlayerSystem登录前初始化和渠道登录已对齐；TLS桥原字节转发，附近聊天按频道订阅，不能替代场景同屏证据。

原版资源MD5校验通过，Scene表主题11与46舞台AssetPath一致；服务器活动theme=11与本地日期选择不同，但这不是network scene_id不同的证明。未修改资源/日期/主题。未发现明确隐藏他人保存项；GM命令枚举不等于真实保存键或可用修复，不使用强制showOtherPlayer命令。

0.9.4启动快照调用Instance可能提前初始化系统，已撤回；0.9.5生命周期完全移除且生产编译排除SceneDiagnostics。即使_Instance只读backing field，interop静态构造仍可能初始化native class，不能简单换getter。

## 0.9.6实机验收

- 安装哈希AD73E19FD88FCA68EEB0F72E1583C7A1FD2FAC35487DA75D4ADBE27E2677B941，与交付DLL一致。
- MelonLoader 02:17:08：Other-player fashion compatibility installed；02:18:08：scene=9999/channel=1/players=4；02:18:59：Home_Day_001_Modify。
- 本轮日志检索未发现UpdateOtherFashion/EnterCurrentSceneOver空引用或CarryItem重复ID异常，也未记录SceneFashion补全事件。未触发补全意味着不能断言本轮是该补全逻辑消除了故障。
- 用户亲自确认“看到了加上我一共4个人”。网络名单与屏幕结果一致，完成本次插件直连同屏目标。保留已有修复与回归，不另交付未经需要的后续版本。

验收范围为此版本此次运行的同屏恢复；不将全部历史异常或HideInfo唯一根因视为已经证明。
