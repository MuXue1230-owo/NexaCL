namespace Nexa.Xsr.Renderer;

/// <summary>Optional pointer-controlled camera offsets in radians on a presentation entity.</summary>
public sealed class XsrUiOrbit
{
    public double Yaw { get; internal set; }
    public double Pitch { get; internal set; }
    public long Revision { get; internal set; }

    /// <summary>Return to the camera orientation supplied by the current view.</summary>
    public void Reset()
    {
        Yaw = Pitch = 0;
        Revision++;
    }
}

public sealed partial class XsrUiRenderer
{
    private XsrUiEntityId _orbitEntity;
    private XsrUiPoint _orbitPress;
    private double _orbitYaw, _orbitPitch;

    private bool BeginOrbitGesture(XsrUiEntityId entity, XsrUiPoint point)
    {
        if (_tree.GetComponent<XsrUiOrbit>(entity) is not { } orbit) return false;
        _orbitEntity = entity;
        _orbitPress = point;
        _orbitYaw = orbit.Yaw;
        _orbitPitch = orbit.Pitch;
        return true;
    }

    private bool MoveOrbitGesture(XsrUiPoint point)
    {
        if (!_orbitEntity.IsAssigned) return false;
        if (!_tree.IsAlive(_orbitEntity) || !IsInVisibleTree(_orbitEntity)
            || !IsEnabled(_tree.GetComponent<XsrUiInput>(_orbitEntity))
            || _tree.GetComponent<XsrUiOrbit>(_orbitEntity) is not { } orbit)
        {
            _orbitEntity = default;
            return true;
        }
        if (!double.IsFinite(point.X) || !double.IsFinite(point.Y)) return true;
        double yaw = Math.IEEERemainder(_orbitYaw - (point.X - _orbitPress.X) * Math.PI / 180, Math.Tau);
        double pitch = Math.Clamp(_orbitPitch + (point.Y - _orbitPress.Y) * Math.PI / 300, -Math.PI / 2, Math.PI / 2);
        if (orbit.Yaw == yaw && orbit.Pitch == pitch) return true;
        orbit.Yaw = yaw;
        orbit.Pitch = pitch;
        orbit.Revision++;
        _tree.MarkDirty(_orbitEntity, XsrUiDirtyKinds.Paint);
        return true;
    }

    private bool EndOrbitGesture(XsrUiPoint? point)
    {
        if (!_orbitEntity.IsAssigned) return false;
        if (point.HasValue) MoveOrbitGesture(point.Value);
        _orbitEntity = default;
        return true;
    }
}
