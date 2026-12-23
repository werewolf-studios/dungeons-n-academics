using Godot;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

/// <summary>
/// Editor tool node that generates dungeon rooms beneath itself, one room per
/// occupied grid cell. The room_grid_builder editor plugin drives
/// Generate()/FillGrid()/AddRoom()/RemoveRoom()/ClearRooms() from its dock
/// panel and from viewport clicks; the [Export] fields are the serialized
/// variables saved in the scene (Room Tile Amount x/z, grid size, tile size,
/// doorway width, occupied cells, ...).
/// Generated rooms are plain scene nodes (owner is set to the edited scene
/// root), so they save into the .tscn and cost nothing at runtime.
/// Each room follows the existing per-room hierarchy:
///   Room_i_j (Node3D)
///     Collision (StaticBody3D: floor slab + wall slabs)
///     Walls     (Node3D: one MultiMeshInstance3D with all wall segments)
///     Floor     (Node3D: single BoxMesh MeshInstance3D)
/// A side gets a centered doorway gap in both the wall multimesh and the
/// collision slabs when AutoDoorways is on and the neighboring cell holds a
/// room. With AutoDoors on, every doorway also gets an instance of DoorScene
/// and the gap is cut to that door's frame width instead of DoorwayWidth.
/// SyncRooms() (used by every cell and field edit) rebuilds only the rooms
/// whose cell, doorway links or geometry changed, so hand-made edits in
/// untouched rooms survive; Generate() replaces every room.
/// </summary>
[Tool]
public partial class RoomGridBuilder : Node3D
{
    public const string GeneratedMeta = "room_grid_generated";
    public const string CellMeta = "room_grid_cell";
    public const string SignatureMeta = "room_grid_signature";
    public const string DefaultWallMeshPath = "res://Models/Optimized/stone_wall.res";
    public const string DefaultDoorScenePath = "res://Scenes/door.tscn";

    // Rooms closer than this share one door on the wall between them.
    private const float SharedWallEpsilon = 0.001f;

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

    /// <summary>Put a door in every doorway; the gap is then cut to that door's frame width.</summary>
    [Export] public bool AutoDoors = true;
    [Export] public PackedScene DoorScene;
    [Export] public bool DoorsStartLocked = true;
    /// <summary>Height of the door node above the room floor (door.tscn keeps its model 1.5 below its origin).</summary>
    [Export] public float DoorYOffset = 1f;

    /// <summary>Occupied grid cells; one room is generated per entry.</summary>
    [Export] public Godot.Collections.Array<Vector2I> Rooms = new Godot.Collections.Array<Vector2I>();

    public float RoomWidth => Mathf.Max(1, RoomTileAmount.X) * TileSize;
    public float RoomDepth => Mathf.Max(1, RoomTileAmount.Y) * TileSize;

    /// <summary>Distance between the centers of two neighboring cells along X.</summary>
    public float PitchX => Mathf.Max(0.001f, RoomWidth + RoomGap);

    /// <summary>Distance between the centers of two neighboring cells along Z.</summary>
    public float PitchZ => Mathf.Max(0.001f, RoomDepth + RoomGap);

    public override void _Ready()
    {
        if (WallMesh == null)
            WallMesh = GD.Load<Mesh>(DefaultWallMeshPath);
    }

    public static string RoomName(int x, int z) => $"Room_{x}_{z}";

    /// <summary>Parse a generated room node name back into its grid cell.</summary>
    public static bool TryParseRoomName(string name, out Vector2I cell)
    {
        cell = Vector2I.Zero;
        if (string.IsNullOrEmpty(name))
            return false;
        string[] parts = name.Split('_');
        if (parts.Length != 3 || parts[0] != "Room")
            return false;
        if (!int.TryParse(parts[1], out int x) || !int.TryParse(parts[2], out int z))
            return false;
        cell = new Vector2I(x, z);
        return true;
    }

    public bool HasRoom(Vector2I cell) => Rooms.Contains(cell);

