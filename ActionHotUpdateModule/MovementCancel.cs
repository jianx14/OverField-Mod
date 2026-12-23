using Il2Cpp;
using Il2CppInutan;
using Il2CppKinematicCharacterController;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ActionHotUpdateModule;

internal sealed class MovementCancel
{
    private const float MoveInputThreshold = 0.15f;
    private const float InputSpeedThreshold = 0.05f;
    private const float TravelThreshold = 0.08f;
    private const double TravelWindowSeconds = 0.35;

    private readonly Unit _unit;
    private readonly Transform _root;
    private readonly UnitMoveController? _controller;
    private readonly KinematicCharacterMotor? _motor;
    private Transform? _support;
    private Vector3 _anchor;
    private double _anchorTime;

    private MovementCancel(Unit unit)
    {
        _unit = unit;
        _controller = unit.UnitScripts?.mUnitMoveController;
        _motor = _controller != null ? _controller!.Motor : null;
        if (_motor == null) _motor = unit.GetComponent<KinematicCharacterMotor>();
        // The animator and clip live under UnitRoot_Model. Use the physical root instead.
        _root = _motor != null ? _motor!.transform : unit.transform;
        ResetAnchor(SupportTransform(), _root.position, Time.unscaledTimeAsDouble);
    }

    internal static MovementCancel? Capture()
    {
        var unit = ScenePlayers.LocalUnit;
        return unit == null ? null : new MovementCancel(unit!);
    }

    internal bool ShouldCancel()
    {
        if (_root == null) return false;

        var support = SupportTransform();
        var position = _root.position;
        double now = Time.unscaledTimeAsDouble;
        if (!Application.isFocused || HasFocusedInput() || UIStateManager.GetState()?.BlockingLeftJoystick == true)
        {
            ResetAnchor(support, position, now);
            return false;
        }

        var joystick = JoysticksSystem.Instance;
        if (joystick != null && joystick!.MainControllerUnit == _unit && joystick.MoveActived &&
            PlanarMagnitudeSquared(joystick.GetMoveDirection()) >= MoveInputThreshold * MoveInputThreshold)
            return true;

        if (_controller != null && _controller!.isActiveAndEnabled &&
            (_controller.GetCurrentInputSpeed() >= InputSpeedThreshold ||
             _controller._IsJumpRequested || _controller._IsJumpedThisFrame))
            return true;

        // Point-and-click movement (where available) is detected when it actually moves
        // the character. A raw mouse click could be a camera gesture or UI interaction.
        if (support == _support)
        {
            var worldAnchor = support != null ? support!.TransformPoint(_anchor) : _anchor;
            if (PlanarMagnitudeSquared(position - worldAnchor) >= TravelThreshold * TravelThreshold)
                return true;
            if (now - _anchorTime < TravelWindowSeconds) return false;
        }

        ResetAnchor(support, position, now);
        return false;
    }

    internal static bool HasFocusedInput()
    {
        var events = EventSystem.current;
        var selected = events != null ? events!.currentSelectedGameObject : null;
        if (selected == null) return false;

        var input = selected!.GetComponentInParent<InputField>();
        if (input != null && input!.isFocused) return true;

        var tmp = selected.GetComponentInParent<TMP_InputField>();
        return tmp != null && tmp!.isFocused;
    }

    private Transform? SupportTransform()
    {
        var body = _motor != null && _motor!.isActiveAndEnabled ? _motor.AttachedRigidbody : null;
        return body != null ? body!.transform : null;
    }

    private void ResetAnchor(Transform? support, Vector3 position, double now)
    {
        // Store the position relative to an attached platform to ignore passive transport.
        _support = support;
        _anchor = support != null ? support!.InverseTransformPoint(position) : position;
        _anchorTime = now;
    }

    private static float PlanarMagnitudeSquared(Vector3 value) => value.x * value.x + value.z * value.z;
}
