using Godot;
using System.Collections.Generic;

/// <summary>
/// Headless checks for the RoomGridBuilder tool: instantiates it with known
/// serialized values, generates a grid, and asserts room count, positions,
/// floor sizes, wall segment counts and doorway gaps. Prints
/// ROOM_GRID_VALIDATION_PASS and quits with code 0 on success.
/// </summary>
public partial class RoomGridValidation : Node
{
    private int _failures;

    public override void _Ready()
    {
        var builder = new RoomGridBuilder();
        AddChild(builder);

        // Grid 2x2 rooms, each room 2x3 tiles of 20 units => 40 x 60 per room.
        builder.RoomTileAmount = new Vector2I(2, 3);
        builder.GridSize = new Vector2I(2, 2);
        builder.TileSize = 20f;
        builder.RoomGap = 0f;
        builder.WallHeight = 4f;
        builder.WallThickness = 1f;
        builder.DoorwayWidth = 4f;
        builder.AutoDoorways = true;
        builder.Generate();

        List<Node3D> rooms = builder.GetGeneratedRooms();
        Check(rooms.Count == 4, $"4 rooms generated (got {rooms.Count})");

        CheckRoomPosition(builder, "Room_0_0", new Vector3(0, 0, 0));
        CheckRoomPosition(builder, "Room_1_0", new Vector3(40, 0, 0));
        CheckRoomPosition(builder, "Room_0_1", new Vector3(0, 0, 60));
        CheckRoomPosition(builder, "Room_1_1", new Vector3(40, 0, 60));

        // Each room: Floor (BoxMesh 40 x 0.169 x 60), Walls (one MultiMeshInstance3D),
        // Collision (StaticBody3D). In a 2x2 grid every room is a corner: two solid
        // sides (1 segment each) + two shared sides (2 segments each) = 6 wall
        // segments, 6 wall collision boxes + 1 floor slab = 7 shapes.
        foreach (Node3D room in rooms)
        {
            var floor = room.GetNodeOrNull<MeshInstance3D>("Floor/Floor");
            Check(floor != null && floor.Mesh is BoxMesh bm
                && bm.Size.IsEqualApprox(new Vector3(40, builder.FloorThickness, 60)),
                $"{room.Name} floor is a single 40x60 BoxMesh");

            var wallsMesh = room.GetNodeOrNull<MultiMeshInstance3D>("Walls/WallsMesh");
            Check(wallsMesh != null && wallsMesh.Multimesh.InstanceCount == 6,
                $"{room.Name} wall multimesh has 6 segments (got {wallsMesh?.Multimesh.InstanceCount})");

            var collision = room.GetNodeOrNull<StaticBody3D>("Collision");
            Check(collision != null && collision.GetChildCount() == 7,
                $"{room.Name} collision has 7 shapes (got {collision?.GetChildCount()})");
        }

        // Doorway gap: Room_0_0's +Z edge (z = +30, wall inset to z = 29.5) must be
        // split into two 18-long segments centered at x = -11 and x = +11,
        // leaving a 4-wide centered gap.
        CheckDoorwayGap(builder.GetNode<Node3D>("Room_0_0"), +29.5f, alongX: true);
        // Room_0_1's -Z edge (room-local z = -30, inset to -29.5) punches the
        // matching gap, so the doorway lines up through both rooms.
        CheckDoorwayGap(builder.GetNode<Node3D>("Room_0_1"), -29.5f, alongX: true);

        // AutoDoorways off: every room is a sealed box (4 segments, 5 shapes).
        builder.AutoDoorways = false;
        builder.Generate();
        rooms = builder.GetGeneratedRooms();
        Check(rooms.Count == 4, "regenerate keeps 4 rooms");
        foreach (Node3D room in rooms)
        {
            var wallsMesh = room.GetNodeOrNull<MultiMeshInstance3D>("Walls/WallsMesh");
            var collision = room.GetNodeOrNull<StaticBody3D>("Collision");
            Check(wallsMesh != null && wallsMesh.Multimesh.InstanceCount == 4
                && collision != null && collision.GetChildCount() == 5,
                $"{room.Name} sealed without doorways (segments {wallsMesh?.Multimesh.InstanceCount}, shapes {collision?.GetChildCount()})");
        }

        // RoomGap shifts the pitch: 1x1 tiles, gap 10 => second room at x = 30.
        builder.AutoDoorways = true;
        builder.RoomTileAmount = new Vector2I(1, 1);
        builder.GridSize = new Vector2I(2, 1);
        builder.RoomGap = 10f;
        builder.Generate();
        CheckRoomPosition(builder, "Room_1_0", new Vector3(30, 0, 0));
        var singleWalls = builder.GetNode<Node3D>("Room_1_0").GetNode<MultiMeshInstance3D>("Walls/WallsMesh");
        Check(singleWalls.Multimesh.InstanceCount == 5,
            $"Room_1_0 has 5 wall segments: one shared side punched into 2, three solid (got {singleWalls.Multimesh.InstanceCount})");

        builder.ClearGenerated();
        Check(builder.GetGeneratedRooms().Count == 0, "ClearGenerated removes all rooms");

        GD.Print(_failures == 0 ? "ROOM_GRID_VALIDATION_PASS" : $"ROOM_GRID_VALIDATION_FAIL ({_failures} failures)");
        GetTree().Quit(_failures == 0 ? 0 : 1);
    }

    private void CheckRoomPosition(RoomGridBuilder builder, string roomName, Vector3 expected)
    {
        var room = builder.GetNodeOrNull<Node3D>(roomName);
        Check(room != null && room.Position.IsEqualApprox(expected),
            $"{roomName} at {expected} (got {room?.Position})");
    }

    private void CheckDoorwayGap(Node3D room, float expectedZ, bool alongX)
    {
        var collision = room.GetNode<StaticBody3D>("Collision");
        int matches = 0;
        foreach (Node child in collision.GetChildren())
        {
            if (child is not CollisionShape3D shape || shape.Shape is not BoxShape3D box)
                continue;
            if (!Mathf.IsEqualApprox(shape.Position.Z, expectedZ) || !Mathf.IsEqualApprox(box.Size.X, 18f))
                continue;
            if (Mathf.IsEqualApprox(shape.Position.X, -11f) || Mathf.IsEqualApprox(shape.Position.X, 11f))
                matches++;
        }
        Check(matches == 2, $"{room.Name} +Z/-Z doorway split into two 18-long wall slabs at z={expectedZ} (matched {matches})");
    }

    private void Check(bool condition, string what)
    {
        if (condition)
            GD.Print($"PASS: {what}");
        else
        {
            _failures++;
            GD.Print($"FAIL: {what}");
        }
    }
}
