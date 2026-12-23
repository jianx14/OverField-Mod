using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace MapHotUpdateModule;

// A map owns its sunlight. Global switches are leased and restored only if still ours.
internal sealed class MapShadowLighting : IDisposable
{
    private Light? _sun;
    private Light? _previousSun;
    private UniversalRenderPipelineAsset? _asset;
    private bool _previousSupport;
    private float _previousDistance;
    private float _writtenDistance;
    private UniversalAdditionalCameraData? _cameraData;
    private bool _previousCameraShadows;

    public void Configure(GameObject root, Camera camera)
    {
        var current = GraphicsSettings.currentRenderPipeline?.TryCast<UniversalRenderPipelineAsset>();
        if (_asset != null && (current == null || _asset.Pointer != current.Pointer)) RestorePipeline();
        if (current != null)
        {
            if (_asset == null)
            {
                _asset = current;
                _previousSupport = current.supportsMainLightShadows;
                _previousDistance = current.shadowDistance;
                _writtenDistance = Math.Max(60f, _previousDistance);
                current.supportsMainLightShadows = true;
                current.shadowDistance = _writtenDistance;
            }
            if (current.mainLightRenderingMode == LightRenderingMode.Disabled)
                Entry.Report("URP 主光源渲染被禁用，地图太阳光不能生效；请启用游戏的主光源设置。");
        }
        var data = camera.GetComponent<UniversalAdditionalCameraData>();
        if (_cameraData != null && (data == null || _cameraData.Pointer != data.Pointer)) RestoreCamera();
        if (data != null && _cameraData == null)
        {
            _cameraData = data;
            _previousCameraShadows = data.renderShadows;
            data.renderShadows = true;
        }
        if (_sun == null || _sun.transform.parent != root.transform)
        {
            if (_sun != null) ReleaseSun();
            _previousSun = RenderSettings.sun;
            var go = new GameObject("MapRuntime_Sun");
            go.transform.SetParent(root.transform, false);
            go.transform.rotation = Quaternion.Euler(50f, -35f, 0f);
            _sun = go.AddComponent<Light>();
            _sun.type = LightType.Directional;
            _sun.intensity = 1.2f;
            _sun.color = new Color(1f, 0.96f, 0.9f);
            _sun.shadowStrength = 0.85f;
            _sun.shadowBias = 0.04f;
            _sun.shadowNormalBias = 0.2f;
            _sun.shadowNearPlane = 0.2f;
            _sun.renderMode = LightRenderMode.ForcePixel;
        }
        _sun.shadows = current != null && current.supportsSoftShadows ? LightShadows.Soft : LightShadows.Hard;
        _sun.cullingMask = camera.cullingMask;
        RenderSettings.sun = _sun;
        Entry.Report($"城市阴影：太阳光={_sun.name}，shadows={_sun.shadows}，URP主光阴影={current?.supportsMainLightShadows}，距离={current?.shadowDistance}，分辨率={current?.mainLightShadowmapResolution}，相机阴影={data?.renderShadows}");
    }

    private void ReleaseSun()
    {
        if (_sun != null)
        {
            if (RenderSettings.sun == _sun) RenderSettings.sun = _previousSun;
            UnityEngine.Object.Destroy(_sun.gameObject);
        }
        _sun = null;
        _previousSun = null;
    }

    private void RestorePipeline()
    {
        if (_asset != null)
        {
            if (_asset.supportsMainLightShadows) _asset.supportsMainLightShadows = _previousSupport;
            if (Math.Abs(_asset.shadowDistance - _writtenDistance) < 0.001f) _asset.shadowDistance = _previousDistance;
        }
        _asset = null;
    }

    private void RestoreCamera()
    {
        if (_cameraData != null && _cameraData.renderShadows) _cameraData.renderShadows = _previousCameraShadows;
        _cameraData = null;
    }

    public void Dispose()
    {
        ReleaseSun();
        RestoreCamera();
        RestorePipeline();
    }
}
