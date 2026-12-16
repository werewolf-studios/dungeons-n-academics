extends Node
# Smoke test: exercises RoomGridBuilder exactly the way the room_grid_builder
# plugin does from GDScript (script-resource instantiation, PascalCase property
# and method names, script-path matching).

const BUILDER_SCRIPT := "res://Scripts/Tools/RoomGridBuilder.cs"

func _ready() -> void:
	var b = load(BUILDER_SCRIPT).new()
	add_child(b)
	b.RoomTileAmount = Vector2i(2, 2)
	b.GridSize = Vector2i(2, 2)
	b.TileSize = 20.0
	b.AutoDoorways = true
	b.Generate()
	var rooms = b.GeneratedRoomCount
	var found = 0
	for c in find_children("*", "", true, false):
		var s = c.get_script()
		if s != null and s.resource_path == BUILDER_SCRIPT:
			found += 1
	b.ClearGenerated()
	var after_clear = b.GeneratedRoomCount
	print("GDSCRIPT_SMOKE rooms=", rooms, " found=", found, " after_clear=", after_clear)
	print("GDSCRIPT_SMOKE_PASS" if rooms == 4 and found == 1 and after_clear == 0 else "GDSCRIPT_SMOKE_FAIL")
	get_tree().quit()
