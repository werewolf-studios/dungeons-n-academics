using Godot;
using System;
using System.Collections.Generic;

public partial class CameraFollower : CharacterBody3D
{
    // Player Reference
    [Export]
    private Player player;

    // How far the player can go without the camera moving
    [Export]
    private float maxCameraDistance;

    // Default pose, used whenever no CameraZone is active. Matches camera_follower.tscn:
    // pivot X rotation -100 (near top-down) with the camera 11 m out.
    [Export]
    public float DefaultPitchDegrees { get; set; } = -100f;

    [Export]
    public float DefaultDistance { get; set; } = 11f;

    [Export]
    public float DefaultFov { get; set; } = 75f;

    // Exponential pose blend speed toward the active zone profile, per second.
    [Export]
    public float PoseBlendSpeed { get; set; } = 4f;

    // Spring-arm limits: the arm never shortens below MinCameraDistance, and keeps
    // CameraClipMargin past the first wall hit along it.
    [Export]
    public float MinCameraDistance { get; set; } = 0.2f;

    [Export]
    public float CameraClipMargin { get; set; } = 0.3f;

    private Marker3D pivot;
    private Camera3D camera;
    private float baseYaw;
    private float currentPitch;
    private float currentYaw;
    private float currentDistance;
    private float currentFov;
    private readonly List<CameraZone> zones = new();
    private CameraZone lastActiveZone;
    private float lastAimYaw;

    public override void _EnterTree()
    {
        AddToGroup("CameraFollower");
    }

    // Called when the node enters the scene tree for the first time.
    public override void _Ready()
    {
        pivot = GetNode<Marker3D>("CameraPivot");
        camera = pivot.GetNode<Camera3D>("Camera");
        baseYaw = player.Rotation.Y;
        Rotation = new Vector3(0, baseYaw, 0);
        // Capture the authored pose so camera_follower.tscn stays the source of truth.
        currentPitch = pivot.RotationDegrees.X;
        currentYaw = baseYaw;
        currentDistance = camera.Position.Z;
        currentFov = camera.Fov;
        lastAimYaw = baseYaw;
    }

    /// <summary>Called by a CameraZone when the player enters it. Highest ZonePriority wins.</summary>
    public void PushZone(CameraZone zone)
    {
        if (zone == null || zones.Contains(zone))
        {
            return;
        }
        zones.Add(zone);
        zones.Sort((a, b) => b.ZonePriority.CompareTo(a.ZonePriority));
    }

    public void RemoveZone(CameraZone zone)
    {
        zones.Remove(zone);
    }

    // Signed shortest angle from b to a, in radians.
    private static float AngleDiffRad(float a, float b)
    {
        float d = (a - b) % Mathf.Tau;
        if (d > Mathf.Pi) d -= Mathf.Tau;
        if (d < -Mathf.Pi) d += Mathf.Tau;
        return d;
    }

    // Called every physics frame. 'delta' is the elapsed time since the previous frame.
    public override void _PhysicsProcess(double delta)
    {
        Vector3 previousPosition = Position;
        double distance = Position.DistanceTo(player.Position);
        // GD.Print("Distance: " + distance);

        // Check distance
        if (distance > maxCameraDistance)
        {
            // Move to get back in range
            Velocity = (player.Position - Position).Normalized() * player.Speed;

            MoveAndSlide();

            // Check collision with camera blockers
            if (GetSlideCollisionCount() > 0)
            {
                // Return to previous position if blocked
                Position = previousPosition;
                MoveAndSlide();
            }
        }
    }

