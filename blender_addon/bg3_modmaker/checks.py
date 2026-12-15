"""Validation, automatic fixes and export for clothing meshes.

Rules come from what BG3 and LSLib's glTF -> GR2 converter need:
  * every vertex is weighted to at least one skeleton bone (otherwise the glTF
    exporter invents a 'neutral_bone' and the GR2 conversion fails);
  * at most 4 bone influences per vertex, normalised;
  * one material per mesh object (the converter reads one primitive per mesh);
  * a UV map (tangents are derived from it);
  * object transforms applied, so the mesh sits in the body's bind space.
"""

import re
import os

import bpy
from mathutils import Matrix

MAX_INFLUENCES = 4
VERTEX_WARN_LIMIT = 65535
EPS = 1e-4


def _result(check, label, status="ok", message=None, fix=False):
    return {"check": check, "label": label, "status": status, "message": message, "fix": fix}


def _names(objs, limit=3):
    names = [o.name for o in objs]
    if len(names) > limit:
        return ", ".join(names[:limit]) + " (+%d more)" % (len(names) - limit)
    return ", ".join(names)


def _is_identity(m):
    ident = Matrix.Identity(4)
    return all(abs(m[r][c] - ident[r][c]) < EPS for r in range(4) for c in range(4))


def _armature_modifier(obj, arm):
    for mod in obj.modifiers:
        if mod.type == "ARMATURE" and mod.object == arm:
            return mod
    return None


def _bone_group_indices(obj, arm):
    """Indices of vertex groups that correspond to a bone of the armature."""
    bones = set(b.name for b in arm.data.bones)
    return set(g.index for g in obj.vertex_groups if g.name in bones)


# --------------------------------------------------------------------------- checks


def check_mesh(meshes):
    label = "Mesh"
    if not meshes:
        return _result("mesh", label, "error", "No clothing mesh found. Import or model one next to the body.")
    empty = [o for o in meshes if len(o.data.polygons) == 0]
    if empty:
        return _result("mesh", label, "error", "No faces in: %s" % _names(empty))
    big = [o for o in meshes if len(o.data.vertices) > VERTEX_WARN_LIMIT]
    if big:
        return _result(
            "mesh", label, "warning",
            "Over %d vertices in: %s. Consider splitting or decimating." % (VERTEX_WARN_LIMIT, _names(big)),
        )
    total = sum(len(o.data.polygons) for o in meshes)
    return _result("mesh", label, "ok", "%d mesh(es), %d faces" % (len(meshes), total))


def check_transforms(meshes, arm):
    label = "Transforms applied"
    bad = [o for o in meshes if not _is_identity(o.matrix_world)]
    if arm is not None and not _is_identity(arm.matrix_world):
        return _result("transforms", label, "error", "The body armature was moved. Reset its transform.", True)
    if bad:
        return _result("transforms", label, "error", "Unapplied location/rotation/scale on: %s" % _names(bad), True)
    return _result("transforms", label)


def check_materials(meshes):
    label = "Materials"
    multi = [o for o in meshes if len([s for s in o.material_slots if s.material]) > 1]
    if multi:
        return _result(
            "materials", label, "error",
            "More than one material on: %s. Each mesh object may use one material." % _names(multi), True,
        )
    none = [o for o in meshes if not any(s.material for s in o.material_slots)]
    if none:
        return _result(
            "materials", label, "warning",
            "No material on: %s. The item will use a plain default material in game." % _names(none),
        )
    return _result("materials", label)


def _base_color_image(material):
    if not material.use_nodes or material.node_tree is None:
        return None
    for node in material.node_tree.nodes:
        if node.type == "BSDF_PRINCIPLED":
            sock = node.inputs.get("Base Color")
            if sock and sock.is_linked:
                return _upstream_image(sock.links[0].from_node, set())
    return None


def _upstream_image(node, seen):
    """First image texture feeding a node, looking through mix/colour-adjust nodes in between."""
    if node in seen:
        return None
    seen.add(node)
    if node.type == "TEX_IMAGE":
        # The blood & dirt preview adds its own image node; it is not part of the material.
        return None if node.name.startswith("BG3MM_wear_") else node.image
    for sock in node.inputs:
        if sock.is_linked:
            image = _upstream_image(sock.links[0].from_node, seen)
            if image is not None:
                return image
    return None


