class_name EgoBonePuppetGD
extends Node2D

## Thin typed-GDScript 2D/2.5D EgoBone puppet node for non-.NET Godot 4.3+ and HTML5 Web exports.
## Converts EgoBone (+X right, +Y up) space to Godot 2D (+X right, +Y down) and preserves
## BottomEdgePinned vertices on CowboyShot / UpperBodyBust characters.

@export_file("*.ebone") var ebone_path: String = ""
@export var auto_load_on_ready: bool = true

var _package: EgoBoneLoader.LoadedEbonePackage = null
var _parameters: Dictionary = {}
var _slot_polygons: Dictionary = {}
var _slot_rest_positions: Dictionary = {}
var _slot_pinned_flags: Dictionary = {}
var _skeleton: Skeleton2D = null
var _bones: Dictionary = {}


func _ready() -> void:
	if auto_load_on_ready and not ebone_path.is_empty():
		load_ebone(ebone_path)


func load_ebone(path: String) -> bool:
	_clear_puppet()
	_package = EgoBoneLoader.load_from_file(path)
	if _package == null:
		return false

	var doc: Dictionary = _package.document
	_init_parameters(doc.get("parameters", []))
	_build_skeleton(doc.get("bones", []))
	_build_meshes(doc)
	return true


func set_parameter(param_id: String, value: float) -> void:
	_parameters[param_id] = value
	if param_id == "ParamAngleX" or param_id == "ParamAngleY":
		_apply_head_parallax()


func get_parameter(param_id: String, default_value: float = 0.0) -> float:
	return float(_parameters.get(param_id, default_value))


func set_look_at(norm_x: float, norm_y: float) -> void:
	set_parameter("ParamAngleX", clampf(norm_x, -1.0, 1.0) * 30.0)
	set_parameter("ParamAngleY", clampf(norm_y, -1.0, 1.0) * 30.0)


func _clear_puppet() -> void:
	for child: Node in get_children():
		child.queue_free()
	_parameters.clear()
	_slot_polygons.clear()
	_slot_rest_positions.clear()
	_slot_pinned_flags.clear()
	_bones.clear()
	_skeleton = null


func _init_parameters(param_list: Array) -> void:
	for item: Variant in param_list:
		if typeof(item) == TYPE_DICTIONARY:
			var p: Dictionary = item as Dictionary
			_parameters[String(p.get("id", ""))] = float(p.get("defaultValue", 0.0))


func _build_skeleton(bone_list: Array) -> void:
	_skeleton = Skeleton2D.new()
	_skeleton.name = "EgoSkeleton2D"
	add_child(_skeleton)

	for item: Variant in bone_list:
		if typeof(item) != TYPE_DICTIONARY:
			continue
		var b: Dictionary = item as Dictionary
		var id: String = String(b.get("id", ""))
		var bone_node: Bone2D = Bone2D.new()
		bone_node.name = String(b.get("name", id))

		var tr: Dictionary = b.get("localTransform", {})
		var pos: Dictionary = tr.get("position", {})
		var scale_d: Dictionary = tr.get("scale", {})
		var rot_deg: float = float(tr.get("rotationDegrees", 0.0))

		# EgoBone (+Y up, CCW) -> Godot 2D (+Y down, CW)
		bone_node.position = Vector2(float(pos.get("x", 0.0)), -float(pos.get("y", 0.0)))
		bone_node.rotation_degrees = -rot_deg
		bone_node.scale = Vector2(float(scale_d.get("x", 1.0)), float(scale_d.get("y", 1.0)))
		bone_node.set_length(float(b.get("length", 16.0)))
		_bones[id] = bone_node

	for item: Variant in bone_list:
		if typeof(item) != TYPE_DICTIONARY:
			continue
		var b: Dictionary = item as Dictionary
		var id: String = String(b.get("id", ""))
		var parent_id: String = String(b.get("parentId", ""))
		var bone_node: Bone2D = _bones[id]
		if parent_id.is_empty() or not _bones.has(parent_id):
			_skeleton.add_child(bone_node)
		else:
			(_bones[parent_id] as Bone2D).add_child(bone_node)


