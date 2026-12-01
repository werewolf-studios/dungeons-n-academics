using Godot;

/// <summary>
/// Volume that retargets the overworld camera while the player is inside it.
/// The CameraFollower blends to the highest-priority active zone's pose; outside
/// every zone it falls back to the default top-down framing. Add one as a child
/// of a puzzle scene (e.g. WallButtonPuzzle) so the zone travels with the room.
/// </summary>
public partial class CameraZone : Area3D
{
    public enum AimModeEnum
    {
        /// <summary>Keep the yaw captured at scene start.</summary>
        KeepBaseYaw = 0,
        /// <summary>Aim the camera at a fixed node.</summary>
        LookAtTarget = 1,
        /// <summary>
        /// Aim from AimCenter through the player (plus a heading lead while moving), so
        /// the camera sits on the room-center side of the player and looks outward at
        /// whichever wall the player is near or heading toward.
        /// </summary>
        OutwardFromCenter = 2,
    }

    /// <summary>Higher priority wins when zones overlap.</summary>
    [Export]
    public int ZonePriority { get; set; }

    /// <summary>CameraPivot X rotation in degrees. -100 is the default near-top-down pose.</summary>
    [Export]
    public float PitchDegrees { get; set; } = -125f;

    /// <summary>Distance from the pivot to the camera, in meters.</summary>
    [Export]
    public float Distance { get; set; } = 13f;

    [Export]
    public float Fov { get; set; } = 70f;

    [Export]
    public AimModeEnum AimMode { get; set; } = AimModeEnum.LookAtTarget;

    /// <summary>Used when AimMode is LookAtTarget.</summary>
    [Export]
    public NodePath LookAtTarget { get; set; }

    /// <summary>Used when AimMode is OutwardFromCenter. Empty means this zone itself.</summary>
    [Export]
    public NodePath AimCenter { get; set; }

    /// <summary>Inside this radius around AimCenter the yaw holds its last value when idle.</summary>
    [Export]
    public float CenterDeadzone { get; set; } = 2f;

    /// <summary>Heading lead while moving: the aim nudges toward the player's velocity,
    /// scaled by speed. Clamped to LeadClampDegrees so it cannot feed back through the
    /// camera-relative controls.</summary>
    [Export]
    public float AnticipationMeters { get; set; } = 3f;

    /// <summary>Below this horizontal speed the heading lead is ignored.</summary>
    [Export]
    public float HeadingMinSpeed { get; set; } = 0.5f;

    /// <summary>Max angle the heading lead may add to the position-based aim, in degrees.</summary>
    [Export]
    public float LeadClampDegrees { get; set; } = 20f;

    public float LeadClampRadians => Mathf.DegToRad(LeadClampDegrees);

    private CameraFollower follower;

    public Node3D LookTargetNode => LookAtTarget != null ? GetNodeOrNull<Node3D>(LookAtTarget) : null;

    public Node3D AimCenterNode => AimCenter != null ? GetNodeOrNull<Node3D>(AimCenter) : null;

    public override void _Ready()
    {
        BodyEntered += OnBodyEntered;
        BodyExited += OnBodyExited;
        // _EnterTree has run for the whole tree by now, so the follower is already grouped.
        follower = GetTree().GetFirstNodeInGroup("CameraFollower") as CameraFollower;
        if (follower == null)
        {
            GD.PushError("CameraZone: no CameraFollower in group 'CameraFollower'; zone disabled.");
        }
    }

    public override void _ExitTree()
    {
        follower?.RemoveZone(this);
    }

    private void OnBodyEntered(Node3D body)
    {
        if (body is Player && follower != null)
        {
            follower.PushZone(this);
        }
    }

    private void OnBodyExited(Node3D body)
    {
        if (body is Player && follower != null)
        {
            follower.RemoveZone(this);
        }
    }
}
