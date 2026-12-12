# 原生附近互动接口只读检查

检查对象：当前仓库 libs/Assembly-CSharp.dll 的 IL2CPP 托管包装元数据。未运行游戏注入，未改生产源码。

## 可直接编译的方案

CompileProbe.cs 提供两条路线；执行 `dotnet build tools/InteractionInspection/CompileProbe.csproj -c Release --nologo` 成功，0警告0错误。

推荐 Direct：自身管理距离/当前场景，在进入附近范围时构造数据并调用 `Il2Cpp.UIMainManager.OpenInteractionButtons(UIMainDefine.InteractionButtonsData)`；离开/卸载时调用 `CloseInteractionButtons(int id)`，id来自目标GameObject.GetInstanceID()。这条路线直接进入原生主UI互动按钮栈；无须注册新的IL2CPP MonoBehaviour，无须使用UIInteractiveFeatureManager（后者是不同面板）。

真实数据字段（托管包装表现为属性）：

- InteractionButtonsData：int KeyID；Il2CppSystem.Object KeyParameter；int Priority；Il2CppSystem.Collections.Generic.List<InteractionButtonsData.ButtonProperty> Buttons；Release()/ReleaseButtons()。
- ButtonProperty：UI_Main_Define.eInteractionType ButtonType；bool isMainButton/isLongPress/isLock；string ButtonText；Callback<Il2CppSystem.Object> OnHoldDownCallback/OnHoldUpCallback/OnClickCallback；Il2CppSystem.Object OnHoldDownParameter/OnHoldUpParameter/OnClickParameter。
- 回调转换已经真实编译：DelegateSupport.ConvertDelegate<Callback<Il2CppSystem.Object>>(new System.Action<Il2CppSystem.Object>(p => managedCallback()))。

调用方应保活data、callback，所有Unity与UI调用放主线程。按钮关闭由KeyID定向完成，避免调用会关闭其他互动的单按钮CloseInteractionButton()。库中Release()所有权规则未由原生实现验证，关闭后不要先行重复Release原生栈可能持有的数据。图标ButtonType的枚举值0..24可见，但名字已被生成器破坏为重复EnumValueAsmResolver...，无法据名字精确说哪个是座椅图标；可从现场ChairController.buttons采样原生ButtonType，或根据信息选择配置值，不能冒称某数字是座椅图标。

## 与座椅同路的原生触发组件

`Il2CppInutan.UnitInteractionButton : Il2Cpp.UnitInteraction : Il2Cpp.MonoTriggerBehaviour` 可用GameObject.AddComponent<UnitInteractionButton>()，编译成功。附Collider并设isTrigger，组件字段：

- UnitInteraction：Collider field_Public_Collider_0；eTriggerFilter field_Public_eTriggerFilter_0（Player=1，Servant=2，Monster=4，None=0）；Condition _ConditionFilterFunc；float EventSucceedDelay；两个语义未知bool字段；UnityEvent _CallWhenSucceed；Callback<Unit,Collider> OnSucceedEvent。
- UnitInteractionButton：int Priority；List<UnitInteractionButton.ButtonProperty> field_Public_List_1_ButtonProperty_0；Action OnPreOpenButtons；interactionUnit；buttonsData。
- ButtonProperty：bool isMainButton；string ButtonName；eInteractionType ButtonType；eTriggerType TriggerType（None=0、Click=1、Press=2、Release=3）；float TriggerHoldingTime；UnityEvent CallWhenSucceed/CallWhenHoldDown/CallWhenHoldUp；StartEmotionID/StopEmotionID/FinishEmotionID；StartAnime/StopAnime/FinishAnime；GameObject AnimeTarget。
- 生命周期：Awake()、OnTriggerEnter/Exit(Collider)、OnEnter/Exit(Collider)、OpenButtons()、UpdateButtons()、OnClick(Il2CppSystem.Object)、DoSucceed(Il2CppSystem.Object)。

`Il2CppInutan.ChairController`确有`UnitInteractionButton`字段、`List<UnitInteractionButton.ButtonProperty> buttons`，并公开`CreateButton(string text, UI_Main_Define.eInteractionType type, UnityEngine.Events.UnityAction callback)`、`InitializeButtons()`、`OnPreOpenButtons()`、`UpdateButtons()`。说明该组件属于座椅同一路径，但不应给墓碑创建ChairController（那会带入座位和协议行为）。

Attach编译样例中的原生Awake默认状态、Collider过滤、条件回调是否需额外初始化尚未游戏验证，故优先Direct路线。Direct证明能编译并进入原生按钮管理器，是否呈现F键由游戏当前UI状态/键位映射决定，离线检查无法证明实际画面。

## 旁证与动作入口

UIMainSystem有`List<InteractionButtonsData> _InteractionButtonsDataStack`、OpenInteractionButtons/ShowInteractionButtons/CloseInteractionButtons、OnHoldDownInteractionButton/OnHoldUpInteractionButton/OnClickInteractionButton。动作入口另有`OnMotionButtonClick(int motionID)`与`OnExpressionButtonClick(int expressionID)`；精确“跪下捶地”配置ID由root独立查找，本文未猜测。

完整签名：signatures-utf8.txt；基类和UIMain签名：trigger-utf8.txt；生成器Program.cs使用Mono.Cecil读取元数据，支持regex及--names过滤。
