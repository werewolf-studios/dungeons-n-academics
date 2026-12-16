@tool
extends EditorPlugin

## Room Grid Builder dock panel. Binds to the RoomGridBuilder node (C#) in the
## currently edited scene -- creating one if missing -- mirrors its serialized
## export variables, and runs Generate()/ClearGenerated(). Generated rooms are
## saved into the scene.

const BUILDER_SCRIPT := "res://Scripts/Tools/RoomGridBuilder.cs"

var _panel: VBoxContainer
var _status: Label
var _add_builder_btn: Button
var _refresh_btn: Button
var _generate_btn: Button
var _clear_btn: Button
var _auto_gen: CheckBox
var _spins := {}
var _syncing := false


func _enter_tree() -> void:
	_panel = _build_panel()
	add_control_to_bottom_panel(_panel, "Room Grid")
	_panel.visibility_changed.connect(_on_panel_visible)
	_refresh_builder()
	print("ROOM_GRID_PLUGIN_LOADED")


func _exit_tree() -> void:
	remove_control_from_bottom_panel(_panel)
	_panel.queue_free()


func _build_panel() -> VBoxContainer:
	var root := VBoxContainer.new()
	root.add_theme_constant_override("separation", 6)

	var title := Label.new()
	title.text = "Room Grid Builder"
	title.add_theme_font_size_override("font_size", 16)
	root.add_child(title)

	var toolbar := HBoxContainer.new()
	_add_builder_btn = Button.new()
	_add_builder_btn.text = "Add RoomGridBuilder to scene"
	_add_builder_btn.pressed.connect(func ():
		if _ensure_builder() != null:
			_sync_from_builder()
			_set_status("RoomGridBuilder added to the edited scene."))
	_refresh_btn = Button.new()
	_refresh_btn.text = "Refresh"
	_refresh_btn.pressed.connect(func ():
		_refresh_builder()
		_sync_from_builder())
	_generate_btn = Button.new()
	_generate_btn.text = "Generate"
	_generate_btn.pressed.connect(_do_generate)
	_clear_btn = Button.new()
	_clear_btn.text = "Clear"
	_clear_btn.pressed.connect(func ():
		var b = _find_builder()
		if b == null:
			_set_status("No RoomGridBuilder in the edited scene.")
			return
		b.ClearGenerated()
		_save_scene()
		_set_status("Generated rooms cleared."))
	toolbar.add_child(_add_builder_btn)
	toolbar.add_child(_refresh_btn)
	toolbar.add_child(_generate_btn)
	toolbar.add_child(_clear_btn)
	root.add_child(toolbar)

	var grid := GridContainer.new()
	grid.columns = 4
	grid.add_theme_constant_override("h_separation", 12)
	grid.add_theme_constant_override("v_separation", 4)
	_add_int_row(grid, "tile_x", "Room Tile Amount X", 1, 64)
	_add_int_row(grid, "tile_z", "Room Tile Amount Z", 1, 64)
	_add_int_row(grid, "grid_x", "Grid Rooms X", 1, 32)
	_add_int_row(grid, "grid_z", "Grid Rooms Z", 1, 32)
	_add_float_row(grid, "tile_size", "Tile Size", 0.1, 1000.0, 0.1)
	_add_float_row(grid, "gap", "Room Gap", 0.0, 1000.0, 0.5)
	_add_float_row(grid, "wall_h", "Wall Height", 0.1, 100.0, 0.5)
	_add_float_row(grid, "wall_t", "Wall Thickness", 0.05, 20.0, 0.05)
	_add_float_row(grid, "door_w", "Doorway Width", 0.0, 100.0, 0.5)
	root.add_child(grid)

	_auto_gen = CheckBox.new()
	_auto_gen.text = "Auto-generate on change"
	root.add_child(_auto_gen)

	_status = Label.new()
	_status.autowrap_mode = TextServer.AUTOWRAP_WORD_SMART
	root.add_child(_status)
	return root


