using Godot;
using System.Collections.Generic;

/// <summary>
/// Headless checks for the RoomGridBuilder tool: instantiates it with known
/// serialized values, fills a grid, places and removes single cells, and
/// asserts room count, positions, floor sizes, wall segment counts, doorway
/// gaps, cell picking and the legacy-room adoption path. Prints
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
        builder.FillGrid();

        List<Node3D> rooms = builder.GetGeneratedRooms();
        Check(rooms.Count == 4, $"4 rooms generated (got {rooms.Count})");
        Check(builder.Rooms.Count == 4, $"4 cells in the cell list (got {builder.Rooms.Count})");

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
        builder.FillGrid();
        CheckRoomPosition(builder, "Room_1_0", new Vector3(30, 0, 0));
        var singleWalls = builder.GetNode<Node3D>("Room_1_0").GetNode<MultiMeshInstance3D>("Walls/WallsMesh");
        Check(singleWalls.Multimesh.InstanceCount == 5,
            $"Room_1_0 has 5 wall segments: one shared side punched into 2, three solid (got {singleWalls.Multimesh.InstanceCount})");

        builder.ClearGenerated();
        Check(builder.GetGeneratedRooms().Count == 0, "ClearGenerated removes all rooms");
        Check(builder.Rooms.Count == 2, "ClearGenerated keeps the cell list");

        // ---- single-cell placement: L-shape of 20x20 rooms at cells (0,0), (1,0), (0,1)
        builder.RoomGap = 0f;
        builder.ClearRooms();
        Check(builder.Rooms.Count == 0, "ClearRooms empties the cell list");

        builder.AddRoom(new Vector2I(0, 0));
        builder.AddRoom(new Vector2I(1, 0));
        builder.AddRoom(new Vector2I(0, 1));
        Check(builder.GeneratedRoomCount == 3, $"3 rooms after three AddRoom calls (got {builder.GeneratedRoomCount})");
        builder.AddRoom(new Vector2I(1, 0)); // already occupied: no-op
        Check(builder.Rooms.Count == 3, "AddRoom on an occupied cell does not duplicate it");

        // Room_0_0 shares +X and +Z: 2 punched sides (2 segments each) + 2 solid = 6.
        CheckWallSegments(builder, "Room_0_0", 6);
        // The two outer rooms share one side each: 2 + 3 = 5.
        CheckWallSegments(builder, "Room_1_0", 5);
        CheckWallSegments(builder, "Room_0_1", 5);

        // Removing the +X neighbor closes Room_0_0's +X wall again.
        builder.RemoveRoom(new Vector2I(1, 0));
        Check(builder.GeneratedRoomCount == 2, $"2 rooms after RemoveRoom (got {builder.GeneratedRoomCount})");
        Check(builder.GetNodeOrNull("Room_1_0") == null, "Room_1_0 node is gone");
        CheckWallSegments(builder, "Room_0_0", 5);
        builder.RemoveRoom(new Vector2I(5, 5)); // empty cell: no-op
        Check(builder.Rooms.Count == 2, "RemoveRoom on an empty cell keeps the cell list");

        // ---- cell picking on the floor plane (local space)
        Check(builder.TryGetCellFromRay(new Vector3(25, 10, 0), Vector3.Down, out Vector2I picked)
            && picked == new Vector2I(1, 0), $"downward ray at x=25 hits cell (1,0) (got {picked})");
        Check(builder.TryGetCellFromRay(new Vector3(-25, 10, -5), Vector3.Down, out picked)
            && picked == new Vector2I(-1, 0), $"downward ray at x=-25 hits cell (-1,0) (got {picked})");
        Check(!builder.TryGetCellFromRay(new Vector3(0, 10, 0), Vector3.Up, out _),
            "ray pointing away from the floor hits nothing");
        Check(!builder.TryGetCellFromRay(new Vector3(0, 10, 0), Vector3.Right, out _),
            "ray parallel to the floor hits nothing");

        // ---- undo snapshot encoding
        string encoded = builder.GetRoomsString();
        Check(encoded == "0,0;0,1", $"cells encode as \"0,0;0,1\" (got \"{encoded}\")");
        builder.SetRoomsFromString("2,3;-1,4");
        Check(builder.Rooms.Count == 2 && builder.HasRoom(new Vector2I(2, 3)) && builder.HasRoom(new Vector2I(-1, 4)),
            "SetRoomsFromString replaces the cell list");
        CheckRoomPosition(builder, "Room_-1_4", new Vector3(-20, 0, 80));
        builder.SetRoomsFromString("");
        Check(builder.Rooms.Count == 0 && builder.GeneratedRoomCount == 0, "empty snapshot clears everything");

        // ---- legacy scenes: rooms saved as children get adopted into the cell list
        var legacy = new RoomGridBuilder();
        AddChild(legacy);
        var legacyRoom = new Node3D { Name = "Room_2_3" };
        legacyRoom.SetMeta(RoomGridBuilder.GeneratedMeta, true);
        legacy.AddChild(legacyRoom);
        legacy.AddChild(new Node3D { Name = "HandPlaced" });
        Check(legacy.AdoptExistingRooms(), "AdoptExistingRooms finds legacy generated rooms");
        Check(legacy.Rooms.Count == 1 && legacy.HasRoom(new Vector2I(2, 3)),
            $"only the generated room is adopted (got {legacy.Rooms.Count})");
        legacy.Generate();
        Check(legacy.GeneratedRoomCount == 1, "adopted cell regenerates one room");

        builder.ClearRooms();
        Check(builder.GetGeneratedRooms().Count == 0, "ClearRooms removes all rooms");

        GD.Print(_failures == 0 ? "ROOM_GRID_VALIDATION_PASS" : $"ROOM_GRID_VALIDATION_FAIL ({_failures} failures)");
        GetTree().Quit(_failures == 0 ? 0 : 1);
    }

    private void CheckRoomPosition(RoomGridBuilder builder, string roomName, Vector3 expected)
    {
        var room = builder.GetNodeOrNull<Node3D>(roomName);
        Check(room != null && room.Position.IsEqualApprox(expected),
            $"{roomName} at {expected} (got {room?.Position})");
    }

    private void CheckWallSegments(RoomGridBuilder builder, string roomName, int expected)
    {
        var wallsMesh = builder.GetNodeOrNull<MultiMeshInstance3D>($"{roomName}/Walls/WallsMesh");
        Check(wallsMesh != null && wallsMesh.Multimesh.InstanceCount == expected,
            $"{roomName} has {expected} wall segments (got {wallsMesh?.Multimesh.InstanceCount})");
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