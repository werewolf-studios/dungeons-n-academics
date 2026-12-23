#if TOOLS
using Godot;
using System.Collections.Generic;

/// <summary>
/// Editor dock for the RoomGridBuilder node. It mirrors the node's serialized
/// fields, fills or clears the grid, and places or removes single rooms by
/// clicking grid cells in the 3D viewport while place mode is on.
/// Every cell and field edit goes through the editor undo history. The scene
/// is marked unsaved instead of being written to disk, so Ctrl+S stays the
/// user's decision.
/// </summary>
[Tool]
public partial class RoomGridBuilderPlugin : EditorPlugin
{
    private const int OverlayMargin = 2;    // empty cells drawn around the existing rooms
    private const int MaxOverlayCells = 40; // per axis, keeps the overlay cheap

    private static readonly Color EmptyColor = new Color(1f, 1f, 1f, 0.35f);
    private static readonly Color OccupiedColor = new Color(1f, 0.75f, 0.2f, 0.9f);
    private static readonly Color AddColor = new Color(0.3f, 1f, 0.4f, 1f);
    private static readonly Color RemoveColor = new Color(1f, 0.3f, 0.3f, 1f);

    private EditorDock _dock;
    private VBoxContainer _panel;
    private Label _status;
    private Button _addBuilderBtn;
    private Button _refreshBtn;
    private Button _fillBtn;
    private Button _regenerateBtn;
    private Button _clearBtn;
    private CheckBox _placeMode;
    private CheckBox _autoGenerate;
    private CheckBox _autoDoors;
    private CheckBox _doorsLocked;
    private ConfirmationDialog _clearConfirm;
    private readonly Dictionary<string, SpinBox> _spins = new Dictionary<string, SpinBox>();
    private bool _panelReady; // false while BuildPanel is still creating the rows

    // EditorInterface has no static accessor in 4.7; the plugin accessor is the way in.
#pragma warning disable CS0618
    private EditorInterface Iface => GetEditorInterface();
#pragma warning restore CS0618

    private bool _syncing;
    private Node _boundRoot;
    private bool _hasHover;
    private Vector2I _hoverCell;
    private bool _shiftHeld;

    public override void _EnterTree()
    {
        _panel = BuildPanel();
        _dock = new EditorDock { Title = "Room Grid", LayoutKey = "room_grid_builder" };
        _dock.DefaultSlot = EditorDock.DockSlot.Bottom;
        _dock.AddChild(_panel);
        AddDock(_dock);
        _panel.VisibilityChanged += OnPanelVisible;
        SetInputEventForwardingAlwaysEnabled();
        RefreshBuilder();
        SyncFromBuilder();
        GD.Print("ROOM_GRID_PLUGIN_LOADED");
    }

    public override void _ExitTree()
    {
        if (_panel == null)
            return;
        _panel.VisibilityChanged -= OnPanelVisible;
        RemoveDock(_dock);
        _dock.QueueFree();
        _dock = null;
        _panel = null;
    }

    /// <summary>Rebind whenever the edited scene changes.</summary>
    public override void _Process(double delta)
    {
        Node root = Iface.GetEditedSceneRoot();
        if (root == _boundRoot)
            return;
        _boundRoot = root;
        _hasHover = false;
        RefreshBuilder();
        SyncFromBuilder();
        UpdateOverlays();
    }

    public override bool _Handles(GodotObject @object) => @object is RoomGridBuilder;

    public override void _Edit(GodotObject @object)
    {
    }

    public override void _MakeVisible(bool visible)
    {
    }

    // ---------------------------------------------------------------- panel