    /// <summary>Center of a cell in this node's local space.</summary>
    public Vector3 CellToLocal(Vector2I cell) => new Vector3(cell.X * PitchX, 0f, cell.Y * PitchZ);

    /// <summary>
    /// Grid cell under a ray given in this node's local space. The floor plane
    /// is y = 0; a cell owns the area around its center, so the hit point is
    /// rounded to the nearest cell along each axis.
    /// </summary>
    public bool TryGetCellFromRay(Vector3 origin, Vector3 direction, out Vector2I cell)
    {
        cell = Vector2I.Zero;
        if (Mathf.IsZeroApprox(direction.Y))
            return false;
        float t = -origin.Y / direction.Y;
        if (t < 0f)
            return false;
        Vector3 hit = origin + direction * t;
        cell = new Vector2I(Mathf.RoundToInt(hit.X / PitchX), Mathf.RoundToInt(hit.Z / PitchZ));
        return true;
    }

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

    /// <summary>Door instances inside the generated rooms.</summary>
    public int GeneratedDoorCount
    {
        get
        {
            int count = 0;
            foreach (Node3D room in GetGeneratedRooms())
                foreach (Node child in room.GetChildren())
                    if (child is Door)
                        count++;
            return count;
        }
    }

    /// <summary>Occupied cells in a stable order (z first, then x).</summary>
    public List<Vector2I> SortedRooms()
    {
        var cells = new List<Vector2I>(Rooms);
        cells.Sort((a, b) => a.Y != b.Y ? a.Y.CompareTo(b.Y) : a.X.CompareTo(b.X));
        return cells;
    }

    /// <summary>Occupied cells as "x,z;x,z" (used for editor undo snapshots).</summary>
    public string GetRoomsString()
    {
        var parts = new List<string>();
        foreach (Vector2I cell in SortedRooms())
            parts.Add($"{cell.X},{cell.Y}");
        return string.Join(";", parts);
    }

    /// <summary>Replace the occupied cells with a "x,z;x,z" list and rebuild.</summary>
    public void SetRoomsFromString(string encoded)
    {
        var cells = new Godot.Collections.Array<Vector2I>();
        if (!string.IsNullOrEmpty(encoded))
        {
            foreach (string part in encoded.Split(';'))
            {
                if (part.Length == 0)
                    continue;
                string[] xy = part.Split(',');
                if (xy.Length == 2 && int.TryParse(xy[0], out int x) && int.TryParse(xy[1], out int z))
                    cells.Add(new Vector2I(x, z));
            }
        }
        Rooms = cells;
        SyncRooms();
    }

    /// <summary>
    /// Scenes saved before the cell list existed keep their rooms as children.
    /// Adopt those rooms into the cell list so the first rebuild keeps them.
    /// </summary>
    public bool AdoptExistingRooms()
    {
        bool adopted = false;
        foreach (Node child in GetChildren())
        {
            if (!child.HasMeta(GeneratedMeta))
                continue;
            if (TryParseRoomName(child.Name.ToString(), out Vector2I cell) && !Rooms.Contains(cell))
            {
                Rooms.Add(cell);
                adopted = true;
            }
        }
        return adopted;
    }

    /// <summary>Remove all previously generated rooms (the cell list is kept).</summary>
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

    /// <summary>Drop every occupied cell and remove all generated rooms.</summary>
    public void ClearRooms()
    {
        Rooms.Clear();
        ClearGenerated();
    }

    /// <summary>Replace every generated room from the occupied cells (hand edits are lost).</summary>
    public void Generate() => Rebuild(force: true);

    /// <summary>
    /// Bring the generated rooms in line with the occupied cells, rebuilding
    /// only the rooms whose cell, doorway links or geometry changed. Rooms that
    /// stay untouched keep their node and any hand-made edits inside them.
    /// </summary>
    public void SyncRooms() => Rebuild(force: false);

