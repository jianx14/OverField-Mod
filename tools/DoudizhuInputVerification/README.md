# 斗地主输入层验收

`Compile.csproj`直接链接生产`ArcadeModule/DoudizhuInputBlock.cs`，引用仓库的真实IL2CPP Unity和Assembly-CSharp程序集，验证API签名。它不启动游戏。

```powershell
dotnet build .\tools\DoudizhuInputVerification\Compile.csproj -c Release
dotnet run --project .\tools\DoudizhuInputVerification\Verify.csproj -c Release
```

最后验证结果：真实引用编译0警告、0错误；独立行为测试29/29通过。

行为测试覆盖独占原生modal键、重复Sync、全屏透明Canvas的排序/锚点、鼠标按住与抬起后的尾帧、键盘手势、退出/卸载后的独立coroutine、延迟释放期间重新展开、场景字典清理后重新持有、已有和随后新增modal保留、原光标状态恢复。

测试用Unity/native状态stub记录所有权与生命周期，不证明游戏实际EventSystem射线和原生锁的作用。最终需要在游戏中检查鼠标点击、键盘快捷键、滚轮、角色移动，以及收起/退出/卸载后恢复。

## 接入

- Runtime持有一个`DoudizhuInputBlock`实例。
- Update和Draw的前后调用`Sync(table.Expanded)`，后置调用放在finally中。
- Reset/卸载调用`Dispose()`；不需要继续调用旧Runtime.Update。MelonLoader持有的尾部coroutine会等手势结束再解除。
- `Diagnostics()`返回`blocked`、`releasePending`、`nativeModalHeld`、`ownsNativeKey`、`raycastShield`、`raycaster`、`sortingOrder`、光标状态与错误。
- 展开时，`topRaycastIsShield`应为true，`topRaycastObject`应为`FullScreenRaycastTarget`。`raycastError`为空。
- 收起/退出后，当前MouseDown/MouseUp以及一帧空闲期内仍应blocked；之后blocked/nativeModalHeld/ownsNativeKey/raycastShield均为false。

## 实际原生接口

`Il2Cpp.UIStateManager.AddState(string, UIStateProperty)`、`TryRemoveState(string)`、`ForceUpdate()`、`UIStateData`、`GetState()`均直接通过真实程序集编译。每个实例使用唯一Guid键，仅删除自身key，重新计算native最终状态，不覆盖其他界面的锁。

`UIStateProperty`设置ActiveMouse、CloseCamera、BlockingCameraMouseWheel、BlockingShortcut、BlockingLeftJoystick、BlockingRightJoystick、CloseJoystickUI、PauseActive。透明最高排序uGUI GraphicRaycaster遮罩负责原版界面点击；native modal负责游戏相机/角色/快捷键。没有patch Unity Input，没有消费手牌IMGUI鼠标事件。

`Inspect.csproj`为Mono.Cecil元数据只读探查器，运行格式：

```powershell
dotnet run --project .\tools\DoudizhuInputVerification\Inspect.csproj -- .\libs\Assembly-CSharp.dll 'UIStateProperty$|UIStateManager$'
```