func _add_int_row(grid: GridContainer, key: String, label: String, min_v: float, max_v: float) -> void:
	_add_row(grid, key, label, min_v, max_v, 1.0)


func _add_float_row(grid: GridContainer, key: String, label: String, min_v: float, max_v: float, step: float) -> void:
	_add_row(grid, key, label, min_v, max_v, step)


func _add_row(grid: GridContainer, key: String, label: String, min_v: float, max_v: float, step: float) -> void:
	var l := Label.new()
	l.text = label
	l.vertical_alignment = VERTICAL_ALIGNMENT_CENTER
	var spin := SpinBox.new()
	spin.min_value = min_v
	spin.max_value = max_v
	spin.step = step
	spin.value = min_v
	spin.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	spin.value_changed.connect(func (_v): _on_field_changed())
	grid.add_child(l)
	grid.add_child(spin)
	_spins[key] = spin


func _on_panel_visible() -> void:
	if _panel.visible:
		_refresh_builder()
		_sync_from_builder()


func _is_builder(node: Node) -> bool:
	# C# classes are not GDScript global identifiers; match by script path.
	var s := node.get_script()
	return s != null and s.resource_path == BUILDER_SCRIPT


func _find_builder() -> Node:
	var root := EditorInterface.get_edited_scene_root()
	if root == null:
		return null
	for c in root.find_children("*", "", true, false):
		if _is_builder(c):
			return c
	return null


func _ensure_builder() -> Node:
	var b = _find_builder()
	if b != null:
		return b
	var root := EditorInterface.get_edited_scene_root()
	if root == null:
		_set_status("Open a scene before adding a RoomGridBuilder.")
		return null
	b = load(BUILDER_SCRIPT).new()
	b.name = "RoomGridBuilder"
	root.add_child(b)
	b.owner = root
	return b


func _refresh_builder() -> void:
	var found := _find_builder() != null
	_add_builder_btn.visible = not found
	_generate_btn.disabled = not found
	_clear_btn.disabled = not found
	if not found:
		_set_status("No RoomGridBuilder node in the edited scene. Add one to start placing rooms.")


func _on_field_changed() -> void:
	if _syncing:
		return
	var b := _find_builder()
	if b == null:
		return
	_apply_to_builder(b)
	_save_scene()
	if _auto_gen.button_pressed:
		_do_generate()


func _sync_from_builder() -> void:
	var b := _find_builder()
	if b == null:
		return
	_syncing = true
	_spins["tile_x"].value = b.RoomTileAmount.x
	_spins["tile_z"].value = b.RoomTileAmount.y
	_spins["grid_x"].value = b.GridSize.x
	_spins["grid_z"].value = b.GridSize.y
	_spins["tile_size"].value = b.TileSize
	_spins["gap"].value = b.RoomGap
	_spins["wall_h"].value = b.WallHeight
	_spins["wall_t"].value = b.WallThickness
	_spins["door_w"].value = b.DoorwayWidth
	_syncing = false


func _apply_to_builder(b: Node) -> void:
	b.RoomTileAmount = Vector2i(int(_spins["tile_x"].value), int(_spins["tile_z"].value))
	b.GridSize = Vector2i(int(_spins["grid_x"].value), int(_spins["grid_z"].value))
	b.TileSize = _spins["tile_size"].value
	b.RoomGap = _spins["gap"].value
	b.WallHeight = _spins["wall_h"].value
	b.WallThickness = _spins["wall_t"].value
	b.DoorwayWidth = _spins["door_w"].value


func _do_generate() -> void:
	var b = _ensure_builder()
	if b == null:
		return
	_apply_to_builder(b)
	b.Generate()
	_save_scene()
	_set_status("Generated %d room(s) into the scene." % b.GeneratedRoomCount)


func _save_scene() -> void:
	if EditorInterface.get_edited_scene_root() != null:
		EditorInterface.save_scene()


func _set_status(text: String) -> void:
	_status.text = text