    private VBoxContainer BuildPanel()
    {
        _panelReady = false;
        var root = new VBoxContainer();
        root.AddThemeConstantOverride("separation", 6);

        var title = new Label { Text = "Room Grid Builder" };
        title.AddThemeFontSizeOverride("font_size", 16);
        root.AddChild(title);

        var toolbar = new HBoxContainer();
        _addBuilderBtn = new Button { Text = "Add RoomGridBuilder to scene" };
        _addBuilderBtn.Pressed += OnAddBuilderPressed;
        _refreshBtn = new Button { Text = "Refresh" };
        _refreshBtn.Pressed += () =>
        {
            RefreshBuilder();
            SyncFromBuilder();
        };
        _fillBtn = new Button { Text = "Fill grid" };
        _fillBtn.Pressed += OnFillGridPressed;
        _regenerateBtn = new Button { Text = "Regenerate" };
        _regenerateBtn.Pressed += OnRegeneratePressed;
        _clearBtn = new Button { Text = "Clear all" };
        _clearBtn.Pressed += () => _clearConfirm.PopupCentered();
        toolbar.AddChild(_addBuilderBtn);
        toolbar.AddChild(_refreshBtn);
        toolbar.AddChild(_fillBtn);
        toolbar.AddChild(_regenerateBtn);
        toolbar.AddChild(_clearBtn);
        root.AddChild(toolbar);

        var grid = new GridContainer { Columns = 4 };
        grid.AddThemeConstantOverride("h_separation", 12);
        grid.AddThemeConstantOverride("v_separation", 4);
        AddRow(grid, "tile_x", "Room Tile Amount X", 1, 64, 1);
        AddRow(grid, "tile_z", "Room Tile Amount Z", 1, 64, 1);
        AddRow(grid, "grid_x", "Grid Rooms X", 1, 32, 1);
        AddRow(grid, "grid_z", "Grid Rooms Z", 1, 32, 1);
        AddRow(grid, "tile_size", "Tile Size", 0.1, 1000.0, 0.1);
        AddRow(grid, "gap", "Room Gap", 0.0, 1000.0, 0.5);
        AddRow(grid, "wall_h", "Wall Height", 0.1, 100.0, 0.5);
        AddRow(grid, "wall_t", "Wall Thickness", 0.05, 20.0, 0.05);
        AddRow(grid, "door_w", "Doorway Width", 0.0, 100.0, 0.5);
        root.AddChild(grid);

        _placeMode = new CheckBox
        {
            Text = "Place mode: left click an empty cell adds a room, Shift + left click removes one",
        };
        _placeMode.Toggled += _ =>
        {
            _hasHover = false;
            UpdateOverlays();
            UpdateStatus();
        };
        root.AddChild(_placeMode);

        _autoGenerate = new CheckBox { Text = "Auto-generate on change", ButtonPressed = true };
        root.AddChild(_autoGenerate);

        _autoDoors = new CheckBox { Text = "Doors in doorways (the gap is cut to the door frame)", ButtonPressed = true };
        _autoDoors.Toggled += _ => OnFieldChanged();
        root.AddChild(_autoDoors);

        _doorsLocked = new CheckBox { Text = "Doors start locked", ButtonPressed = true };
        _doorsLocked.Toggled += _ => OnFieldChanged();
        root.AddChild(_doorsLocked);

        _status = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        root.AddChild(_status);

        _clearConfirm = new ConfirmationDialog
        {
            Title = "Clear all rooms",
            DialogText = "Remove every generated room from this builder? Ctrl+Z brings them back.",
        };
        _clearConfirm.Confirmed += OnClearConfirmed;
        root.AddChild(_clearConfirm);

        _panelReady = true;
        return root;
    }

    private void AddRow(GridContainer grid, string key, string label, double min, double max, double step)
    {
        var text = new Label { Text = label, VerticalAlignment = VerticalAlignment.Center };
        var spin = new SpinBox { MinValue = min, MaxValue = max, Step = step, Value = min };
        spin.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        // Register before the spin enters the tree: adding it can emit
        // ValueChanged, and the handler reads every row.
        _spins[key] = spin;
        spin.ValueChanged += _ => OnFieldChanged();
        grid.AddChild(text);
        grid.AddChild(spin);
    }

    private void OnPanelVisible()
    {
        if (_panel != null && _panel.Visible)
        {
            RefreshBuilder();
            SyncFromBuilder();
        }
    }

    // -------------------------------------------------------------- binding

    private RoomGridBuilder FindBuilder()
    {
        Node root = Iface.GetEditedSceneRoot();
        if (root == null)
            return null;
        if (root is RoomGridBuilder rootBuilder)
            return rootBuilder;
        foreach (Node node in root.FindChildren("*", "", true, false))
            if (node is RoomGridBuilder builder)
                return builder;
        return null;
    }

