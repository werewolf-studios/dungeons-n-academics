using Godot;
using System.Collections.Generic;

/// <summary>
/// Headless checks for the RoomGridBuilder tool: instantiates it with known
/// serialized values, fills a grid, places and removes single cells, and
/// asserts room count, positions, floor sizes, wall segment counts, doorway
/// gaps, wall extents, cell picking, incremental rebuilds, doors and the
/// legacy-room adoption path. Prints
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
        builder.AutoDoors = false; // this block checks plain DoorwayWidth gaps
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

        // ---- wall geometry: a solid edge spans the whole edge, and walls on the
        // X-parallel edges run along Z instead of across the room.
        var geo = new RoomGridBuilder();
        AddChild(geo);
        geo.RoomTileAmount = new Vector2I(1, 1);
        geo.TileSize = 20f;
        geo.RoomGap = 0f;
        geo.WallHeight = 4f;
        geo.WallThickness = 1f;
        geo.DoorwayWidth = 4f;
        geo.AutoDoorways = false;
        geo.AutoDoors = false;
        geo.AddRoom(new Vector2I(0, 0));

        StaticBody3D sealedCollision = geo.GetNode<StaticBody3D>("Room_0_0/Collision");
        Check(sealedCollision.GetChildCount() == 5,
            $"sealed room has 4 wall slabs + floor (got {sealedCollision.GetChildCount()})");
        CheckWallBox(sealedCollision, new Vector3(0, 2, -9.5f), new Vector3(20, 4, 1), "-Z solid edge");
        CheckWallBox(sealedCollision, new Vector3(0, 2, 9.5f), new Vector3(20, 4, 1), "+Z solid edge");
        CheckWallBox(sealedCollision, new Vector3(-9.5f, 2, 0), new Vector3(1, 4, 20), "-X solid edge");
        CheckWallBox(sealedCollision, new Vector3(9.5f, 2, 0), new Vector3(1, 4, 20), "+X solid edge");

        geo.AutoDoorways = true;
        geo.AddRoom(new Vector2I(1, 0));
        StaticBody3D linkedCollision = geo.GetNode<StaticBody3D>("Room_0_0/Collision");
        Check(linkedCollision.GetChildCount() == 6,
            $"room with one neighbor has 5 wall slabs + floor (got {linkedCollision.GetChildCount()})");
        CheckWallBox(linkedCollision, new Vector3(9.5f, 2, -6f), new Vector3(1, 4, 8), "+X edge before the doorway");
        CheckWallBox(linkedCollision, new Vector3(9.5f, 2, 6f), new Vector3(1, 4, 8), "+X edge after the doorway");

        // The wall instances use those same segment ranges. Their transforms are
        // checked directly: multimesh instance data is not readable in headless runs.
        Aabb wallAabb = GD.Load<Mesh>(RoomGridBuilder.DefaultWallMeshPath).GetAabb();
        CheckWallTransform(wallAabb, alongX: true, -9.5f, -10f, 10f,
            new Vector3(0, 2, -9.5f), new Vector3(20, 4, 1), "-Z edge wall instance");
        CheckWallTransform(wallAabb, alongX: false, -9.5f, -10f, 10f,
            new Vector3(-9.5f, 2, 0), new Vector3(1, 4, 20), "-X edge wall instance");
        CheckWallTransform(wallAabb, alongX: false, 9.5f, -10f, -2f,
            new Vector3(9.5f, 2, -6f), new Vector3(1, 4, 8), "+X doorway wall instance");

        builder.ClearRooms();
        Check(builder.GetGeneratedRooms().Count == 0, "ClearRooms removes all rooms");

        // ---- incremental rebuild: only rooms whose cell, doorway links or
        // geometry changed are replaced; untouched rooms keep their hand edits.
        var inc = new RoomGridBuilder();
        AddChild(inc);
        inc.RoomTileAmount = new Vector2I(1, 1);
        inc.TileSize = 20f;
        inc.RoomGap = 0f;
        inc.WallHeight = 4f;
        inc.WallThickness = 1f;
        inc.DoorwayWidth = 4f;
        inc.AutoDoorways = true;
        inc.AutoDoors = false;
        inc.SetRoomsFromString("0,0;1,0;5,5");

        Node3D incA = inc.GetNode<Node3D>("Room_0_0");
        Node3D incFar = inc.GetNode<Node3D>("Room_5_5");
        incFar.AddChild(new Node3D { Name = "HandEdit" });

        // A room far away changes nothing for the existing ones.
        inc.AddRoom(new Vector2I(9, 9));
        Check(inc.GetNode<Node3D>("Room_0_0") == incA, "room without changed links is not rebuilt");
        Check(inc.GetNode<Node3D>("Room_5_5") == incFar && incFar.GetNodeOrNull("HandEdit") != null,
            "hand edit inside an untouched room survives");

        // Removing the +X neighbor closes Room_0_0's doorway: it is rebuilt,
        // while the far room stays as it is.
        inc.RemoveRoom(new Vector2I(1, 0));
        Check(inc.GetNodeOrNull("Room_1_0") == null, "removed room node is gone");
        Check(inc.GetNode<Node3D>("Room_0_0") != incA, "room whose doorway links changed is rebuilt");
        CheckWallSegments(inc, "Room_0_0", 4);
        Check(inc.GetNode<Node3D>("Room_5_5") == incFar, "neighbor change does not rebuild far rooms");

        // The cell pitch only moves rooms: a gap change rebuilds nothing.
        inc.RoomGap = 5f;
        inc.SyncRooms();
        Check(inc.GetNode<Node3D>("Room_5_5") == incFar, "gap change does not rebuild rooms");
        CheckRoomPosition(inc, "Room_5_5", new Vector3(125, 0, 125));

        // A geometry change touches every room.
        inc.WallHeight = 6f;
        inc.SyncRooms();
        Check(inc.GetNode<Node3D>("Room_5_5") != incFar, "wall height change rebuilds every room");

        // Generate() replaces everything, keeping the cell list.
        Node3D beforeGenerate = inc.GetNode<Node3D>("Room_0_0");
        inc.Generate();
        Check(inc.GetNode<Node3D>("Room_0_0") != beforeGenerate, "Generate replaces every room");
        Check(inc.GeneratedRoomCount == 3, $"Generate keeps the cell list (got {inc.GeneratedRoomCount})");

        // ---- doors: one per shared wall, the gap cut to the door frame, locked, no teleport
        var doorScene = GD.Load<PackedScene>(RoomGridBuilder.DefaultDoorScenePath);
        Check(doorScene != null, "default door scene loads");
        Node doorProbe = doorScene.Instantiate();
        bool doorMeasured = RoomGridBuilder.TryGetVisualBounds(doorProbe, out Aabb doorBounds);
        doorProbe.Free();
        Check(doorMeasured && doorBounds.Size.X > 1f,
            $"door scene has a visible frame ({doorBounds.Size.X:0.00} wide, {doorBounds.Size.Y:0.00} tall)");
        float frameWidth = doorBounds.Size.X;

        var withDoors = new RoomGridBuilder();
        AddChild(withDoors);
        withDoors.RoomTileAmount = new Vector2I(1, 1);
        withDoors.TileSize = 20f;
        withDoors.RoomGap = 0f;
        withDoors.WallHeight = 4f;
        withDoors.WallThickness = 1f;
        withDoors.DoorwayWidth = 4f; // ignored while doors are on
        withDoors.AutoDoorways = true;
        withDoors.AutoDoors = true;
        withDoors.SetRoomsFromString("0,0;1,0");

        Check(withDoors.GeneratedDoorCount == 1, $"touching rooms share one door (got {withDoors.GeneratedDoorCount})");
        var sharedDoor = withDoors.GetNodeOrNull<Door>("Room_0_0/DoorXPos");
        Check(sharedDoor != null, "the lower-cell room owns the shared door");
        Check(withDoors.GetNodeOrNull("Room_1_0/DoorXNeg") == null, "the neighbour does not get a second door");
        if (sharedDoor != null)
        {
            Check(sharedDoor.Position.IsEqualApprox(new Vector3(10f, withDoors.DoorYOffset, 0f)),
                $"door sits on the wall between the rooms (got {sharedDoor.Position})");
            Check(sharedDoor.Basis.Z.IsEqualApprox(new Vector3(-1f, 0f, 0f)),
                $"door faces into the lower-cell room (got {sharedDoor.Basis.Z})");
            Check(sharedDoor.StartsLocked && !sharedDoor.IsOpen, "generated door starts locked");
            Check(!sharedDoor.TeleportEnabled, "generated door does not teleport");
        }

        // The doorway gap is cut to the door frame, not to DoorwayWidth.
        float segment = (20f - frameWidth) / 2f;
        float offset = frameWidth / 2f + segment / 2f;
        StaticBody3D doorRoomCollision = withDoors.GetNode<StaticBody3D>("Room_0_0/Collision");
        CheckWallBox(doorRoomCollision, new Vector3(9.5f, 2f, -offset), new Vector3(1f, 4f, segment),
            "wall before the door frame");
        CheckWallBox(doorRoomCollision, new Vector3(9.5f, 2f, offset), new Vector3(1f, 4f, segment),
            "wall after the door frame");

        // Rooms separated by a gap get a door in each of their own openings.
        withDoors.RoomGap = 5f;
        withDoors.SyncRooms();
        Check(withDoors.GeneratedDoorCount == 2, $"separated rooms get a door each (got {withDoors.GeneratedDoorCount})");
        var ownDoor = withDoors.GetNodeOrNull<Door>("Room_0_0/DoorXPos");
        var neighbourDoor = withDoors.GetNodeOrNull<Door>("Room_1_0/DoorXNeg");
        Check(ownDoor != null && ownDoor.Position.IsEqualApprox(new Vector3(9.5f, withDoors.DoorYOffset, 0f)),
            $"door sits in the room's own wall (got {ownDoor?.Position})");
        Check(neighbourDoor != null && neighbourDoor.Position.IsEqualApprox(new Vector3(-9.5f, withDoors.DoorYOffset, 0f)),
            $"neighbour door sits in its own wall (got {neighbourDoor?.Position})");

        // Doors off: no doors, and the gap goes back to DoorwayWidth.
        withDoors.AutoDoors = false;
        withDoors.SyncRooms();
        Check(withDoors.GeneratedDoorCount == 0, "AutoDoors off removes the doors");
        CheckWallBox(withDoors.GetNode<StaticBody3D>("Room_0_0/Collision"), new Vector3(9.5f, 2f, -6f),
            new Vector3(1f, 4f, 8f), "doorway without doors uses DoorwayWidth");

        // Unlocked doors start open.
        withDoors.AutoDoors = true;
        withDoors.DoorsStartLocked = false;
        withDoors.SyncRooms();
        var openDoor = withDoors.GetNodeOrNull<Door>("Room_0_0/DoorXPos");
        Check(openDoor != null && openDoor.IsOpen, "door starts open when DoorsStartLocked is off");

        // ---- undo replay order: the dock restores the old values before it
        // rebuilds, which only works because undo operations replay in
        // registration order. Locked in here so an engine change cannot break
        // it silently.
        Check(UndoOrder(false) == "AB", $"undo operations replay in registration order (got {UndoOrder(false)})");
        Check(UndoOrder(true) == "BA", $"backward undo operations replay in reverse order (got {UndoOrder(true)})");

        GD.Print(_failures == 0 ? "ROOM_GRID_VALIDATION_PASS" : $"ROOM_GRID_VALIDATION_FAIL ({_failures} failures)");
        GetTree().Quit(_failures == 0 ? 0 : 1);
    }

    private readonly List<string> _orderLog = new List<string>();

    public void RecordA() => _orderLog.Add("A");

    public void RecordB() => _orderLog.Add("B");

    /// <summary>Order in which UndoRedo replays two undo operations registered as A, B.</summary>
    private string UndoOrder(bool backward)
    {
        var undoRedo = new UndoRedo();
        undoRedo.CreateAction("order probe", UndoRedo.MergeMode.Disable, backward);
        undoRedo.AddDoMethod(new Callable(this, new StringName("RecordA")));
        undoRedo.AddUndoMethod(new Callable(this, new StringName("RecordA")));
        undoRedo.AddUndoMethod(new Callable(this, new StringName("RecordB")));
        undoRedo.CommitAction();
        _orderLog.Clear();
        undoRedo.Undo();
        return string.Join("", _orderLog);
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

    /// <summary>Assert the room has a wall collision slab with this center and size.</summary>
    private void CheckWallBox(StaticBody3D collision, Vector3 expectedCenter, Vector3 expectedSize, string what)
    {
        bool found = false;
        foreach (Node child in collision.GetChildren())
        {
            if (child is not CollisionShape3D shape || shape.Shape is not BoxShape3D box)
                continue;
            if (shape.Position.IsEqualApprox(expectedCenter) && box.Size.IsEqualApprox(expectedSize))
            {
                found = true;
                break;
            }
        }
        Check(found, $"{what} has a {expectedSize} slab at {expectedCenter}");
    }

    /// <summary>Assert where a wall instance lands and how large it is.</summary>
    private void CheckWallTransform(Aabb meshAabb, bool alongX, float fixedCoord, float from, float to,
        Vector3 expectedCenter, Vector3 expectedSize, string what)
    {
        Transform3D xf = RoomGridBuilder.WallSegmentTransform(alongX, fixedCoord, from, to, meshAabb, 1f, 4f);
        Aabb wall = TransformAabb(xf, meshAabb);
        Check(wall.GetCenter().IsEqualApprox(expectedCenter) && wall.Size.IsEqualApprox(expectedSize),
            $"{what} is {expectedSize} centered at {expectedCenter} (got {wall.Size} centered at {wall.GetCenter()})");
    }

    /// <summary>Bounds of a mesh AABB under an instance transform.</summary>
    private static Aabb TransformAabb(Transform3D xf, Aabb aabb)
    {
        Vector3 half = aabb.Size / 2f;
        Basis b = xf.Basis;
        var size = new Vector3(
            Mathf.Abs(b.X.X) * half.X + Mathf.Abs(b.Y.X) * half.Y + Mathf.Abs(b.Z.X) * half.Z,
            Mathf.Abs(b.X.Y) * half.X + Mathf.Abs(b.Y.Y) * half.Y + Mathf.Abs(b.Z.Y) * half.Z,
            Mathf.Abs(b.X.Z) * half.X + Mathf.Abs(b.Y.Z) * half.Y + Mathf.Abs(b.Z.Z) * half.Z) * 2f;
        return new Aabb(xf * aabb.GetCenter() - size / 2f, size);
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