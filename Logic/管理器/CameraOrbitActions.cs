using System;
using Il2Cpp;

public static partial class CameraOrbitSystem
{
    // Called by the main-thread action provider; keyboard input only moves/edits the running camera.
    public static void SetEditorCameraControl(bool enabled)
    {
        RequireEditor();
        SetCameraControl(enabled);
        UpdateUI();
    }

    public static void SetEditorTrackVisibility(bool visible)
    {
        RequireEditor();
        if (_cleanFrame && visible) throw new InvalidOperationException("请先关闭纯净画面");
        SetTrackVisibility(visible);
    }

    public static void SetEditorLookAtPlayer(bool enabled)
    {
        RequireEditor();
        IsLookAtPlayer = enabled;
        if (CameraSystem.Instance?._MainCameraController != null)
            CameraSystem.Instance._MainCameraController.enabled = !enabled;
        if (!enabled) CameraSystem.Instance?.ResetMainCameraLocalTransform();
        UpdateUI();
    }

    public static void PrepareShot()
    {
        StartSystem();
        ExecuteCommand("mj shot");
    }

    public static void PlayShot()
    {
        RequireEditor();
        if (_shotPlan == null) throw new InvalidOperationException("请先准备拍摄镜头");
        SetShotPlayback(true);
    }

    public static void PauseShot() => SetShotPlayback(false);

    public static void StopShot()
    {
        ClearPreparedShot();
        SetCleanFrame(false);
    }
}