    private void RefreshBuilder()
    {
        RoomGridBuilder builder = FindBuilder();
        bool found = builder != null;
        _addBuilderBtn.Visible = !found;
        _fillBtn.Disabled = !found;
        _regenerateBtn.Disabled = !found;
        _clearBtn.Disabled = !found;

        // Scenes saved before the cell list existed: adopt their rooms once.
        if (found && builder.Rooms.Count == 0 && builder.AdoptExistingRooms())
        {
            GD.Print("RoomGridBuilder: adopted existing generated rooms into the cell list.");
            Iface.MarkSceneAsUnsaved();
        }
        UpdateStatus();
    }

    private void SyncFromBuilder()
    {
        RoomGridBuilder builder = FindBuilder();
        if (builder == null || !_panelReady)
            return;
        _syncing = true;
        _spins["tile_x"].Value = builder.RoomTileAmount.X;
        _spins["tile_z"].Value = builder.RoomTileAmount.Y;
        _spins["grid_x"].Value = builder.GridSize.X;
        _spins["grid_z"].Value = builder.GridSize.Y;
        _spins["tile_size"].Value = builder.TileSize;
        _spins["gap"].Value = builder.RoomGap;
        _spins["wall_h"].Value = builder.WallHeight;
        _spins["wall_t"].Value = builder.WallThickness;
        _spins["door_w"].Value = builder.DoorwayWidth;
        _autoDoors.ButtonPressed = builder.AutoDoors;
        _doorsLocked.ButtonPressed = builder.DoorsStartLocked;
        _syncing = false;
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        if (_status == null)
            return;
        RoomGridBuilder builder = FindBuilder();
        if (builder == null)
        {
            _status.Text = "No RoomGridBuilder node in the edited scene. Add one to start placing rooms.";
            return;
        }

        // With doors on, the doorway width comes from the door frame, not from the spin box.
        _spins["door_w"].Editable = !builder.AutoDoors;

        string text = $"{builder.Rooms.Count} room(s) in the cell list, {builder.GeneratedRoomCount} generated. "
            + "Changes are not saved automatically (Ctrl+S).";
        if (builder.AutoDoors && builder.AutoDoorways)
            text += $"\nDoors: {builder.GeneratedDoorCount} placed, "
                + (builder.DoorsStartLocked ? "locked until a puzzle unlocks them. " : "open. ")
                + "Doorway Width is ignored while doors are on.";
        if (_placeMode != null && _placeMode.ButtonPressed)
        {
            text += _hasHover
                ? $"\nHovered cell {_hoverCell.X}, {_hoverCell.Y}: "
                    + (builder.HasRoom(_hoverCell) ? "Shift + click removes this room." : "click adds a room.")
                : "\nMove the mouse over the grid in the 3D viewport.";
        }
        _status.Text = text;
    }

    // --------------------------------------------------------------- actions

    private void OnAddBuilderPressed()
    {
        Node root = Iface.GetEditedSceneRoot();
        if (root == null)
        {
            UpdateStatus();
            _status.Text = "Open a scene before adding a RoomGridBuilder.";
            return;
        }

        var builder = new RoomGridBuilder { Name = "RoomGridBuilder" };
        EditorUndoRedoManager undoRedo = GetUndoRedo();
        undoRedo.CreateAction("Add RoomGridBuilder", UndoRedo.MergeMode.Disable, root);
        undoRedo.AddDoMethod(root, new StringName("add_child"), builder);
        undoRedo.AddDoMethod(builder, new StringName("set_owner"), root);
        undoRedo.AddDoReference(builder);
        undoRedo.AddUndoMethod(root, new StringName("remove_child"), builder);
        undoRedo.CommitAction();

        Iface.MarkSceneAsUnsaved();
        RefreshBuilder();
        SyncFromBuilder();
        UpdateOverlays();
    }

    private void OnFieldChanged()
    {
        if (_syncing || !_panelReady)
            return;
        RoomGridBuilder builder = FindBuilder();
        if (builder == null || !FieldValues.TryFromControls(_spins, _autoDoors, _doorsLocked, out FieldValues after))
            return;

        var before = new FieldValues(builder);

        EditorUndoRedoManager undoRedo = GetUndoRedo();
        undoRedo.CreateAction("Change room grid settings", UndoRedo.MergeMode.Disable, builder);
        after.AddProperties(undoRedo, builder, doAction: true);
        if (_autoGenerate.ButtonPressed)
            undoRedo.AddDoMethod(builder, new StringName("SyncRooms"));
        // Undo replays its operations in registration order (measured in
        // RoomGridValidation), so the old values are registered before the
        // rebuild: the values are restored first and the rooms are brought back
        // in line with them afterwards.
        before.AddProperties(undoRedo, builder, doAction: false);
        if (_autoGenerate.ButtonPressed)
            undoRedo.AddUndoMethod(builder, new StringName("SyncRooms"));
        undoRedo.CommitAction();

        AfterEdit();
    }