def _image_missing(image):
    """True when an image points at a file that is not there (and is not packed into the .blend).

    Whether Blender has the pixels in memory right now says nothing: images are only loaded when
    something displays them.
    """
    if image.packed_file is not None or image.source != "FILE":
        return False
    path = bpy.path.abspath(image.filepath, library=image.library)
    return not path or not os.path.isfile(path)


def check_textures(meshes):
    label = "Textures"
    missing = []
    broken = []
    for obj in meshes:
        for slot in obj.material_slots:
            mat = slot.material
            if mat is None:
                continue
            image = _base_color_image(mat)
            if image is None:
                missing.append(mat.name)
            elif _image_missing(image):
                broken.append(image.name)
    if broken:
        return _result("textures", label, "error", "Image files could not be loaded: %s" % ", ".join(sorted(set(broken))))
    if missing:
        return _result(
            "textures", label, "warning",
            "No base colour texture on: %s. Connect an Image Texture to Base Color." % ", ".join(sorted(set(missing))),
        )
    return _result("textures", label)


def check_uvs(meshes):
    label = "UV map"
    bad = [o for o in meshes if len(o.data.uv_layers) == 0]
    if bad:
        return _result("uvs", label, "error", "No UV map on: %s" % _names(bad), True)
    # Faces whose UVs collapse to a point or a line have no tangent direction, so normal maps
    # cannot shade them. The mesh still converts; those faces just shade flat.
    collapsed = {}
    for obj in meshes:
        n = _collapsed_uv_faces(obj)
        if n:
            collapsed[obj.name] = n
    if collapsed:
        detail = ", ".join("%s: %d" % kv for kv in collapsed.items())
        return _result(
            "uvs", label, "warning",
            "Faces with zero UV area (%s). They will shade flat; unwrap them again if that shows." % detail,
        )
    return _result("uvs", label)


def _collapsed_uv_faces(obj):
    uv = obj.data.uv_layers.active
    if uv is None:
        return 0
    # Read all UVs in one call; per-loop attribute access is slow on large meshes.
    flat = [0.0] * (len(uv.uv) * 2)
    uv.uv.foreach_get("vector", flat)
    count = 0
    for poly in obj.data.polygons:
        loops = range(poly.loop_start, poly.loop_start + poly.loop_total)
        pts = [(flat[i * 2], flat[i * 2 + 1]) for i in loops]
        # Shoelace area of the UV polygon.
        area = 0.0
        for a, b in zip(pts, pts[1:] + pts[:1]):
            area += a[0] * b[1] - b[0] * a[1]
        if abs(area) < 1e-10:
            count += 1
    return count


def check_armature(meshes, arm):
    label = "Armature"
    if arm is None:
        return _result("armature", label, "error", "The base body armature is missing. Relaunch Blender from the app.")
    bad = [o for o in meshes if _armature_modifier(o, arm) is None]
    if bad:
        return _result("armature", label, "error", "Not bound to the body skeleton: %s" % _names(bad), True)
    return _result("armature", label)


def check_weights(meshes, arm):
    label = "Rig & weights"
    if arm is None:
        return _result("weights", label, "error", "No armature to weight against.")
    unweighted = {}
    over = {}
    unnormalized = {}
    for obj in meshes:
        bone_groups = _bone_group_indices(obj, arm)
        n_unweighted = n_over = n_unnorm = 0
        for v in obj.data.vertices:
            weights = [g.weight for g in v.groups if g.group in bone_groups and g.weight > 0.0]
            if not weights:
                n_unweighted += 1
                continue
            if len(weights) > MAX_INFLUENCES:
                n_over += 1
            if abs(sum(weights) - 1.0) > 0.01:
                n_unnorm += 1
        if n_unweighted:
            unweighted[obj.name] = n_unweighted
        if n_over:
            over[obj.name] = n_over
        if n_unnorm:
            unnormalized[obj.name] = n_unnorm

    if unweighted:
        detail = ", ".join("%s: %d" % kv for kv in unweighted.items())
        return _result(
            "weights", label, "error",
            "Vertices with no bone weight (%s). Fix copies weights from the body for those meshes." % detail, True,
        )
    if over:
        detail = ", ".join("%s: %d" % kv for kv in over.items())
        return _result(
            "weights", label, "error", "More than %d bone influences (%s)." % (MAX_INFLUENCES, detail), True,
        )
    if unnormalized:
        detail = ", ".join("%s: %d" % kv for kv in unnormalized.items())
        return _result("weights", label, "warning", "Weights do not sum to 1 (%s)." % detail, True)
    return _result("weights", label)