func _build_meshes(doc: Dictionary) -> void:
	var atlas_size_dict: Dictionary = doc.get("atlasSize", {"width": 2048, "height": 2048})
	var atlas_w: float = float(atlas_size_dict.get("width", 2048))
	var atlas_h: float = float(atlas_size_dict.get("height", 2048))

	var slots_by_id: Dictionary = {}
	for slot_item: Variant in doc.get("slots", []):
		if typeof(slot_item) == TYPE_DICTIONARY:
			var s: Dictionary = slot_item as Dictionary
			slots_by_id[String(s.get("id", ""))] = s

	for mesh_item: Variant in doc.get("meshes", []):
		if typeof(mesh_item) != TYPE_DICTIONARY:
			continue
		var m: Dictionary = mesh_item as Dictionary
		var slot_id: String = String(m.get("slotId", ""))
		var slot_dict: Dictionary = slots_by_id.get(slot_id, {})

		var poly: Polygon2D = Polygon2D.new()
		poly.name = String(m.get("name", slot_id))
		poly.z_index = int(slot_dict.get("zOrder", 0))
		poly.texture = _package.atlas_texture

		var pts: PackedVector2Array = PackedVector2Array()
		var uvs: PackedVector2Array = PackedVector2Array()
		var pinned: Array[bool] = []

		for v_item: Variant in m.get("vertices", []):
			if typeof(v_item) != TYPE_DICTIONARY:
				continue
			var v: Dictionary = v_item as Dictionary
			var pos: Dictionary = v.get("position", {})
			var uv: Dictionary = v.get("uv", {})
			pts.append(Vector2(float(pos.get("x", 0.0)), -float(pos.get("y", 0.0))))
			uvs.append(Vector2(float(uv.get("x", 0.0)) * atlas_w, float(uv.get("y", 0.0)) * atlas_h))
			pinned.append(bool(v.get("bottomEdgePinned", false)))

		var tris: Array = m.get("triangles", [])
		var polygons: Array = []
		var i: int = 0
		while i + 2 < tris.size():
			polygons.append(PackedInt32Array([int(tris[i]), int(tris[i + 1]), int(tris[i + 2])]))
			i += 3

		poly.polygon = pts
		poly.uv = uvs
		poly.polygons = polygons
		add_child(poly)

		_slot_polygons[slot_id] = poly
		_slot_rest_positions[slot_id] = pts
		_slot_pinned_flags[slot_id] = pinned


func _apply_head_parallax() -> void:
	if _package == null:
		return
	var grid: Variant = _package.document.get("headPoseGrid", null)
	if typeof(grid) != TYPE_DICTIONARY:
		return

	var angle_x: float = get_parameter("ParamAngleX", 0.0)
	var angle_y: float = get_parameter("ParamAngleY", 0.0)
	var samples: Array = (grid as Dictionary).get("samples", [])
	if samples.size() != 25:
		return

	var gx: float = clampf((angle_x + 30.0) / 15.0, 0.0, 4.0)
	var gy: float = clampf((angle_y + 30.0) / 15.0, 0.0, 4.0)
	var x0: int = int(floor(gx))
	var x1: int = mini(x0 + 1, 4)
	var y0: int = int(floor(gy))
	var y1: int = mini(y0 + 1, 4)
	var tx: float = gx - float(x0)
	var ty: float = gy - float(y0)

	var s00: Dictionary = samples[y0 * 5 + x0]
	var s10: Dictionary = samples[y0 * 5 + x1]
	var s01: Dictionary = samples[y1 * 5 + x0]
	var s11: Dictionary = samples[y1 * 5 + x1]

	for slot_id: String in _slot_polygons.keys():
		var off: Vector2 = _bilerp_slot_offset(s00, s10, s01, s11, slot_id, tx, ty)
		# Convert EgoBone +Y up offset to Godot +Y down
		var godot_off: Vector2 = Vector2(off.x, -off.y)
		var poly: Polygon2D = _slot_polygons[slot_id]
		var rest: PackedVector2Array = _slot_rest_positions[slot_id]
		var pinned: Array = _slot_pinned_flags[slot_id]
		var deformed: PackedVector2Array = PackedVector2Array()
		deformed.resize(rest.size())
		for idx: int in range(rest.size()):
			if idx < pinned.size() and bool(pinned[idx]):
				# BottomEdgePinned vertices get 0.0 vertical displacement
				deformed[idx] = Vector2(rest[idx].x, rest[idx].y)
			else:
				deformed[idx] = rest[idx] + godot_off
		poly.polygon = deformed


func _bilerp_slot_offset(
	s00: Dictionary,
	s10: Dictionary,
	s01: Dictionary,
	s11: Dictionary,
	slot_id: String,
	tx: float,
	ty: float
) -> Vector2:
	var v00: Vector2 = _read_vec2((s00.get("slotOffsets", {}) as Dictionary).get(slot_id, null))
	var v10: Vector2 = _read_vec2((s10.get("slotOffsets", {}) as Dictionary).get(slot_id, null))
	var v01: Vector2 = _read_vec2((s01.get("slotOffsets", {}) as Dictionary).get(slot_id, null))
	var v11: Vector2 = _read_vec2((s11.get("slotOffsets", {}) as Dictionary).get(slot_id, null))
	return v00.lerp(v10, tx).lerp(v01.lerp(v11, tx), ty)


func _read_vec2(dict_val: Variant) -> Vector2:
	if typeof(dict_val) != TYPE_DICTIONARY:
		return Vector2.ZERO
	var d: Dictionary = dict_val as Dictionary
	return Vector2(float(d.get("x", 0.0)), float(d.get("y", 0.0)))