    private void OnFillGridPressed()
    {
        if (!_panelReady)
            return;
        RoomGridBuilder builder = FindBuilder();
        if (builder == null || !FieldValues.TryFromControls(_spins, _autoDoors, _doorsLocked, out FieldValues fields))
            return;

        // The grid size comes from the panel so the fill matches what is shown.
        Vector2I gridSize = fields.GridSize;
        int gridX = Mathf.Max(1, gridSize.X);
        int gridZ = Mathf.Max(1, gridSize.Y);
        var cells = new List<string>();
        for (int j = 0; j < gridZ; j++)
            for (int i = 0; i < gridX; i++)
                cells.Add($"{i},{j}");

        Vector2I oldGridSize = builder.GridSize;
        string before = builder.GetRoomsString();

        EditorUndoRedoManager undoRedo = GetUndoRedo();
        undoRedo.CreateAction("Fill room grid", UndoRedo.MergeMode.Disable, builder);
        undoRedo.AddDoProperty(builder, new StringName("GridSize"), gridSize);
        undoRedo.AddDoMethod(builder, new StringName("SetRoomsFromString"), string.Join(";", cells));
        // Undo replays in registration order: grid size first, cells after.
        undoRedo.AddUndoProperty(builder, new StringName("GridSize"), oldGridSize);
        undoRedo.AddUndoMethod(builder, new StringName("SetRoomsFromString"), before);
        undoRedo.CommitAction();

        AfterEdit();
    }

    private void OnClearConfirmed()
    {
        RoomGridBuilder builder = FindBuilder();
        if (builder == null)
            return;

        string before = builder.GetRoomsString();
        EditorUndoRedoManager undoRedo = GetUndoRedo();
        undoRedo.CreateAction("Clear all rooms", UndoRedo.MergeMode.Disable, builder);
        undoRedo.AddDoMethod(builder, new StringName("ClearRooms"));
        undoRedo.AddUndoMethod(builder, new StringName("SetRoomsFromString"), before);
        undoRedo.CommitAction();

        AfterEdit();
    }

    /// <summary>
    /// Full rebuild. Not undoable: it replaces every generated room, including
    /// any hand-made edits inside them.
    /// </summary>
    private void OnRegeneratePressed()
    {
        RoomGridBuilder builder = FindBuilder();
        if (builder == null)
            return;
        builder.Generate();
        AfterEdit();
    }

    private void CommitCellAction(RoomGridBuilder builder, string actionName, Vector2I cell, bool add)
    {
        EditorUndoRedoManager undoRedo = GetUndoRedo();
        undoRedo.CreateAction(actionName, UndoRedo.MergeMode.Disable, builder);
        if (add)
        {
            undoRedo.AddDoMethod(builder, new StringName("AddRoom"), cell);
            undoRedo.AddUndoMethod(builder, new StringName("RemoveRoom"), cell);
        }
        else
        {
            undoRedo.AddDoMethod(builder, new StringName("RemoveRoom"), cell);
            undoRedo.AddUndoMethod(builder, new StringName("AddRoom"), cell);
        }
        undoRedo.CommitAction();
        AfterEdit();
    }

    private void AfterEdit()
    {
        Iface.MarkSceneAsUnsaved();
        UpdateOverlays();
        UpdateStatus();
    }

    // ------------------------------------------------------- viewport input