def run_all(scene, meshes, arm):
    results = [check_mesh(meshes)]
    if meshes:
        results += [
            check_transforms(meshes, arm),
            check_materials(meshes),
            check_textures(meshes),
            check_uvs(meshes),
            check_armature(meshes, arm),
            check_weights(meshes, arm),
        ]
    return results


# --------------------------------------------------------------------------- fixes


def _ensure_object_mode(context):
    if context.mode != "OBJECT":
        bpy.ops.object.mode_set(mode="OBJECT")


def bind_to_armature(obj, arm):
    if obj.parent != arm:
        world = obj.matrix_world.copy()
        obj.parent = arm
        obj.matrix_parent_inverse = arm.matrix_world.inverted()
        obj.matrix_world = world
    if _armature_modifier(obj, arm) is None:
        # Reuse an armature modifier pointing elsewhere rather than stacking two.
        mod = next((m for m in obj.modifiers if m.type == "ARMATURE"), None)
        if mod is None:
            mod = obj.modifiers.new("Armature", "ARMATURE")
        mod.object = arm


def apply_transforms(obj):
    """Bake the world transform into the vertices so the object ends up at identity."""
    world = obj.matrix_world.copy()
    if _is_identity(world):
        return
    if obj.data.users > 1:
        obj.data = obj.data.copy()
    obj.data.transform(world)
    obj.data.update()
    obj.matrix_parent_inverse = Matrix.Identity(4) if obj.parent is None else obj.parent.matrix_world.inverted()
    obj.matrix_world = Matrix.Identity(4)


def limit_and_normalize(context, obj, arm=None):
    """Keep the strongest MAX_INFLUENCES bone weights per vertex and normalise them."""
    if arm is None:
        arm = next((m.object for m in obj.modifiers if m.type == "ARMATURE" and m.object), None)
    if arm is None:
        return
    _ensure_object_mode(context)
    bone_groups = _bone_group_indices(obj, arm)
    groups = {g.index: g for g in obj.vertex_groups}
    for v in obj.data.vertices:
        entries = sorted(
            ((g.group, g.weight) for g in v.groups if g.group in bone_groups and g.weight > 0.0),
            key=lambda e: e[1], reverse=True,
        )
        if not entries:
            continue
        keep, drop = entries[:MAX_INFLUENCES], entries[MAX_INFLUENCES:]
        total = sum(w for _, w in keep)
        for idx, _ in drop:
            groups[idx].remove([v.index])
        if total > 0 and (drop or abs(total - 1.0) > 1e-5):
            for idx, w in keep:
                groups[idx].add([v.index], w / total, "REPLACE")


