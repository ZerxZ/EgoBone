@tool
extends EditorPlugin


func _enter_tree() -> void:
	add_custom_type(
		"EgoBonePuppetGD",
		"Node2D",
		preload("res://addons/egobone/egobone_puppet.gd"),
		null
	)


func _exit_tree() -> void:
	remove_custom_type("EgoBonePuppetGD")