    public override int _Forward3DGuiInput(Camera3D camera, InputEvent @event)
    {
        const int pass = (int)AfterGuiInput.Pass;
        const int stop = (int)AfterGuiInput.Stop;

        if (_placeMode == null || !_placeMode.ButtonPressed || camera == null)
            return pass;
        RoomGridBuilder builder = FindBuilder();
        if (builder == null)
            return pass;

        if (@event is InputEventMouseMotion motion)
        {
            _shiftHeld = motion.ShiftPressed;
            UpdateHover(builder, camera, motion.Position);
            return pass;
        }

        if (@event is InputEventMouseButton button && button.Pressed && button.ButtonIndex == MouseButton.Left)
        {
            _shiftHeld = button.ShiftPressed;
            if (!TryGetCell(builder, camera, button.Position, out Vector2I cell) || !IsInsideOverlay(builder, cell))
                return pass;

            bool occupied = builder.HasRoom(cell);
            if (button.ShiftPressed)
            {
                if (!occupied)
                    return pass;
                CommitCellAction(builder, "Remove room", cell, add: false);
            }
            else
            {
                if (occupied)
                    return pass;
                CommitCellAction(builder, "Add room", cell, add: true);
            }
            // Consumed: the click placed a room, so it must not select nodes.
            return stop;
        }

        return pass;
    }

    private static bool TryGetCell(RoomGridBuilder builder, Camera3D camera, Vector2 position, out Vector2I cell)
    {
        Vector3 origin = camera.ProjectRayOrigin(position);
        Vector3 direction = camera.ProjectRayNormal(position);
        Transform3D toLocal = builder.GlobalTransform.AffineInverse();
        return builder.TryGetCellFromRay(toLocal * origin, toLocal.Basis * direction, out cell);
    }

    private void UpdateHover(RoomGridBuilder builder, Camera3D camera, Vector2 position)
    {
        bool inside = TryGetCell(builder, camera, position, out Vector2I cell) && IsInsideOverlay(builder, cell);
        bool changed = inside != _hasHover || (inside && cell != _hoverCell);
        _hasHover = inside;
        if (inside)
            _hoverCell = cell;
        if (changed)
        {
            UpdateOverlays();
            UpdateStatus();
        }
    }

    /// <summary>Cells drawn around the existing rooms: their bounds plus a margin.</summary>
    private static Rect2I GetOverlayRegion(RoomGridBuilder builder)
    {
        int minX = 0, minY = 0, maxX = 0, maxY = 0;
        bool any = false;
        foreach (Vector2I cell in builder.Rooms)
        {
            if (!any)
            {
                minX = maxX = cell.X;
                minY = maxY = cell.Y;
                any = true;
                continue;
            }
            minX = Mathf.Min(minX, cell.X);
            maxX = Mathf.Max(maxX, cell.X);
            minY = Mathf.Min(minY, cell.Y);
            maxY = Mathf.Max(maxY, cell.Y);
        }

        minX -= OverlayMargin;
        minY -= OverlayMargin;
        maxX = Mathf.Min(maxX + OverlayMargin, minX + MaxOverlayCells - 1);
        maxY = Mathf.Min(maxY + OverlayMargin, minY + MaxOverlayCells - 1);
        return new Rect2I(minX, minY, maxX - minX + 1, maxY - minY + 1);
    }

    private static bool IsInsideOverlay(RoomGridBuilder builder, Vector2I cell)
        => GetOverlayRegion(builder).HasPoint(cell);

    public override void _Forward3DDrawOverViewport(Control viewportControl)
    {
        if (_placeMode == null || !_placeMode.ButtonPressed || viewportControl == null)
            return;
        RoomGridBuilder builder = FindBuilder();
        if (builder == null)
            return;
        Camera3D camera = Iface.GetEditorViewport3D(0).GetCamera3D();
        if (camera == null)
            return;

        Rect2I region = GetOverlayRegion(builder);
        float halfW = builder.RoomWidth / 2f;
        float halfD = builder.RoomDepth / 2f;
        for (int x = region.Position.X; x < region.End.X; x++)
        {
            for (int y = region.Position.Y; y < region.End.Y; y++)
            {
                var cell = new Vector2I(x, y);
                bool occupied = builder.HasRoom(cell);
                Color color = occupied ? OccupiedColor : EmptyColor;
                float width = 1f;
                if (_hasHover && cell == _hoverCell)
                {
                    width = 3f;
                    if (!occupied)
                        color = AddColor;
                    else if (_shiftHeld)
                        color = RemoveColor;
                }
                DrawCellOutline(viewportControl, camera, builder, cell, halfW, halfD, color, width);
            }
        }
    }

