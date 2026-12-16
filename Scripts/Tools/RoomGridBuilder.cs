using Godot;
using System.Collections.Generic;

/// <summary>
/// Editor tool node that generates a grid of dungeon rooms beneath itself.
/// The room_grid_builder editor plugin drives Generate()/ClearGenerated() from
/// its dock panel; the [Export] fields are the serialized variables saved in
/// the scene (Room Tile Amount x/z, grid size, tile size, doorway width, ...).
/// Generated rooms are plain scene nodes (owner is set to the edited scene
/// root), so they save into the .tscn and cost nothing at runtime.
/// Each room follows the existing per-room hierarchy:
///   Room_i_j (Node3D)
///     Collision (StaticBody3D: floor slab + wall slabs)
///     Walls     (Node3D: one MultiMeshInstance3D with all wall segments)
///     Floor     (Node3D: single BoxMesh MeshInstance3D)
/// Sides shared with a neighboring grid room get a centered doorway gap in
/// both the wall multimesh and the collision slabs when AutoDoorways is on.
/// </summary>
[Tool]
public partial class RoomGridBuilder : Node3D
{
    public const string GeneratedMeta = "room_grid_generated";
    public const string DefaultWallMeshPath = "res://Models/Optimized/stone_wall.res";

    // Matches the hand-built rooms in player_controller_test.tscn.
    public static readonly Color FloorColor = new Color(0.2462f, 0.111f, 0.0197f);

    [Export] public Vector2I RoomTileAmount = new Vector2I(1, 1); // Room Tile Amount x, z
    [Export] public Vector2I GridSize = new Vector2I(1, 1);        // rooms in x, z
    [Export] public float TileSize = 20f;
    [Export] public float RoomGap = 0f;
    [Export] public float WallHeight = 4f;
    [Export] public float WallThickness = 1f;
    [Export] public float FloorThickness = 0.169f;
    [Export] public float DoorwayWidth = 4f;
    [Export] public bool AutoDoorways = true;
    [Export] public Mesh WallMesh;

    public float RoomWidth => Mathf.Max(1, RoomTileAmount.X) * TileSize;
    public float RoomDepth => Mathf.Max(1, RoomTileAmount.Y) * TileSize;

    public override void _Ready()
    {
        if (WallMesh == null)
            WallMesh = GD.Load<Mesh>(DefaultWallMeshPath);
    }

    public static string RoomName(int x, int z) => $"Room_{x}_{z}";

    public List<Node3D> GetGeneratedRooms()
    {
        var rooms = new List<Node3D>();
        foreach (Node child in GetChildren())
            if (child is Node3D node && child.HasMeta(GeneratedMeta))
                rooms.Add(node);
        return rooms;
    }

    // GDScript-friendly count (List<T> return values are not bound to GDScript).
    public int GeneratedRoomCount => GetGeneratedRooms().Count;

    /// <summary>Remove all previously generated rooms.</summary>
    public void ClearGenerated()
    {
        foreach (Node child in GetChildren())
        {
            if (child.HasMeta(GeneratedMeta))
            {
                RemoveChild(child);
                child.QueueFree();
            }
        }
    }

    /// <summary>Rebuild the whole room grid from the serialized fields.</summary>
    public void Generate()
    {
        ClearGenerated();

        Mesh mesh = WallMesh ?? GD.Load<Mesh>(DefaultWallMeshPath);
        if (mesh == null)
        {
            GD.PushError($"{nameof(RoomGridBuilder)}: wall mesh '{DefaultWallMeshPath}' failed to load.");
            return;
        }

        int gridX = Mathf.Max(1, GridSize.X);
        int gridZ = Mathf.Max(1, GridSize.Y);
        float w = RoomWidth;
        float d = RoomDepth;
        float pitchX = w + RoomGap;
        float pitchZ = d + RoomGap;

        var floorMaterial = new StandardMaterial3D { AlbedoColor = FloorColor };
        Node owner = Engine.IsEditorHint() ? GetTree()?.EditedSceneRoot : null;

        for (int i = 0; i < gridX; i++)
        {
            for (int j = 0; j < gridZ; j++)
            {
                var room = new Node3D
                {
                    Name = RoomName(i, j),
                    Position = new Vector3(i * pitchX, 0, j * pitchZ),
                };
                room.SetMeta(GeneratedMeta, true);
                BuildRoom(room, w, d, mesh, floorMaterial,
                    hasXNeg: i > 0, hasXPos: i < gridX - 1,
                    hasZNeg: j > 0, hasZPos: j < gridZ - 1);
                AddChild(room);
                if (owner != null)
                    SetOwnerRecursive(room, owner);
            }
        }
    }