    private void Rebuild(bool force)
    {
        Mesh mesh = WallMesh ?? GD.Load<Mesh>(DefaultWallMeshPath);
        if (mesh == null)
        {
            GD.PushError($"{nameof(RoomGridBuilder)}: wall mesh '{DefaultWallMeshPath}' failed to load.");
            return;
        }

        // Map the rooms that already exist to their cell and drop the ones whose
        // cell is no longer occupied (plus leftovers of a duplicated cell).
        var existingByCell = new Dictionary<Vector2I, Node3D>();
        foreach (Node child in GetChildren())
        {
            if (!child.HasMeta(GeneratedMeta) || child is not Node3D room)
                continue;
            if (!TryGetRoomCell(room, out Vector2I cell) || !Rooms.Contains(cell) || existingByCell.ContainsKey(cell))
            {
                RemoveChild(room);
                room.QueueFree();
                continue;
            }
            existingByCell[cell] = room;
        }

        float w = RoomWidth;
        float d = RoomDepth;

        DoorSetup doors = GetDoorSetup();
        float doorwayGap = doors.Enabled ? doors.FrameWidth : Mathf.Max(0f, DoorwayWidth);

        var floorMaterial = new StandardMaterial3D { AlbedoColor = FloorColor };
        Node owner = Engine.IsEditorHint() ? GetTree()?.EditedSceneRoot : null;

        var handled = new HashSet<Vector2I>();
        foreach (Vector2I cell in SortedRooms())
        {
            if (!handled.Add(cell))
                continue; // the cell list may hold the same cell twice

            string signature = RoomSignature(cell, mesh, doors, doorwayGap);
            if (existingByCell.TryGetValue(cell, out Node3D existing))
            {
                if (!force && existing.GetMeta(SignatureMeta, "").AsString() == signature)
                {
                    // Nothing about this room changed; only its position may have.
                    existing.Position = CellToLocal(cell);
                    continue;
                }
                RemoveChild(existing);
                existing.QueueFree();
            }

            var room = new Node3D
            {
                Name = RoomName(cell.X, cell.Y),
                Position = CellToLocal(cell),
            };
            room.SetMeta(GeneratedMeta, true);
            room.SetMeta(CellMeta, cell);
            room.SetMeta(SignatureMeta, signature);
            BuildRoom(room, w, d, mesh, floorMaterial,
                hasXNeg: HasRoom(new Vector2I(cell.X - 1, cell.Y)),
                hasXPos: HasRoom(new Vector2I(cell.X + 1, cell.Y)),
                hasZNeg: HasRoom(new Vector2I(cell.X, cell.Y - 1)),
                hasZPos: HasRoom(new Vector2I(cell.X, cell.Y + 1)),
                doors, doorwayGap);
            AddChild(room);
            if (owner != null)
                SetOwnerRecursive(room, owner);
        }
    }

    /// <summary>Cell a generated room belongs to: its stored cell, or its name for older rooms.</summary>
    private static bool TryGetRoomCell(Node3D room, out Vector2I cell)
    {
        if (room.HasMeta(CellMeta))
        {
            cell = room.GetMeta(CellMeta).AsVector2I();
            return true;
        }
        return TryParseRoomName(room.Name.ToString(), out cell);
    }

    /// <summary>
    /// Everything that decides what the room at this cell contains: its doorway
    /// links, the room and wall dimensions, and the wall mesh. The cell pitch is
    /// left out on purpose: it only moves rooms, which needs no rebuild.
    /// </summary>
    private string RoomSignature(Vector2I cell, Mesh mesh, DoorSetup doors, float doorwayGap)
    {
        var sb = new StringBuilder();
        sb.Append(cell.X).Append(',').Append(cell.Y).Append('|');
        AppendSignatureValue(sb, RoomWidth);
        AppendSignatureValue(sb, RoomDepth);
        AppendSignatureValue(sb, WallHeight);
        AppendSignatureValue(sb, WallThickness);
        AppendSignatureValue(sb, FloorThickness);
        AppendSignatureValue(sb, doorwayGap);
        sb.Append(AutoDoorways ? '1' : '0');
        sb.Append(HasRoom(new Vector2I(cell.X - 1, cell.Y)) ? '1' : '0');
        sb.Append(HasRoom(new Vector2I(cell.X + 1, cell.Y)) ? '1' : '0');
        sb.Append(HasRoom(new Vector2I(cell.X, cell.Y - 1)) ? '1' : '0');
        sb.Append(HasRoom(new Vector2I(cell.X, cell.Y + 1)) ? '1' : '0');
        sb.Append('|');
        sb.Append(string.IsNullOrEmpty(mesh.ResourcePath)
            ? mesh.GetInstanceId().ToString(CultureInfo.InvariantCulture)
            : mesh.ResourcePath);
        sb.Append('|');
        sb.Append(doors.Enabled ? '1' : '0');
        sb.Append(doors.Shared ? '1' : '0');
        sb.Append(DoorsStartLocked ? '1' : '0');
        AppendSignatureValue(sb, DoorYOffset);
        AppendSignatureValue(sb, doors.FrameWidth);
        sb.Append(doors.SceneKey);
        return sb.ToString();
    }

