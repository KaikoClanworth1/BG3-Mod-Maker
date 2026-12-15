"""Blood & dirt preview.

In game, a bloodied or dirty character gets blood and dirt layered over their clothing from one
shared splatter texture (red channel = blood, green channel = dirt), mapped with the mesh's own
UVs. This puts the same layers into the viewport materials so the effect can be judged while
texturing. The nodes are preview-only: they are removed before the mesh is exported.
"""

import os

import bpy

PREFIX = "BG3MM_wear_"
BLOOD_COLOR = (0.1294, 0.0078, 0.0039, 1.0)
DIRT_COLOR = (0.1176, 0.0667, 0.0471, 1.0)


def _materials(meshes):
    seen = []
    for obj in meshes:
        for slot in obj.material_slots:
            mat = slot.material
            if mat is not None and mat not in seen:
                seen.append(mat)
    return seen


def _principled(mat):
    if not mat.use_nodes or mat.node_tree is None:
        return None
    return next((n for n in mat.node_tree.nodes if n.type == "BSDF_PRINCIPLED"), None)


def _color_sockets(mix):
    """(A, B, Result) colour sockets of a Mix node set to colour mode."""
    a = next(s for s in mix.inputs if s.type == "RGBA" and s.name == "A")
    b = next(s for s in mix.inputs if s.type == "RGBA" and s.name == "B")
    out = next(s for s in mix.outputs if s.type == "RGBA")
    return a, b, out


def is_active(meshes):
    return any(n.name.startswith(PREFIX) for m in _materials(meshes) if m.node_tree for n in m.node_tree.nodes)


def _set_ranges(tree, blood, dirt):
    for name, amount, width in (("dirt_range", dirt, 0.35), ("blood_range", blood, 0.25)):
        node = tree.nodes.get(PREFIX + name)
        if node is not None:
            node.inputs["From Min"].default_value = 1.0 - amount
            node.inputs["From Max"].default_value = 1.0 - amount + width


def update_amounts(meshes, blood, dirt):
    for mat in _materials(meshes):
        if mat.node_tree is not None:
            _set_ranges(mat.node_tree, blood, dirt)


def apply(meshes, splatter_path, blood, dirt):
    """Insert the overlay between each material's base colour and its Principled BSDF."""
    if not splatter_path or not os.path.isfile(splatter_path):
        raise RuntimeError("The game's splatter texture is not available. Relaunch Blender from the app.")
    image = bpy.data.images.load(splatter_path, check_existing=True)
    image.colorspace_settings.name = "Non-Color"

    count = 0
    for mat in _materials(meshes):
        bsdf = _principled(mat)
        if bsdf is None:
            continue
        tree = mat.node_tree
        if any(n.name.startswith(PREFIX) for n in tree.nodes):
            _set_ranges(tree, blood, dirt)
            count += 1
            continue
        base = bsdf.inputs["Base Color"]
        x, y = bsdf.location.x - 260, bsdf.location.y + 260

        tex = tree.nodes.new("ShaderNodeTexImage")
        tex.name = PREFIX + "splatter"
        tex.label = "BG3 splatter (preview)"
        tex.image = image
        tex.location = (x - 900, y)
        sep = tree.nodes.new("ShaderNodeSeparateColor")
        sep.name = PREFIX + "channels"
        sep.location = (x - 620, y)
        tree.links.new(tex.outputs["Color"], sep.inputs[0])

        masks = {}
        for i, (key, channel, strength) in enumerate((("dirt", "Green", 0.85), ("blood", "Red", 0.92))):
            rng = tree.nodes.new("ShaderNodeMapRange")
            rng.name = PREFIX + key + "_range"
            rng.clamp = True
            rng.interpolation_type = "SMOOTHSTEP"
            rng.inputs["To Min"].default_value = 0.0
            rng.inputs["To Max"].default_value = strength
            rng.location = (x - 420, y - i * 260)
            tree.links.new(sep.outputs[channel], rng.inputs["Value"])
            masks[key] = rng

        mixes = []
        for i, (key, colour) in enumerate((("dirt", DIRT_COLOR), ("blood", BLOOD_COLOR))):
            mix = tree.nodes.new("ShaderNodeMix")
            mix.name = PREFIX + key + "_mix"
            mix.label = "BG3 %s (preview)" % key
            mix.data_type = "RGBA"
            mix.location = (x - 200 + i * 180, y - i * 60)
            a, b, _ = _color_sockets(mix)
            b.default_value = colour
            tree.links.new(masks[key].outputs["Result"], mix.inputs["Factor"])
            mixes.append(mix)

        first_a, _, first_out = _color_sockets(mixes[0])
        second_a, _, second_out = _color_sockets(mixes[1])
        if base.is_linked:
            tree.links.new(base.links[0].from_socket, first_a)
        else:
            first_a.default_value = base.default_value
        tree.links.new(first_out, second_a)
        tree.links.new(second_out, base)
        _set_ranges(tree, blood, dirt)
        count += 1
    return count


def remove(meshes):
    """Take the overlay out again, restoring each material's original base colour link."""
    count = 0
    for mat in _materials(meshes):
        bsdf = _principled(mat)
        tree = mat.node_tree
        if tree is None:
            continue
        first = tree.nodes.get(PREFIX + "dirt_mix")
        if bsdf is not None and first is not None:
            a, _, _ = _color_sockets(first)
            base = bsdf.inputs["Base Color"]
            for link in list(base.links):
                tree.links.remove(link)
            if a.is_linked:
                tree.links.new(a.links[0].from_socket, base)
            else:
                base.default_value = a.default_value
        doomed = [n for n in tree.nodes if n.name.startswith(PREFIX)]
        for node in doomed:
            tree.nodes.remove(node)
        if doomed:
            count += 1
    return count