def transfer_weights(context, source, target, only=None):
    """Copy bone weights from the nearest point on the body surface.
    `only`: the vertices to give weights to; every other vertex keeps the weights it has. Without it the
    whole mesh is redone, which wipes weights that were fine (seen on a private part, whose hand-set weights
    were replaced by the thighs' because a few of its vertices had none)."""
    _ensure_object_mode(context)
    existing = set(g.name for g in target.vertex_groups)
    for g in source.vertex_groups:
        if g.name not in existing:
            target.vertex_groups.new(name=g.name)

    mod = target.modifiers.new("bg3mm_transfer", "DATA_TRANSFER")
    mod.object = source
    mod.use_vert_data = True
    mod.data_types_verts = {"VGROUP_WEIGHTS"}
    mod.vert_mapping = "POLYINTERP_NEAREST"
    mod.layers_vgroup_select_src = "ALL"
    mod.layers_vgroup_select_dst = "NAME"
    mask = None
    if only is not None:
        mask = target.vertex_groups.new(name="bg3mm_transfer_only")
        mask.add(list(only), 1.0, "REPLACE")
        mod.vertex_group = mask.name
    # Must evaluate before the armature deforms the mesh.
    target.modifiers.move(len(target.modifiers) - 1, 0)
    with context.temp_override(object=target, active_object=target, selected_objects=[target]):
        bpy.ops.object.modifier_apply(modifier=mod.name)

    if mask is not None:
        target.vertex_groups.remove(target.vertex_groups[mask.name])
    # Drop the groups made above that ended up unused, to keep the mesh tidy. Groups the mesh had before
    # stay even when empty: they may be ones the user set up (physics groups, a selection for a swaying part).
    used = set()
    for v in target.data.vertices:
        for g in v.groups:
            if g.weight > 0.0:
                used.add(g.group)
    for g in [g for g in target.vertex_groups if g.index not in used and g.name not in existing]:
        target.vertex_groups.remove(g)


def separate_by_material(context, obj):
    _ensure_object_mode(context)
    for o in context.view_layer.objects:
        if o.select_get():
            o.select_set(False)
    obj.select_set(True)
    context.view_layer.objects.active = obj
    bpy.ops.object.mode_set(mode="EDIT")
    bpy.ops.mesh.select_all(action="SELECT")
    bpy.ops.mesh.separate(type="MATERIAL")
    bpy.ops.object.mode_set(mode="OBJECT")
    # Each resulting object keeps only the slot it uses.
    for o in context.selected_objects:
        if o.type != "MESH":
            continue
        used = set(p.material_index for p in o.data.polygons)
        if len(used) == 1 and len(o.material_slots) > 1:
            mat = o.material_slots[next(iter(used))].material
            o.data.materials.clear()
            o.data.materials.append(mat)


def smart_uv(context, obj):
    _ensure_object_mode(context)
    for o in context.view_layer.objects:
        if o.select_get():
            o.select_set(False)
    obj.select_set(True)
    context.view_layer.objects.active = obj
    bpy.ops.object.mode_set(mode="EDIT")
    bpy.ops.mesh.select_all(action="SELECT")
    bpy.ops.uv.smart_project()
    bpy.ops.object.mode_set(mode="OBJECT")


def apply_fix(context, check, meshes, arm):
    _ensure_object_mode(context)
    if check == "transforms":
        if arm is not None:
            arm.matrix_world = Matrix.Identity(4)
        for obj in meshes:
            apply_transforms(obj)
        return "Applied transforms"
    if check == "materials":
        for obj in list(meshes):
            if len([s for s in obj.material_slots if s.material]) > 1:
                separate_by_material(context, obj)
        return "Split meshes by material"
    if check == "uvs":
        for obj in meshes:
            if len(obj.data.uv_layers) == 0:
                smart_uv(context, obj)
        return "Created UV maps with Smart UV Project"
    if check == "armature":
        for obj in meshes:
            bind_to_armature(obj, arm)
        return "Bound meshes to the body skeleton"
    if check == "weights":
        bodies = [
            o for o in context.scene.objects
            if o.type == "MESH" and o.get("bg3mm_role") == "body" and o.get("bg3mm_part") != "head"
        ]
        source = max(bodies, key=lambda o: len(o.data.vertices)) if bodies else None
        for obj in meshes:
            bone_groups = _bone_group_indices(obj, arm)
            unweighted = [
                v.index for v in obj.data.vertices
                if not any(g.group in bone_groups and g.weight > 0.0 for g in v.groups)
            ]
            if unweighted:
                part = obj.name.lstrip("_ ").lower()
                if part.startswith("physics_"):
                    part = part[len("physics_"):].lstrip("_ ")
                if part.startswith("private") and "Root_M" in arm.data.bones:
                    # A private part hangs from the pelvis; the nearest body surface (a thigh) is the wrong
                    # thing to follow. What swings is set in its physics groups, not here.
                    (obj.vertex_groups.get("Root_M") or obj.vertex_groups.new(name="Root_M")).add(unweighted, 1.0, "REPLACE")
                    bind_to_armature(obj, arm)
                elif source is not None:
                    # only the vertices that have no weight: the others keep theirs
                    transfer_weights(context, source, obj, unweighted)
                    bind_to_armature(obj, arm)
            limit_and_normalize(context, obj, arm)
        return "Repaired weights"
    return "Nothing to fix"


