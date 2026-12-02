using Godot;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

/// <summary>
/// Drives the real overworld camera through the WallButtonPuzzle camera zone and checks:
/// pose blending, outward-from-center yaw at each wall (camera stays on the room-center
/// side), heading anticipation without twitching, camera-relative movement, and
/// restoration of the default top-down pose outside the zone.
/// Run as its own scene; captures PNGs when a renderer exists.
/// </summary>
public partial class CameraZoneValidation : Node
{
    private readonly List<string> passed = new();
    private Player player;
    private CameraFollower follower;
    private Marker3D pivot;
    private Camera3D camera;

    private static float AngleDiffDeg(float a, float b)
    {
        float d = (a - b) % 360f;
        if (d > 180f) d -= 360f;
        if (d < -180f) d += 360f;
        return d;
    }

    public override async void _Ready()
    {
        try
        {
            var world = GD.Load<PackedScene>("res://Scenes/player_controller_test.tscn").Instantiate();
            AddChild(world);
            // Keep validation confined to exploration, same as the world review.
            foreach (string name in new[] { "RoomCentral/EnemyX", "RoomWestHall/EnemyX2" })
            {
                Node enemy = world.GetNodeOrNull(name);
                if (enemy != null)
                {
                    enemy.ProcessMode = ProcessModeEnum.Disabled;
                }
            }
            await Frames(10);
            player = world.GetNode<Player>("Player");
            follower = world.GetNode<CameraFollower>("CameraFollower");
            pivot = follower.GetNode<Marker3D>("CameraPivot");
            camera = pivot.GetNode<Camera3D>("Camera");

            float startPitch = pivot.RotationDegrees.X;
            float startDistance = camera.Position.Z;
            float startFov = camera.Fov;
            Check(Mathf.IsEqualApprox(startPitch, follower.DefaultPitchDegrees, 0.5f),
                "spawn pose is the authored top-down default (pitch " + startPitch + ")");
            Check(Mathf.IsEqualApprox(startDistance, follower.DefaultDistance, 0.5f), "spawn camera distance is the default");
            await Capture("camera-default");

            // Regression: at spawn (yaw 0) Move Down still walks -Z world.
            Input.ActionPress("(Overworld) Move Down");
            await Frames(3);
            Vector3 v = player.GetRealVelocity();
            Check(v.Z < -5f && Mathf.Abs(v.X) < 1f, "spawn yaw 0: Move Down walks -Z (existing mapping preserved)");
            Input.ActionRelease("(Overworld) Move Down");
            await Frames(5);

            // East wall (Door13 walk-in): camera pitches out, arm no longer clamps into the
            // east wall, yaw aims outward (east), camera sits west of the player.
            Teleport(new Vector3(-50, 1, 89.8f));
            await Frames(120);
            Check(pivot.RotationDegrees.X < startPitch - 15f,
                "zone pitches the camera out at entry (pitch " + pivot.RotationDegrees.X + " from " + startPitch + ")");
            Check(camera.Position.Z > startDistance + 1f,
                "east wall: spring-arm no longer clamps (distance " + camera.Position.Z + " from " + startDistance + ")");
            Check(Mathf.Abs(AngleDiffDeg(follower.RotationDegrees.Y, 90f)) < 20f,
                "east wall: yaw aims east (yaw " + follower.RotationDegrees.Y + ")");
            Check(camera.GlobalPosition.X < player.GlobalPosition.X - 3f,
                "east wall: camera stays on the room-center side (cam " + camera.GlobalPosition + ", player " + player.GlobalPosition + ")");
            await Capture("camera-zone-east");

            // Camera-relative controls: at yaw ~90, Move Up walks +X world.
            Input.ActionPress("(Overworld) Move Up");
            await Frames(2);
            v = player.GetRealVelocity();
            Check(v.X > 5f && Mathf.Abs(v.Z) < 2f, "yaw ~90: Move Up walks +X (controls rotate with the camera, v=" + v + ")");
            Input.ActionRelease("(Overworld) Move Up");
            await Frames(5);

            // West wall: mirrored aim.
            Teleport(new Vector3(-88, 1, 89.8f));
            await Frames(120);
            Check(Mathf.Abs(AngleDiffDeg(follower.RotationDegrees.Y, -90f)) < 20f,
                "west wall: yaw aims west (yaw " + follower.RotationDegrees.Y + ")");
            Check(camera.GlobalPosition.X > player.GlobalPosition.X + 3f, "west wall: camera on the center side");
            await Capture("camera-zone-west");

            // South wall: yaw 180, camera north of the player so the south buttons face it.
            Teleport(new Vector3(-69.194f, 1, 77.5f));
            await Frames(120);
            Check(Mathf.Abs(AngleDiffDeg(follower.RotationDegrees.Y, 180f)) < 20f,
                "south wall: yaw aims south (yaw " + follower.RotationDegrees.Y + ")");
            Check(camera.GlobalPosition.Z > player.GlobalPosition.Z + 3f, "south wall: camera on the center side");
            await Capture("camera-zone-south");

            // North wall (equation wall): yaw 0, camera south of the player.
            Teleport(new Vector3(-69.194f, 1, 100.5f));
            await Frames(120);
            Check(Mathf.Abs(AngleDiffDeg(follower.RotationDegrees.Y, 0f)) < 20f,
                "north wall: yaw aims north (yaw " + follower.RotationDegrees.Y + ")");
            Check(camera.GlobalPosition.Z < player.GlobalPosition.Z - 3f, "north wall: camera on the center side");
            await Capture("camera-zone-north");

            // Moving between focus points: from the east wall, walk toward the south wall
            // (at yaw ~90, Move Left is screen-left = -Z world). The yaw should turn toward
            // the approached wall smoothly, without per-frame twitching.
            Teleport(new Vector3(-50, 1, 89.8f));
            await Frames(120);
            float yawAtEast = follower.RotationDegrees.Y;
            Input.ActionPress("(Overworld) Move Left");
            float prevYaw = follower.RotationDegrees.Y;
            float maxStep = 0f;
            for (int i = 0; i < 60; i++)
            {
                await Frames(1);
                float y = follower.RotationDegrees.Y;
                maxStep = Mathf.Max(maxStep, Mathf.Abs(AngleDiffDeg(y, prevYaw)));
                prevYaw = y;
            }
            Input.ActionRelease("(Overworld) Move Left");
            Check(player.GlobalPosition.Z < 85f, "walked toward the south wall (z=" + player.GlobalPosition.Z + ")");
            Check(Mathf.Abs(AngleDiffDeg(prevYaw, 180f)) < 60f,
                "walking east->south: camera turns toward the approached wall (yaw " + prevYaw + " from " + yawAtEast + ")");
            Check(Mathf.Abs(AngleDiffDeg(prevYaw, yawAtEast)) > 15f, "camera actually anticipated the turn (yaw moved >15 deg)");
            Check(maxStep < 15f, "aim is not twitchy between focus points (max per-frame yaw step " + maxStep + " deg)");
            await Capture("camera-zone-anticipate");
            await Frames(30);

            // Wall-button interaction: pressed against the west wall button (Button6), the
            // interaction volume overlaps both the wall (StaticBody3D) and the button. The wall
            // must be skipped without a cast exception aborting the pass, and the button toggles.
            var button6 = world.GetNode<WallNumberButton>("RoomEnd/WallButtonPuzzle/Button6");
            Teleport(new Vector3(-89.34f, 1, 96.022f));
            player.GetNode<Node3D>("Pivot").Rotation = new Vector3(0, Mathf.Pi / 2f, 0); // face -X, into the west wall
            await Frames(5);
            bool overlapsWall = false;
            bool overlapsButton = false;
            foreach (Node3D b in player.GetNode<Area3D>("Pivot/InteractionCollider").GetOverlappingBodies())
            {
                if (b is StaticBody3D) overlapsWall = true;
                if (b == button6) overlapsButton = true;
            }
            Check(overlapsWall && overlapsButton, "setup: interaction volume overlaps both the wall and the button");
            Input.ActionPress("AttackInteract");
            await Frames(3);
            Input.ActionRelease("AttackInteract");
            Check(button6.Selected, "wall button toggles even while the wall is in the overlap list");
            await Frames(3);

            // Back in the first room: outside every zone, the default pose returns.
            Teleport(Vector3.Zero + Vector3.Up);
            await Frames(120);
            Check(Mathf.IsEqualApprox(pivot.RotationDegrees.X, startPitch, 2f), "pitch returns to top-down outside zones");
            Check(Mathf.IsEqualApprox(camera.Position.Z, startDistance, 0.5f), "distance returns to default outside zones");
            Check(Mathf.IsEqualApprox(camera.Fov, startFov, 1f), "fov returns to default outside zones");
            Check(Mathf.Abs(AngleDiffDeg(follower.RotationDegrees.Y, 0f)) < 5f, "yaw returns to base outside zones");
            await Capture("camera-restored");

            GD.Print("CAMERA_ZONE_VALIDATION_PASS " + passed.Count + " checks");
            using var report = FileAccess.Open("res://Tests/Exploration/camera-zone-results.txt", FileAccess.ModeFlags.Write);
            report.StoreString(string.Join("\n", passed));
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PrintErr("CAMERA_ZONE_VALIDATION_FAIL " + error);
            GetTree().Quit(1);
        }
    }

    private void Teleport(Vector3 position)
    {
        player.Position = position;
        follower.Position = position;
    }

    private async Task Frames(int count)
    {
        for (int i = 0; i < count; i++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
        }
    }

    private async Task Capture(string label)
    {
        if (DisplayServer.GetName() == "headless")
        {
            return;
        }
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        GetViewport().GetTexture().GetImage().SavePng("res://Tests/Exploration/" + label + ".png");
    }

    private void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception(message);
        }
        passed.Add("PASS " + message);
        GD.Print(passed[^1]);
    }
}