    /// <summary>How the doors of one rebuild are placed.</summary>
    private readonly struct DoorSetup
    {
        public static readonly DoorSetup None = new DoorSetup(null, 0f, string.Empty, false);

        public readonly PackedScene Scene;
        public readonly float FrameWidth;
        public readonly string SceneKey;

        /// <summary>True when neighboring rooms touch, so a pair shares one door on the wall between them.</summary>
        public readonly bool Shared;

        public DoorSetup(PackedScene scene, float frameWidth, string sceneKey, bool shared)
        {
            Scene = scene;
            FrameWidth = frameWidth;
            SceneKey = sceneKey;
            Shared = shared;
        }

        public bool Enabled => Scene != null;
    }

    private DoorSetup GetDoorSetup()
    {
        if (!AutoDoors || !AutoDoorways)
            return DoorSetup.None;

        PackedScene scene = DoorScene ?? GD.Load<PackedScene>(DefaultDoorScenePath);
        if (scene == null)
        {
            GD.PushWarning($"{nameof(RoomGridBuilder)}: door scene '{DefaultDoorScenePath}' failed to load; doorways keep DoorwayWidth.");
            return DoorSetup.None;
        }
        if (!TryGetSceneWidth(scene, out float width))
        {
            GD.PushWarning($"{nameof(RoomGridBuilder)}: door scene '{scene.ResourcePath}' shows no meshes; doorways keep DoorwayWidth.");
            return DoorSetup.None;
        }

        string key = string.IsNullOrEmpty(scene.ResourcePath)
            ? scene.GetInstanceId().ToString(CultureInfo.InvariantCulture)
            : scene.ResourcePath;
        return new DoorSetup(scene, width, key, RoomGap <= SharedWallEpsilon);
    }

    private static bool TryGetSceneWidth(PackedScene scene, out float width)
    {
        width = 0f;
        Node instance = scene.Instantiate();
        bool measured = TryGetVisualBounds(instance, out Aabb bounds) && bounds.Size.X > 0.01f;
        if (measured)
            width = bounds.Size.X;
        instance.Free();
        return measured;
    }

    /// <summary>Bounds of everything visible under a node, in that node's own space.</summary>
    public static bool TryGetVisualBounds(Node root, out Aabb bounds)
    {
        bool found = false;
        bounds = default;
        if (root is VisualInstance3D rootVisual)
        {
            bounds = rootVisual.GetAabb();
            found = true;
        }
        foreach (Node node in root.FindChildren("*", "VisualInstance3D", true, false))
        {
            if (node is not VisualInstance3D visual)
                continue;
            Aabb placed = TransformAabb(TransformRelativeTo(visual, root), visual.GetAabb());
            bounds = found ? bounds.Merge(placed) : placed;
            found = true;
        }
        return found;
    }

    private static Transform3D TransformRelativeTo(Node node, Node root)
    {
        Transform3D xf = Transform3D.Identity;
        for (Node current = node; current != null && current != root; current = current.GetParent())
            if (current is Node3D node3D)
                xf = node3D.Transform * xf;
        return xf;
    }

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

    private static void AppendSignatureValue(StringBuilder sb, float value)
        => sb.Append(value.ToString("R", CultureInfo.InvariantCulture)).Append('|');