# --------------------------------------------------------------------------- export


# Shape keys that are not sent: ones for private parts.
_PRIVATE_KEY = re.compile(r"anal|anus|genital|penis|vagin|pussy|labia|clit|testic|scrot|nsfw|erect|cum", re.IGNORECASE)


def prune_shape_keys(obj):
    """Before sending: every shape key back to zero, and those dropped that would only be dead weight in
    the game file: ones that move nothing on this mesh (avatar tools copy the whole list onto every
    mesh), and ones for private parts. Returns the names that are kept."""
    import numpy as np
    keys = obj.data.shape_keys
    if keys is None:
        return []
    n = len(obj.data.vertices)
    ref = np.empty(n * 3, dtype=np.float32)  # Blender's own number size: a straight copy
    keys.reference_key.data.foreach_get("co", ref)
    doomed = []
    co = np.empty(n * 3, dtype=np.float32)
    for block in keys.key_blocks:
        block.value = 0.0
        if block == keys.reference_key:
            continue
        block.data.foreach_get("co", co)
        if n == 0 or np.abs(co - ref).max() < 1e-6 or _PRIVATE_KEY.search(block.name):
            doomed.append(block)
    for block in doomed:
        obj.shape_key_remove(block)
    keys = obj.data.shape_keys
    if keys is not None and len(keys.key_blocks) <= 1:
        obj.shape_key_clear()
        return []
    return [b.name for b in keys.key_blocks[1:]] if keys is not None else []


def export_glb(context, meshes, arm, path):
    _ensure_object_mode(context)
    view_layer = context.view_layer
    previous = [(o, o.select_get()) for o in view_layer.objects]
    previous_active = view_layer.objects.active
    try:
        for o in view_layer.objects:
            o.select_set(False)
        for o in meshes:
            o.select_set(True)
            # glTF names meshes after the mesh datablock; the game mesh should carry the object name.
            # An older datablock may still hold that name (from an earlier import); move it aside.
            if o.data.users == 1 and o.data.name != o.name:
                other = bpy.data.meshes.get(o.name)
                if other is not None and other is not o.data:
                    other.name = o.name + "_old"
                o.data.name = o.name
        arm.select_set(True)
        view_layer.objects.active = arm
        # Shape keys go along (the game has blend shapes). Blender cannot both apply modifiers and
        # keep shape keys, so with shape keys the meshes are written as they are.
        for o in meshes:
            prune_shape_keys(o)
        has_keys = any(o.data.shape_keys is not None and len(o.data.shape_keys.key_blocks) > 1 for o in meshes)
        bpy.ops.export_scene.gltf(
            filepath=path,
            export_format="GLB",
            use_selection=True,
            export_yup=True,
            export_apply=not has_keys,
            export_skins=True,
            export_all_influences=False,
            export_def_bones=False,
            export_animations=False,
            export_morph=has_keys,
            # The mod maker gives every shape key the game's own neutral shading and never reads these;
            # leaving them out halves the file and the time for an avatar with hundreds of shape keys.
            export_morph_normal=False,
            export_morph_tangent=False,
            export_try_sparse_sk=False,  # the game's converter cannot read sparsely packed shape keys
            export_try_omit_sparse_sk=False,
            export_normals=True,
            export_texcoords=True,
            export_materials="EXPORT",
            export_cameras=False,
            export_lights=False,
        )
    finally:
        for o, was in previous:
            try:
                o.select_set(was)
            except RuntimeError:
                pass  # object became unselectable
        view_layer.objects.active = previous_active
