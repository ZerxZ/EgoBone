class_name EgoBoneLoader
extends RefCounted

## Pure typed-GDScript reader for EgoBone .ebone (EGOB) Little-Endian binary containers.
## Compatible with Godot 4.3+ non-.NET and HTML5 WebAssembly exports.

const MAGIC_EGOB: PackedByteArray = [0x45, 0x47, 0x4F, 0x42]
const FLAG_ATLAS_WEBP: int = 1 << 0
const FLAG_ATLAS_PNG: int = 1 << 1
const FLAG_HAS_CHECKSUMS: int = 1 << 2


class LoadedEbonePackage extends RefCounted:
	var version: int = 1
	var flags: int = 0
	var document: Dictionary = {}
	var atlas_texture: ImageTexture = null
	var atlas_format: String = "webp"


static func load_from_file(path: String) -> LoadedEbonePackage:
	var raw: PackedByteArray = FileAccess.get_file_as_bytes(path)
	if raw.is_empty():
		push_error("EgoBoneLoader: failed to read file '%s' (err=%d)." % [path, FileAccess.get_open_error()])
		return null
	return load_from_bytes(raw)


static func load_from_bytes(raw: PackedByteArray) -> LoadedEbonePackage:
	if raw.size() < 16:
		push_error("EgoBoneLoader: buffer too small for 16-byte EGOB header.")
		return null

	for i: int in range(4):
		if raw[i] != MAGIC_EGOB[i]:
			push_error("EgoBoneLoader: invalid magic bytes; expected 'EGOB'.")
			return null

	var stream: StreamPeerBuffer = StreamPeerBuffer.new()
	stream.big_endian = false
	stream.data_array = raw
	stream.seek(4)

	var version: int = stream.get_u16()
	var flags: int = stream.get_u16()
	var json_len: int = stream.get_u32()
	var atlas_len: int = stream.get_u32()

	if version != 1:
		push_error("EgoBoneLoader: unsupported container version %d." % version)
		return null

	var min_size: int = 16 + json_len + atlas_len
	if raw.size() < min_size:
		push_error("EgoBoneLoader: truncated .ebone payload.")
		return null

	var json_bytes: PackedByteArray = raw.slice(16, 16 + json_len)
	var json_text: String = json_bytes.get_string_from_utf8()
	var parsed: Variant = JSON.parse_string(json_text)
	if typeof(parsed) != TYPE_DICTIONARY:
		push_error("EgoBoneLoader: embedded JSON is not a valid object.")
		return null

	var atlas_bytes: PackedByteArray = raw.slice(16 + json_len, 16 + json_len + atlas_len)
	var pkg: LoadedEbonePackage = LoadedEbonePackage.new()
	pkg.version = version
	pkg.flags = flags
	pkg.document = parsed as Dictionary
	pkg.atlas_format = "png" if (flags & FLAG_ATLAS_PNG) != 0 else "webp"

	if not atlas_bytes.is_empty():
		var img: Image = Image.new()
		var err: Error = OK
		if pkg.atlas_format == "png":
			err = img.load_png_from_buffer(atlas_bytes)
		else:
			err = img.load_webp_from_buffer(atlas_bytes)
		if err == OK:
			pkg.atlas_texture = ImageTexture.create_from_image(img)
		else:
			push_warning("EgoBoneLoader: failed to decode embedded %s atlas (err=%d)." % [pkg.atlas_format, err])

	return pkg