    /// <summary>Fill the GridSize rectangle with rooms, replacing the current cells.</summary>
    public void FillGrid()
    {
        int gridX = Mathf.Max(1, GridSize.X);
        int gridZ = Mathf.Max(1, GridSize.Y);
        var cells = new Godot.Collections.Array<Vector2I>();
        for (int i = 0; i < gridX; i++)
            for (int j = 0; j < gridZ; j++)
                cells.Add(new Vector2I(i, j));
        Rooms = cells;
        SyncRooms();
    }

    /// <summary>Add one room at a cell and rebuild.</summary>
    public void AddRoom(Vector2I cell)
    {
        if (Rooms.Contains(cell))
            return;
        Rooms.Add(cell);
        SyncRooms();
    }

    /// <summary>Remove the room at a cell and rebuild.</summary>
    public void RemoveRoom(Vector2I cell)
    {
        if (!Rooms.Remove(cell))
            return;
        SyncRooms();
    }

    private void BuildRoom(Node3D room, float w, float d, Mesh wallMesh, Material floorMaterial,
        bool hasXNeg, bool hasXPos, bool hasZNeg, bool hasZPos, DoorSetup doors, float doorwayGap)
    {
        float t = Mathf.Max(0.01f, WallThickness);
        float h = Mathf.Max(0.01f, WallHeight);
        float halfW = w / 2f;
        float halfD = d / 2f;
        float door = AutoDoorways ? doorwayGap : 0f;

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

        // Wall segments are inset inside the room perimeter so two adjacent
        // rooms never overlap wall geometry on a shared edge.
        AddEdge(wallTransforms, collision, alongX: true, halfW, edgeZ: -halfD, inset: +t / 2f,
            punched: AutoDoorways && hasZNeg, door, aabb, t, h);
        AddEdge(wallTransforms, collision, alongX: true, halfW, edgeZ: +halfD, inset: -t / 2f,
            punched: AutoDoorways && hasZPos, door, aabb, t, h);
        AddEdge(wallTransforms, collision, alongX: false, halfD, edgeZ: -halfW, inset: +t / 2f,
            punched: AutoDoorways && hasXNeg, door, aabb, t, h);
        AddEdge(wallTransforms, collision, alongX: false, halfD, edgeZ: +halfW, inset: -t / 2f,
            punched: AutoDoorways && hasXPos, door, aabb, t, h);

        multiMesh.InstanceCount = wallTransforms.Count;
        for (int k = 0; k < wallTransforms.Count; k++)
            multiMesh.SetInstanceTransform(k, wallTransforms[k]);
        wallsRoot.AddChild(new MultiMeshInstance3D { Name = "WallsMesh", Multimesh = multiMesh });
        room.AddChild(wallsRoot);
        room.AddChild(collision);

        if (doors.Enabled)
            AddDoors(room, doors, hasXNeg, hasXPos, hasZNeg, hasZPos, t);
    }

    /// <summary>
    /// Door instances for this room's doorways. Rooms that touch share one door
    /// on the wall between them, owned by the room with the lower cell; rooms
    /// separated by a gap get a door in each of their own openings. Every door
    /// faces into the room it belongs to, so the leaf swings into that room.
    /// </summary>
    private void AddDoors(Node3D room, DoorSetup doors, bool hasXNeg, bool hasXPos, bool hasZNeg, bool hasZPos, float wallThickness)
    {
        float halfW = RoomWidth / 2f;
        float halfD = RoomDepth / 2f;
        float inset = wallThickness / 2f;
        float y = DoorYOffset;

        if (hasXPos)
        {
            float x = doors.Shared ? halfW + RoomGap / 2f : halfW - inset;
            AddDoor(room, "DoorXPos", new Vector3(x, y, 0f), -Mathf.Pi / 2f, doors.Scene);
        }
        if (hasZPos)
        {
            float z = doors.Shared ? halfD + RoomGap / 2f : halfD - inset;
            AddDoor(room, "DoorZPos", new Vector3(0f, y, z), Mathf.Pi, doors.Scene);
        }
        if (doors.Shared)
            return;

        if (hasXNeg)
            AddDoor(room, "DoorXNeg", new Vector3(-(halfW - inset), y, 0f), Mathf.Pi / 2f, doors.Scene);
        if (hasZNeg)
            AddDoor(room, "DoorZNeg", new Vector3(0f, y, -(halfD - inset)), 0f, doors.Scene);
    }