    private static void DrawCellOutline(Control viewportControl, Camera3D camera, RoomGridBuilder builder,
        Vector2I cell, float halfW, float halfD, Color color, float width)
    {
        Vector3 center = builder.GlobalTransform * builder.CellToLocal(cell);
        var corners = new Vector3[]
        {
            center + new Vector3(-halfW, 0f, -halfD),
            center + new Vector3(halfW, 0f, -halfD),
            center + new Vector3(halfW, 0f, halfD),
            center + new Vector3(-halfW, 0f, halfD),
        };

        var points = new Vector2[4];
        for (int i = 0; i < 4; i++)
        {
            if (camera.IsPositionBehind(corners[i]))
                return;
            points[i] = camera.UnprojectPosition(corners[i]);
        }
        for (int i = 0; i < 4; i++)
            viewportControl.DrawLine(points[i], points[(i + 1) % 4], color, width, true);
    }

    // ---------------------------------------------------------- field values

    /// <summary>The serialized numbers the dock mirrors, for undo/redo of field edits.</summary>
    private sealed class FieldValues
    {
        public Vector2I RoomTileAmount;
        public Vector2I GridSize;
        public float TileSize;
        public float RoomGap;
        public float WallHeight;
        public float WallThickness;
        public float DoorwayWidth;
        public bool AutoDoors;
        public bool DoorsStartLocked;

        public FieldValues(RoomGridBuilder builder)
        {
            RoomTileAmount = builder.RoomTileAmount;
            GridSize = builder.GridSize;
            TileSize = builder.TileSize;
            RoomGap = builder.RoomGap;
            WallHeight = builder.WallHeight;
            WallThickness = builder.WallThickness;
            DoorwayWidth = builder.DoorwayWidth;
            AutoDoors = builder.AutoDoors;
            DoorsStartLocked = builder.DoorsStartLocked;
        }

        private FieldValues()
        {
        }

        private static readonly string[] Keys =
        {
            "tile_x", "tile_z", "grid_x", "grid_z", "tile_size", "gap", "wall_h", "wall_t", "door_w",
        };

        /// <summary>False while the panel is still being built and a control is missing.</summary>
        public static bool TryFromControls(Dictionary<string, SpinBox> spins, CheckBox autoDoors, CheckBox doorsLocked,
            out FieldValues values)
        {
            values = null;
            if (autoDoors == null || doorsLocked == null)
                return false;
            foreach (string key in Keys)
            {
                if (!spins.TryGetValue(key, out SpinBox spin))
                    return false;
            }

            values = new FieldValues
            {
                RoomTileAmount = new Vector2I((int)spins["tile_x"].Value, (int)spins["tile_z"].Value),
                GridSize = new Vector2I((int)spins["grid_x"].Value, (int)spins["grid_z"].Value),
                TileSize = (float)spins["tile_size"].Value,
                RoomGap = (float)spins["gap"].Value,
                WallHeight = (float)spins["wall_h"].Value,
                WallThickness = (float)spins["wall_t"].Value,
                DoorwayWidth = (float)spins["door_w"].Value,
                AutoDoors = autoDoors.ButtonPressed,
                DoorsStartLocked = doorsLocked.ButtonPressed,
            };
            return true;
        }

        public void AddProperties(EditorUndoRedoManager undoRedo, RoomGridBuilder builder, bool doAction)
        {
            Set(undoRedo, builder, "RoomTileAmount", RoomTileAmount, doAction);
            Set(undoRedo, builder, "GridSize", GridSize, doAction);
            Set(undoRedo, builder, "TileSize", TileSize, doAction);
            Set(undoRedo, builder, "RoomGap", RoomGap, doAction);
            Set(undoRedo, builder, "WallHeight", WallHeight, doAction);
            Set(undoRedo, builder, "WallThickness", WallThickness, doAction);
            Set(undoRedo, builder, "DoorwayWidth", DoorwayWidth, doAction);
            Set(undoRedo, builder, "AutoDoors", AutoDoors, doAction);
            Set(undoRedo, builder, "DoorsStartLocked", DoorsStartLocked, doAction);
        }

        private static void Set(EditorUndoRedoManager undoRedo, RoomGridBuilder builder,
            string property, Variant value, bool doAction)
        {
            if (doAction)
                undoRedo.AddDoProperty(builder, new StringName(property), value);
            else
                undoRedo.AddUndoProperty(builder, new StringName(property), value);
        }
    }
}
#endif