    private void BuildRoom(Node3D room, float w, float d, Mesh wallMesh, Material floorMaterial,
        bool hasXNeg, bool hasXPos, bool hasZNeg, bool hasZPos)
    {
        float t = Mathf.Max(0.01f, WallThickness);
        float h = Mathf.Max(0.01f, WallHeight);
        float halfW = w / 2f;
        float halfD = d / 2f;
        float door = AutoDoorways ? Mathf.Max(0f, DoorwayWidth) : 0f;

        // Floor: one combined BoxMesh per room, top surface at y = 0.
        var floorRoot = new Node3D { Name = "Floor" };
        var floorMesh = new BoxMesh { Size = new Vector3(w, FloorThickness, d), Material = floorMaterial };
        floorRoot.AddChild(new MeshInstance3D
        {
            Name = "Floor",
            Mesh = floorMesh,
            Position = new Vector3(0, -FloorThickness / 2f, 0),
        });
        room.AddChild(floorRoot);

        // Walls: a single MultiMeshInstance3D holding every wall segment.
        var wallsRoot = new Node3D { Name = "Walls" };
        var multiMesh = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            Mesh = wallMesh,
        };
        var wallTransforms = new List<Transform3D>();

        var collision = new StaticBody3D { Name = "Collision" };
        AddBoxShape(collision, new Vector3(w, 1f, d), new Vector3(0, -0.5f, 0));

        Aabb aabb = wallMesh.GetAabb();
        Vector3 meshCenter = aabb.GetCenter();

        // Wall segments are inset inside the room perimeter so two adjacent
        // rooms never overlap wall geometry on a shared edge.
        AddEdge(wallTransforms, collision, alongX: true, halfW, edgeZ: -halfD, inset: +t / 2f,
            punched: AutoDoorways && hasZNeg, door, aabb, meshCenter, t, h);
        AddEdge(wallTransforms, collision, alongX: true, halfW, edgeZ: +halfD, inset: -t / 2f,
            punched: AutoDoorways && hasZPos, door, aabb, meshCenter, t, h);
        AddEdge(wallTransforms, collision, alongX: false, halfD, edgeZ: -halfW, inset: +t / 2f,
            punched: AutoDoorways && hasXNeg, door, aabb, meshCenter, t, h);
        AddEdge(wallTransforms, collision, alongX: false, halfD, edgeZ: +halfW, inset: -t / 2f,
            punched: AutoDoorways && hasXPos, door, aabb, meshCenter, t, h);

        multiMesh.InstanceCount = wallTransforms.Count;
        for (int k = 0; k < wallTransforms.Count; k++)
            multiMesh.SetInstanceTransform(k, wallTransforms[k]);
        wallsRoot.AddChild(new MultiMeshInstance3D { Name = "WallsMesh", Multimesh = multiMesh });
        room.AddChild(wallsRoot);
        room.AddChild(collision);
    }

    /// <summary>
    /// Add the wall segment(s) for one room edge. When punched, the centered
    /// doorway gap splits the edge into two segments (wall + collision).
    /// </summary>
    private void AddEdge(List<Transform3D> wallTransforms, StaticBody3D collision,
        bool alongX, float half, float edgeZ, float inset, bool punched, float door,
        Aabb aabb, Vector3 meshCenter, float t, float h)
    {
        float fixedCoord = edgeZ + inset; // wall center line, inset into the room
        float gap = punched ? Mathf.Min(door, half * 2f) : 0f;

        for (int s = 0; s < (gap > 0f ? 2 : 1); s++)
        {
            float from = s == 0 ? -half : gap / 2f;
            float to = s == 0 ? -gap / 2f : half;
            if (to - from <= 0f)
                continue;
            AddWallSegment(wallTransforms, collision, alongX, fixedCoord, from, to, aabb, meshCenter, t, h);
        }
    }

    private void AddWallSegment(List<Transform3D> wallTransforms, StaticBody3D collision,
        bool alongX, float fixedCoord, float from, float to,
        Aabb aabb, Vector3 meshCenter, float t, float h)
    {
        float len = to - from;
        // Mesh space: X = wall length, Y = height, Z = thickness.
        var scale = new Vector3(
            (alongX ? len : t) / aabb.Size.X,
            h / aabb.Size.Y,
            (alongX ? t : len) / aabb.Size.Z);
        Basis basis = alongX ? Basis.Identity : new Basis(Vector3.Up, Mathf.Pi / 2f);
        Basis scaled = basis * Basis.FromScale(scale);
        Vector3 center = alongX
            ? new Vector3((from + to) / 2f, h / 2f, fixedCoord)
            : new Vector3(fixedCoord, h / 2f, (from + to) / 2f);
        wallTransforms.Add(new Transform3D(scaled, center - scaled * meshCenter));

        Vector3 boxSize = alongX ? new Vector3(len, h, t) : new Vector3(t, h, len);
        AddBoxShape(collision, boxSize, center);
    }

    private static void AddBoxShape(StaticBody3D body, Vector3 size, Vector3 center)
    {
        body.AddChild(new CollisionShape3D
        {
            Shape = new BoxShape3D { Size = size },
            Position = center,
        });
    }

    private static void SetOwnerRecursive(Node node, Node owner)
    {
        node.Owner = owner;
        foreach (Node child in node.GetChildren())
            SetOwnerRecursive(child, owner);
    }
}