    private void AddDoor(Node3D room, string doorName, Vector3 position, float yaw, PackedScene doorScene)
    {
        Node instance = doorScene.Instantiate();
        if (instance is Door door)
        {
            // Generated rooms are contiguous: the player walks through instead of teleporting.
            door.TeleportEnabled = false;
            door.StartsLocked = DoorsStartLocked;
        }
        instance.Name = doorName;
        if (instance is Node3D node3D)
            node3D.Transform = new Transform3D(new Basis(Vector3.Up, yaw), position);
        room.AddChild(instance);
    }

    /// <summary>
    /// Add the wall segment(s) for one room edge. When punched, the centered
    /// doorway gap splits the edge into two segments (wall + collision).
    /// </summary>
    private void AddEdge(List<Transform3D> wallTransforms, StaticBody3D collision,
        bool alongX, float half, float edgeZ, float inset, bool punched, float door,
        Aabb aabb, float t, float h)
    {
        float fixedCoord = edgeZ + inset; // wall center line, inset into the room
        float gap = punched ? Mathf.Min(door, half * 2f) : 0f;

        if (gap <= 0f)
        {
            // Solid edge: one wall segment across the whole edge.
            AddWallSegment(wallTransforms, collision, alongX, fixedCoord, -half, half, aabb, t, h);
            return;
        }

        // Punched edge: the centered doorway splits it into two segments.
        for (int s = 0; s < 2; s++)
        {
            float from = s == 0 ? -half : gap / 2f;
            float to = s == 0 ? -gap / 2f : half;
            if (to - from <= 0f)
                continue;
            AddWallSegment(wallTransforms, collision, alongX, fixedCoord, from, to, aabb, t, h);
        }
    }

    /// <summary>
    /// Instance transform that fits the wall mesh into one wall segment. Mesh
    /// space is X = length, Y = height, Z = thickness: the scale maps those onto
    /// the mesh's own axes and only the basis turns the segment onto its edge, so
    /// an X-parallel wall keeps its length along Z and its thickness along X.
    /// </summary>
    public static Transform3D WallSegmentTransform(bool alongX, float fixedCoord, float from, float to,
        Aabb meshAabb, float thickness, float height)
    {
        float len = to - from;
        var scale = new Vector3(len / meshAabb.Size.X, height / meshAabb.Size.Y, thickness / meshAabb.Size.Z);
        Basis basis = alongX ? Basis.Identity : new Basis(Vector3.Up, Mathf.Pi / 2f);
        Basis scaled = basis * Basis.FromScale(scale);
        Vector3 center = alongX
            ? new Vector3((from + to) / 2f, height / 2f, fixedCoord)
            : new Vector3(fixedCoord, height / 2f, (from + to) / 2f);
        return new Transform3D(scaled, center - scaled * meshAabb.GetCenter());
    }

    private void AddWallSegment(List<Transform3D> wallTransforms, StaticBody3D collision,
        bool alongX, float fixedCoord, float from, float to,
        Aabb aabb, float t, float h)
    {
        float len = to - from;
        wallTransforms.Add(WallSegmentTransform(alongX, fixedCoord, from, to, aabb, t, h));

        Vector3 center = alongX
            ? new Vector3((from + to) / 2f, h / 2f, fixedCoord)
            : new Vector3(fixedCoord, h / 2f, (from + to) / 2f);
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
        // An instanced scene (a door) belongs to this scene through its root only:
        // claiming its children would save them as separate nodes.
        if (!string.IsNullOrEmpty(node.SceneFilePath))
            return;
        foreach (Node child in node.GetChildren())
            SetOwnerRecursive(child, owner);
    }
}
