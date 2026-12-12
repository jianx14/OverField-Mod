using System;
using Il2Cpp;
using Il2CppInutan;
using UnityEngine;
using UnityEngine.Events;
using Il2CppInterop.Runtime;

// Compile-only sample: NEVER executed by the inspection tool.
public static class InteractionCompileProbe
{
    public static UnitInteractionButton Attach(GameObject target, Action callback, UI_Main_Define.eInteractionType icon)
    {
        var go = new GameObject("MemorialNativeInteraction");
        go.SetActive(false);
        go.transform.SetParent(target.transform, false);
        var collider = go.AddComponent<SphereCollider>();
        collider.isTrigger = true;
        collider.radius = 2.5f;
        var button = go.AddComponent<UnitInteractionButton>();
        button.field_Public_Collider_0 = collider;
        button.field_Public_eTriggerFilter_0 = UnitInteraction.eTriggerFilter.Player;
        button.Priority = 0;
        button.field_Public_List_1_ButtonProperty_0 = new Il2CppSystem.Collections.Generic.List<UnitInteractionButton.ButtonProperty>();
        var evt = new UnityEvent();
        evt.AddListener(DelegateSupport.ConvertDelegate<UnityAction>(callback));
        button.field_Public_List_1_ButtonProperty_0.Add(new UnitInteractionButton.ButtonProperty
        {
            isMainButton = true,
            ButtonName = "祭拜",
            ButtonType = icon,
            TriggerType = UnitInteractionButton.eTriggerType.Click,
            CallWhenSucceed = evt,
            CallWhenHoldDown = new UnityEvent(),
            CallWhenHoldUp = new UnityEvent(),
        });
        go.SetActive(true);
        return button;
    }

    public static UIMainDefine.InteractionButtonsData OpenDirect(GameObject target, Action callback, UI_Main_Define.eInteractionType icon)
    {
        var data = new UIMainDefine.InteractionButtonsData();
        data.KeyID = target.GetInstanceID();
        data.KeyParameter = target;
        data.Priority = 0;
        data.Buttons = new Il2CppSystem.Collections.Generic.List<UIMainDefine.InteractionButtonsData.ButtonProperty>();
        var handler = DelegateSupport.ConvertDelegate<Callback<Il2CppSystem.Object>>(new Action<Il2CppSystem.Object>(_ => callback()));
        data.Buttons.Add(new UIMainDefine.InteractionButtonsData.ButtonProperty
        {
            ButtonType = icon, isMainButton = true, isLongPress = false, isLock = false,
            ButtonText = "祭拜", OnClickCallback = handler, OnClickParameter = target
        });
        UIMainManager.OpenInteractionButtons(data);
        return data;
    }
    public static void CloseDirect(GameObject target) => UIMainManager.CloseInteractionButtons(target.GetInstanceID());
}
