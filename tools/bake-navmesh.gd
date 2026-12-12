# Bakes a scene's NavigationRegion3D into its own NavigationMesh resource, headless:
#
#   "$GODOT" --headless --path . --script tools/bake-navmesh.gd -- <scene.tscn> <region path> <out.tres>
#   "$GODOT" --headless --path . --script tools/bake-navmesh.gd -- res://scenes/scenarios/EnemyArena.tscn Navigation res://scenes/scenarios/enemy_arena_navmesh.tres
#
# Only the region's subtree is put in the tree (the rest of the scene, scripts included, never runs).
# The bake settings come from the region's current navigation mesh. Rebake after moving the region's geometry.
extends SceneTree

var _region: NavigationRegion3D
var _out := ""
var _frames := 0

func _initialize() -> void:
	var args := OS.get_cmdline_user_args()
	if args.size() != 3:
		printerr("usage: -- <scene.tscn> <region path> <out.tres>")
		quit(1)
		return
	var scene: Node = load(args[0]).instantiate()
	_region = scene.get_node_or_null(args[1]) as NavigationRegion3D
	if _region == null:
		printerr("no NavigationRegion3D at ", args[1])
		scene.free()
		quit(1)
		return
	_out = args[2]
	_region.get_parent().remove_child(_region)
	scene.free()
	var holder := Node3D.new()
	root.add_child(holder)
	holder.add_child(_region)

func _process(_delta: float) -> bool:
	if _region == null:
		return true
	# Geometry parsing needs the region inside the tree with its transforms set.
	_frames += 1
	if _frames < 3:
		return false
	_region.bake_navigation_mesh(false)
	var mesh := _region.navigation_mesh
	print("baked ", mesh.get_polygon_count(), " polygons, ", mesh.get_vertices().size(), " vertices")
	var err := ResourceSaver.save(mesh, _out)
	if err != OK:
		printerr("could not save ", _out, ": ", err)
	return true