    // Pose blending runs on the render frame so it stays smooth even on frames
    // where the physics follow above did not move.
    public override void _Process(double delta)
    {
        CameraZone active = zones.Count > 0 ? zones[0] : null;
        if (active != lastActiveZone)
        {
            // Zone changed (or none active): reset the committed aim so the yaw never jumps.
            lastActiveZone = active;
            lastAimYaw = baseYaw;
        }

        float targetPitch = active?.PitchDegrees ?? DefaultPitchDegrees;
        float targetDistance = active?.Distance ?? DefaultDistance;
        float targetFov = active?.Fov ?? DefaultFov;
        float targetYaw = baseYaw;

        if (active != null)
        {
            switch (active.AimMode)
            {
                case CameraZone.AimModeEnum.LookAtTarget:
                {
                    Node3D lookTarget = active.LookTargetNode;
                    if (lookTarget != null && IsInstanceValid(lookTarget))
                    {
                        Vector3 toTarget = lookTarget.GlobalPosition - GlobalPosition;
                        if (toTarget.X * toTarget.X + toTarget.Z * toTarget.Z > 0.01f)
                        {
                            // Zone pitches stay past vertical (|pitch| > 90), so at yaw 0 the
                            // camera looks along +Z; this yaw aims that forward direction at the target.
                            targetYaw = Mathf.Atan2(toTarget.X, toTarget.Z);
                        }
                    }
                    break;
                }
                case CameraZone.AimModeEnum.OutwardFromCenter:
                {
                    Node3D center = active.AimCenterNode ?? active;
                    Vector3 toPlayer = player.GlobalPosition - center.GlobalPosition;
                    toPlayer.Y = 0;
                    if (toPlayer.Length() >= active.CenterDeadzone)
                    {
                        float candYaw = Mathf.Atan2(toPlayer.X, toPlayer.Z);
                        // Anticipate: nudge the aim toward the player's heading while moving.
                        // The clamp keeps the loop yaw -> camera-relative controls -> heading
                        // -> aim from running away when the player crosses the room.
                        Vector3 vel = player.GetRealVelocity();
                        vel.Y = 0;
                        float speed = vel.Length();
                        if (speed > active.HeadingMinSpeed)
                        {
                            float headYaw = Mathf.Atan2(vel.X, vel.Z);
                            float lead = Mathf.Clamp(AngleDiffRad(headYaw, candYaw),
                                -active.LeadClampRadians, active.LeadClampRadians);
                            lead *= Mathf.Min(speed / Mathf.Max(player.Speed, 1f), 1f);
                            candYaw += lead;
                        }
                        lastAimYaw = candYaw;
                    }
                    // Inside the deadzone: hold the last committed yaw instead of spinning.
                    targetYaw = lastAimYaw;
                    break;
                }
            }
        }

        float t = 1f - Mathf.Exp((float)(-PoseBlendSpeed * delta));
        currentPitch = Mathf.RadToDeg(Mathf.LerpAngle(Mathf.DegToRad(currentPitch), Mathf.DegToRad(targetPitch), t));
        currentYaw = Mathf.LerpAngle(currentYaw, targetYaw, t);
        currentDistance = Mathf.Lerp(currentDistance, targetDistance, t);
        currentFov = Mathf.Lerp(currentFov, targetFov, t);

        Rotation = new Vector3(0, currentYaw, 0);
        pivot.RotationDegrees = new Vector3(currentPitch, 0, 0);

        // Spring-arm: clamp the camera distance when a world wall is between the
        // pivot and the camera (layer 1; the player body is excluded).
        Vector3 from = pivot.GlobalPosition;
        Vector3 armDir = pivot.GlobalTransform.Basis.Z;
        float distance = currentDistance;
        var query = PhysicsRayQueryParameters3D.Create(from + armDir * 0.1f, from + armDir * distance, 1u);
        query.Exclude = new Godot.Collections.Array<Rid> { player.GetRid() };
        var hit = GetWorld3D().DirectSpaceState.IntersectRay(query);
        if (hit.Count > 0)
        {
            float hitDistance = from.DistanceTo(hit["position"].AsVector3());
            distance = Mathf.Clamp(hitDistance - CameraClipMargin, MinCameraDistance, currentDistance);
        }

        camera.Position = new Vector3(camera.Position.X, camera.Position.Y, distance);
        camera.Fov = currentFov;
    }
}
