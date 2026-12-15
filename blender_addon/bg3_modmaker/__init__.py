"""BG3 Mod Maker bridge add-on.

Loaded by the BG3 Mod Maker desktop app. It imports the base body for the race the
user picked, offers a few fitting helpers, validates the clothing mesh against what
the game (and LSLib's GR2 converter) needs, and sends the result back to the app.
"""

bl_info = {
    "name": "BG3 Mod Maker Bridge",
    "author": "BG3 Mod Maker",
    "version": (0, 1, 0),
    "blender": (4, 2, 0),
    "location": "3D Viewport > Sidebar > BG3 Mod Maker",
    "description": "Fit clothing to Baldur's Gate 3 bodies and send it back to BG3 Mod Maker",
    "category": "Import-Export",
}

import json
import math
import os
import re
import urllib.error
import urllib.parse
import urllib.request

import bpy
from bpy.props import BoolProperty, EnumProperty, FloatProperty, StringProperty
from bpy_extras.io_utils import ImportHelper
from mathutils import Matrix, Vector

from . import avatar, checks, gamemodels, physgroups, physics, prop, springs, wear

ROLE_PROP = "bg3mm_role"  # "body" | "armature" on objects the app imported
PART_PROP = "bg3mm_part"  # "head" on the head reference mesh
HEAD_BONE = "Head_M"
PIECE_PROP = "bg3mm_piece"  # the item of a set a mesh belongs to (its id); none = the item the file was opened for
SESSION_PROP = "bg3mm_session"  # scene property: path to session.json
BODY_COLLECTION = "BG3 Base Body"


# --------------------------------------------------------------------------- session


def read_session(scene):
    path = scene.get(SESSION_PROP)
    if not path or not os.path.isfile(path):
        return None
    try:
        with open(path, "r", encoding="utf-8") as f:
            data = json.load(f)
        data["_path"] = path
        return data
    except (OSError, ValueError):
        return None


def find_armature(scene):
    for obj in scene.objects:
        if obj.type == "ARMATURE" and obj.get(ROLE_PROP) == "armature":
            return obj
    return None


def body_meshes(scene):
    return [o for o in scene.objects if o.type == "MESH" and o.get(ROLE_PROP) == "body"]


def outfit_meshes(scene):
    """Every visible mesh that is not part of the imported base body."""
    return [
        o
        for o in scene.objects
        if o.type == "MESH" and o.get(ROLE_PROP) not in ("body", "weapon", "wear", "ref") and not o.hide_get() and not o.hide_viewport
    ]


def import_body(context, session):
    """Import the base body GLB and tag everything that came with it."""
    before = set(bpy.data.objects)
    try:
        # Without this the importer adds an icosphere mesh to draw bones with.
        bpy.ops.import_scene.gltf(filepath=session["bodyGlb"], disable_bone_shape=True)
    except TypeError:
        bpy.ops.import_scene.gltf(filepath=session["bodyGlb"])
    imported = [o for o in bpy.data.objects if o not in before]

    coll = bpy.data.collections.get(BODY_COLLECTION)
    if coll is None:
        coll = bpy.data.collections.new(BODY_COLLECTION)
        context.scene.collection.children.link(coll)

    for obj in imported:
        if obj.type == "ARMATURE":
            obj[ROLE_PROP] = "armature"
            obj.show_in_front = False
            obj.data.display_type = "STICK"
        elif obj.type == "MESH":
            obj[ROLE_PROP] = "body"
            # The body is a fitting reference: visible, but not selectable by accident.
            obj.hide_select = True
        for c in list(obj.users_collection):
            c.objects.unlink(obj)
        coll.objects.link(obj)
    return imported


def head_meshes(scene):
    return [o for o in scene.objects if o.type == "MESH" and o.get(PART_PROP) == "head"]


def skin_meshes(scene):
    """Body meshes that carry the body's skin weights (the head reference does not)."""
    return [o for o in body_meshes(scene) if o.get(PART_PROP) != "head"]


def import_head(context, glb_path):
    """Add the stock head as a static fitting reference.

    The head file comes with its own face rig; clothing is skinned to the body skeleton, so the
    rig and the head's weights are dropped and only the shape is kept, in place on the neck.
    """
    before = set(bpy.data.objects)
    try:
        bpy.ops.import_scene.gltf(filepath=glb_path, disable_bone_shape=True)
    except TypeError:
        bpy.ops.import_scene.gltf(filepath=glb_path)
    imported = [o for o in bpy.data.objects if o not in before]
    coll = bpy.data.collections.get(BODY_COLLECTION)
    if coll is None:
        coll = bpy.data.collections.new(BODY_COLLECTION)
        context.scene.collection.children.link(coll)
    for obj in [o for o in imported if o.type == "MESH"]:
        world = obj.matrix_world.copy()
        obj.parent = None
        obj.matrix_world = world
        for mod in [m for m in obj.modifiers if m.type == "ARMATURE"]:
            obj.modifiers.remove(mod)
        obj.vertex_groups.clear()
        obj[ROLE_PROP] = "body"
        obj[PART_PROP] = "head"
        obj.hide_select = True
        for c in list(obj.users_collection):
            c.objects.unlink(obj)
        coll.objects.link(obj)
    for obj in imported:
        if obj.type != "MESH":
            data = obj.data if obj.type == "ARMATURE" else None
            bpy.data.objects.remove(obj, do_unlink=True)
            if data is not None and data.users == 0:
                bpy.data.armatures.remove(data)


def _import_glb(path):
    before = set(bpy.data.objects)
    try:
        bpy.ops.import_scene.gltf(filepath=path, disable_bone_shape=True)
    except TypeError:
        bpy.ops.import_scene.gltf(filepath=path)
    return [o for o in bpy.data.objects if o not in before]


def _remove_objects(objects):
    for obj in objects:
        data = obj.data
        kind = obj.type
        bpy.data.objects.remove(obj, do_unlink=True)
        if data is not None and data.users == 0:
            if kind == "MESH":
                bpy.data.meshes.remove(data)
            elif kind == "ARMATURE":
                bpy.data.armatures.remove(data)


def remap_to_head(meshes, src_arm, head_glb):
    """Move stock hair from the head it was modelled on to this body's head.

    Stock hair is skinned to hair sockets of a face rig, and the game re-poses it on whichever
    head wears it. The same is done here once: every vertex follows its bones from where they
    sit in the hair's own rig to where they sit in this head's rig.
    """
    if src_arm is None or not head_glb or not os.path.isfile(head_glb):
        return 0
    temp = _import_glb(head_glb)
    moved = 0
    try:
        dst_arm = next((o for o in temp if o.type == "ARMATURE"), None)
        if dst_arm is None:
            return 0
        # Head rigs without hair sockets: follow the head bone, scaled by the size of the skull.
        fallback = None
        s_head = src_arm.data.bones.get(HEAD_BONE)
        d_head = dst_arm.data.bones.get(HEAD_BONE)
        if s_head is not None and d_head is not None:
            from mathutils import Matrix
            s_pos = (src_arm.matrix_world @ s_head.matrix_local).translation
            d_pos = (dst_arm.matrix_world @ d_head.matrix_local).translation
            scale = 1.0
            s_top = src_arm.data.bones.get("Socket_Hair_Top_M")
            d_end = dst_arm.data.bones.get("HeadEnd_M_endBone")
            if s_top is not None and d_end is not None:
                s_len = ((src_arm.matrix_world @ s_top.matrix_local).translation - s_pos).length
                d_len = ((dst_arm.matrix_world @ d_end.matrix_local).translation - d_pos).length + 0.003
                if s_len > 1e-4:
                    scale = min(1.2, max(0.8, d_len / s_len))
            fallback = Matrix.Translation(d_pos) @ Matrix.Scale(scale, 4) @ Matrix.Translation(-s_pos)
        for obj in meshes:
            mats = {}
            for group in obj.vertex_groups:
                sb = src_arm.data.bones.get(group.name)
                db = dst_arm.data.bones.get(group.name)
                if sb is not None and db is not None and group.name.startswith("Socket_Hair"):
                    mats[group.index] = (dst_arm.matrix_world @ db.matrix_local) @ (src_arm.matrix_world @ sb.matrix_local).inverted()
                elif fallback is not None:
                    mats[group.index] = fallback
            if not mats:
                continue
            world = obj.matrix_world.copy()
            inverse = world.inverted()
            for v in obj.data.vertices:
                p = world @ v.co
                acc = None
                total = 0.0
                for ge in v.groups:
                    m = mats.get(ge.group)
                    if m is None or ge.weight <= 0.0:
                        continue
                    q = (m @ p) * ge.weight
                    acc = q if acc is None else acc + q
                    total += ge.weight
                if acc is not None and total > 0.0:
                    v.co = inverse @ (acc / total)
            obj.data.update()
            moved += 1
    finally:
        _remove_objects(temp)
    return moved


def refit_to_skeleton(meshes, src_arm, dst_arm):
    """Move meshes made for one skeleton onto another that has the same bones in other places.

    A stock item is skinned to the stock skeleton; a mod race keeps the same bones (same names and
    orientations) at its own joint positions. Each vertex follows its bones from where they sit in
    the stock skeleton to where they sit in the race's, blended by its weights, which carries
    sleeves to the arms and hems to the legs as a starting point for fitting by hand. Each bone's
    part is also made longer or shorter along the bone by how that bone differs on the race, so an
    item made for a taller body (a human's on a small race) ends where the limb does.
    """
    import numpy as np
    if src_arm is None or dst_arm is None:
        return 0

    def head(arm, bone):
        return np.array(arm.matrix_world @ bone.head_local)

    # How much longer each bone is on the race, and along which line: towards its one child, or
    # for a bone that branches (pelvis, chest) towards the child on the centre line. Only length is
    # resized; girth is left alone, since a short race is not a thin one.
    own = {}
    for sb in src_arm.data.bones:
        db = dst_arm.data.bones.get(sb.name)
        if db is None:
            continue
        shared = [c for c in sb.children if dst_arm.data.bones.get(c.name) is not None]
        if len(shared) > 1:
            shared = [c for c in shared if c.name.endswith("_M")]
        if len(shared) != 1:
            continue
        child = shared[0]
        along = head(src_arm, child) - head(src_arm, sb)
        to = head(dst_arm, dst_arm.data.bones[child.name]) - head(dst_arm, db)
        length, new_length = np.linalg.norm(along), np.linalg.norm(to)
        if length > 0.02 and new_length > 0.005:
            own[sb.name] = (along / length, to / new_length, float(min(3.0, max(0.3, new_length / length))))

    def scale_of(bone):
        return own.get(bone.name)

    moved = 0
    for obj in meshes:
        shift = {}
        for group in obj.vertex_groups:
            sb = src_arm.data.bones.get(group.name)
            db = None
            walk = sb
            # A bone the race's skeleton lacks follows its nearest parent that it does have.
            while walk is not None and db is None:
                db = dst_arm.data.bones.get(walk.name)
                if db is None:
                    walk = walk.parent
            if sb is None or db is None or walk is None:
                continue
            shift[group.index] = (head(src_arm, walk), head(dst_arm, db), scale_of(walk))
        if not shift:
            continue
        world = np.array(obj.matrix_world)
        inverse = np.linalg.inv(world)
        n = len(obj.data.vertices)
        co = np.empty(n * 3, dtype=np.float64)
        obj.data.vertices.foreach_get("co", co)
        pos = np.concatenate([co.reshape(n, 3), np.ones((n, 1))], axis=1) @ world.T
        for v in obj.data.vertices:
            total = 0.0
            acc = np.zeros(3)
            here = pos[v.index, :3]
            for ge in v.groups:
                d = shift.get(ge.group)
                if d is None or ge.weight <= 0.0:
                    continue
                rel = here - d[0]
                if d[2] is not None:
                    axis, new_axis, ratio = d[2]
                    along = float(rel @ axis)
                    rel = rel - axis * along + new_axis * (along * ratio)
                acc += (d[1] + rel) * ge.weight
                total += ge.weight
            if total > 0.0:
                pos[v.index, :3] = acc / total
        obj.data.vertices.foreach_set("co", (pos @ inverse.T)[:, :3].reshape(-1))
        obj.data.update()
        moved += 1
    return moved


FIT_RIG_ROLE = "fitrig"


def fit_rig(scene):
    """The copy of another body's armature that an item is being fitted on by hand, if any."""
    for obj in scene.objects:
        if obj.type == "ARMATURE" and obj.get(ROLE_PROP) == FIT_RIG_ROLE:
            return obj
    return None


def on_fit_rig(scene):
    """Item meshes still worn by the fitting armature rather than the body's own."""
    rig = fit_rig(scene)
    if rig is None:
        return []
    return [o for o in outfit_meshes(scene)
            if any(m.type == "ARMATURE" and m.object == rig for m in o.modifiers)]


def move_to_body_armature(context, arm):
    """Hand meshes fitted on the fitting armature over to the body's own armature.

    The shape they have right now (the fitting armature's pose and scale included) becomes their
    real shape; the weights stay, and bone names are shared, so the body's armature takes over.
    """
    scene = context.scene
    meshes = on_fit_rig(scene)
    if not meshes or arm is None:
        return 0
    if context.mode != "OBJECT":
        bpy.ops.object.mode_set(mode="OBJECT")
    rig = fit_rig(scene)
    depsgraph = context.evaluated_depsgraph_get()
    shapes = []
    for obj in meshes:
        if obj.data.shape_keys:
            raise RuntimeError("%s has shape keys; apply or remove them first." % obj.name)
        ev = obj.evaluated_get(depsgraph)
        if len(ev.data.vertices) != len(obj.data.vertices):
            raise RuntimeError("%s has a modifier that changes its vertex count; apply it first." % obj.name)
        world = ev.matrix_world
        shapes.append([world @ v.co for v in ev.data.vertices])
    for obj, shape in zip(meshes, shapes):
        if obj.data.users > 1:
            obj.data = obj.data.copy()
        for mod in [m for m in obj.modifiers if m.type == "ARMATURE" and m.object == rig]:
            obj.modifiers.remove(mod)
        obj.parent = None
        obj.matrix_world = Matrix.Identity(4)
        for v, co in zip(obj.data.vertices, shape):
            v.co = co
        obj.data.update()
        checks.bind_to_armature(obj, arm)
    rig.hide_set(True)
    return len(meshes)


def import_seed(context, glb_path, arm, rigid_head=False, head_glb=None, refit=False, own_rig=False):
    """Bring in clothing fitted to another body and hook it to this body's skeleton.

    The meshes keep their shape, materials and vertex groups; only the skeleton they came
    with is dropped. Bone names are shared between bodies, so the weights carry over and the
    user only has to reshape the mesh to the new body.
    """
    before = set(bpy.data.objects)
    try:
        bpy.ops.import_scene.gltf(filepath=glb_path, disable_bone_shape=True)
    except TypeError:
        bpy.ops.import_scene.gltf(filepath=glb_path)
    imported = [o for o in bpy.data.objects if o not in before]
    meshes = [o for o in imported if o.type == "MESH"]
    seed_arm = next((o for o in imported if o.type == "ARMATURE"), None)
    if own_rig and seed_arm is not None:
        # Fitting by hand: the item stays on a copy of the armature it was made for, which the user
        # poses and scales onto this body. It is handed to the body's armature when sent.
        rig = fit_rig(context.scene)
        if rig is None:
            rig = seed_arm
            rig[ROLE_PROP] = FIT_RIG_ROLE
            rig.name = "Fitting armature"
            rig.show_in_front = True
            for c in list(rig.users_collection):
                c.objects.unlink(rig)
            context.scene.collection.objects.link(rig)
        for obj in meshes:
            world = obj.matrix_world.copy()
            for c in list(obj.users_collection):
                c.objects.unlink(obj)
            context.scene.collection.objects.link(obj)
            obj.parent = None
            obj.matrix_world = world
            checks.bind_to_armature(obj, rig)
        for obj in imported:
            if obj.type != "MESH" and obj is not rig:
                data = obj.data if obj.type == "ARMATURE" else None
                bpy.data.objects.remove(obj, do_unlink=True)
                if data is not None and data.users == 0:
                    bpy.data.armatures.remove(data)
        return meshes
    for obj in meshes:
        world = obj.matrix_world.copy()
        obj.parent = None
        obj.matrix_world = world
        for c in list(obj.users_collection):
            c.objects.unlink(obj)
        context.scene.collection.objects.link(obj)
    if rigid_head:
        try:
            remap_to_head(meshes, next((o for o in imported if o.type == "ARMATURE"), None), head_glb)
        except Exception as exc:
            print("BG3 Mod Maker: could not place the template on this head: %s" % exc)
    if refit:
        try:
            refit_to_skeleton(meshes, next((o for o in imported if o.type == "ARMATURE"), None), arm)
        except Exception as exc:
            print("BG3 Mod Maker: could not move the item onto this skeleton: %s" % exc)
    for obj in meshes:
        if rigid_head and arm is not None and HEAD_BONE in arm.data.bones:
            # Stock hair is weighted to face-rig sockets the body skeleton does not have.
            obj.vertex_groups.clear()
            group = obj.vertex_groups.new(name=HEAD_BONE)
            group.add(range(len(obj.data.vertices)), 1.0, "REPLACE")
        if arm is not None:
            checks.bind_to_armature(obj, arm)
    for obj in imported:
        if obj.type != "MESH":
            data = obj.data if obj.type == "ARMATURE" else None
            bpy.data.objects.remove(obj, do_unlink=True)
            if data is not None and data.users == 0:
                bpy.data.armatures.remove(data)
    return meshes


def _fold_weights(obj, arm, fallback):
    """Weights on bones the body's skeleton does not have (a face rig, a physics rig) go to one bone it has."""
    bones = set(b.name for b in arm.data.bones)
    extra = [g for g in obj.vertex_groups if g.name not in bones]
    if not extra:
        return
    target = obj.vertex_groups.get(fallback) or obj.vertex_groups.new(name=fallback)
    index = {g.index for g in extra}
    for v in obj.data.vertices:
        add = sum(ge.weight for ge in v.groups if ge.group in index)
        if add > 0.0:
            target.add([v.index], add, "ADD")
    for g in extra:
        obj.vertex_groups.remove(g)


def start_from_stock(context, session):
    """Make the game's own body the model of a race: its body, head, default hair (and private part) as
    editable meshes named the way the app reads them, on the body's skeleton. Nothing needs converting."""
    scene = context.scene
    arm = find_armature(scene)
    if arm is None:
        raise RuntimeError("the body came without a skeleton")
    made = []
    for obj in body_meshes(scene):
        del obj[ROLE_PROP]
        obj.hide_viewport = False
        obj.hide_render = False
        obj.hide_select = False  # a reference body cannot be picked; this one is the model now
        obj.name = "Body"
        obj.data.name = "Body"
        made.append(obj)

    def bring(path, name, fallback, swing=None):
        if not path or not os.path.isfile(path):
            return
        imported = _import_glb(path)
        meshes = [o for o in imported if o.type == "MESH"]
        for obj in meshes:
            world = obj.matrix_world.copy()
            obj.parent = None
            obj.matrix_world = world
            for c in list(obj.users_collection):
                c.objects.unlink(obj)
            scene.collection.objects.link(obj)
            for mod in [m for m in obj.modifiers if m.type == "ARMATURE"]:
                obj.modifiers.remove(mod)
            # The game's piece is weighted to its own swinging bones: that becomes the physics groups.
            swinging = springs.capture(obj, swing) if swing else None
            _fold_weights(obj, arm, fallback)
            checks.bind_to_armature(obj, arm)
            checks.limit_and_normalize(context, obj, arm)
            if swinging:
                springs.apply_captured(obj, swinging)
            obj.name = name
            obj.data.name = obj.name
            made.append(obj)
        _remove_objects([o for o in _alive(imported) if o.type != "MESH"])

    bring(session.get("headGlb"), "Head", HEAD_BONE)
    # Hair is made for a head rig of its own; it is set on this head the way hair templates are.
    hair = session.get("startHairGlb")
    if hair and os.path.isfile(hair):
        for obj in import_seed(context, hair, arm, rigid_head=True, head_glb=session.get("headGlb")):
            obj.name = "Hair"
            obj.data.name = obj.name
            made.append(obj)
    bring(session.get("startPrivateGlb"), "PrivatePart", "Root_M", springs.rig(session))
    scene[BODY_KEY_PROP] = session.get("bodyKey")
    scene[BODY_LABEL_PROP] = session.get("bodyLabel")
    scene["bg3mm_convert_info"] = (
        "Started from the game's %s body: %s. Reshape and repaint it, then send it back; it is already on the "
        "game's skeleton, so there is nothing to convert." % (session.get("bodyLabel", ""), ", ".join(sorted({_base_name(o.name) for o in made}))))
    return made


HIDDEN_MATERIAL = "BG3_Hidden"


def _has_texture(obj):
    for slot in obj.material_slots:
        mat = slot.material
        if mat and mat.node_tree and any(n.type == "TEX_IMAGE" and n.image for n in mat.node_tree.nodes):
            return True
        if mat and mat.name.startswith(HIDDEN_MATERIAL):
            return True
    return False


def _base_name(name):
    head, _, tail = name.rpartition(".")
    return head if head and tail.isdigit() else name


def upgrade_stock_materials(context, glb_paths):
    """Give body and head references from older scenes the game's textures.

    Scenes saved before the app supplied textures have plain grey references. The textured files
    are imported once more, their materials handed to the existing meshes by name, and the
    duplicates removed again.
    """
    plain = {}
    for obj in body_meshes(context.scene):
        if not _has_texture(obj):
            plain.setdefault(_base_name(obj.name), obj)
    if not plain:
        return 0
    done = 0
    for path in glb_paths:
        if not path or not os.path.isfile(path):
            continue
        before = set(bpy.data.objects)
        try:
            bpy.ops.import_scene.gltf(filepath=path, disable_bone_shape=True)
        except TypeError:
            bpy.ops.import_scene.gltf(filepath=path)
        imported = [o for o in bpy.data.objects if o not in before]
        for src in imported:
            target = plain.get(_base_name(src.name)) if src.type == "MESH" else None
            if target is None or not src.material_slots:
                continue
            target.data.materials.clear()
            for slot in src.material_slots:
                target.data.materials.append(slot.material)
            done += 1
        for obj in imported:
            data = obj.data
            kind = obj.type
            bpy.data.objects.remove(obj, do_unlink=True)
            if data is not None and data.users == 0:
                if kind == "MESH":
                    bpy.data.meshes.remove(data)
                elif kind == "ARMATURE":
                    bpy.data.armatures.remove(data)
    return done


def tidy_references(context):
    """Hide the helper meshes the game never draws and show textures in the 3D view."""
    for obj in body_meshes(context.scene):
        if any(s.material and s.material.name.startswith(HIDDEN_MATERIAL) for s in obj.material_slots):
            obj.hide_viewport = True
            obj.hide_render = True
    for mat in bpy.data.materials:
        # Hair and lash cards are cut out by their texture's alpha.
        if mat.name.startswith("BG3_") and hasattr(mat, "blend_method") and mat.blend_method == "BLEND":
            try:
                mat.blend_method = "HASHED"
            except (AttributeError, TypeError):
                pass
    wm = context.window_manager
    for window in getattr(wm, "windows", []):
        for area in window.screen.areas:
            if area.type != "VIEW_3D":
                continue
            for space in area.spaces:
                if space.type == "VIEW_3D" and space.shading.type == "SOLID":
                    space.shading.color_type = "TEXTURE"


def load_session(context, session_path):
    """Called by the app's bootstrap script right after Blender starts."""
    scene = context.scene
    scene[SESSION_PROP] = session_path
    session = read_session(scene)
    if session is None:
        raise RuntimeError("Could not read mod maker session file: %s" % session_path)

    if prop.is_prop(session):
        # A weapon, shield or instrument model: no body, only the game item it is a copy of.
        prop.load(context, session, _import_glb)
        blend_path = session.get("blendPath")
        if blend_path and not bpy.data.filepath:
            os.makedirs(os.path.dirname(blend_path), exist_ok=True)
            bpy.ops.wm.save_as_mainfile(filepath=blend_path)
        return session

    if session.get("kind") == "body":
        # A custom race body starts from the user's own avatar; the base skeleton is chosen on convert.
        if not bpy.data.filepath and find_armature(scene) is None:
            for obj in list(scene.objects):
                if obj.type in {"CAMERA", "LIGHT"} or obj.name == "Cube":
                    bpy.data.objects.remove(obj, do_unlink=True)
            # Optional stock body to shape and pose the avatar against; it is also the default base.
            if session.get("bodyGlb") and os.path.isfile(session["bodyGlb"]):
                import_body(context, session)
                ref_head = session.get("headGlb")
                if session.get("startFromStock"):
                    try:
                        start_from_stock(context, session)
                    except Exception as exc:
                        print("BG3 Mod Maker: could not set up the game's body as the model: %s" % exc)
                elif ref_head and os.path.isfile(ref_head):
                    import_head(context, ref_head)
                try:
                    scene.bg3mm_base = session.get("bodyKey") or "AUTO"
                except TypeError:
                    pass
        try:
            tidy_references(context)
        except Exception:
            pass
        try:
            sync_wear(context, session)
        except Exception as exc:  # only something to look at; the body works without it
            print("BG3 Mod Maker: could not bring the outfit along: %s" % exc)
        blend_path = session.get("blendPath")
        if blend_path and not bpy.data.filepath:
            os.makedirs(os.path.dirname(blend_path), exist_ok=True)
            bpy.ops.wm.save_as_mainfile(filepath=blend_path)
        return session

    if find_armature(scene) is None:
        # Fresh scene: drop the default cube/light/camera so only the body is there.
        for obj in list(scene.objects):
            bpy.data.objects.remove(obj, do_unlink=True)
        import_body(context, session)

    # The head matters for helmets, hoods and collars; add it to older scenes that lack it too.
    head = session.get("headGlb")
    if head and os.path.isfile(head) and not head_meshes(scene):
        import_head(context, head)

    # Fitting another body: start from the clothing already made for a different one.
    seed = session.get("seedGlb")
    if seed and os.path.isfile(seed) and not outfit_meshes(scene):
        for path in [seed] + [p for p in (session.get("seedMore") or []) if p and os.path.isfile(p)]:
            import_seed(context, path, find_armature(scene), rigid_head=bool(session.get("seedRigidHead")),
                        head_glb=head, refit=bool(session.get("seedRefit")),
                        own_rig=bool(session.get("seedOwnRig")))

    # A set of armour: the other pieces come into the same file, each to be sent back to its own item.
    try:
        sync_set(context, session)
    except Exception as exc:
        print("BG3 Mod Maker: could not bring in the other pieces of the set: %s" % exc)

    try:
        upgrade_stock_materials(context, [session.get("bodyGlb"), head])
        tidy_references(context)
    except Exception as exc:  # textures are a nicety; never block fitting over them
        print("BG3 Mod Maker: could not set up reference textures: %s" % exc)

    blend_path = session.get("blendPath")
    if blend_path and not bpy.data.filepath:
        os.makedirs(os.path.dirname(blend_path), exist_ok=True)
        bpy.ops.wm.save_as_mainfile(filepath=blend_path)
    return session


def set_parts(session):
    """The other items fitted in this same file (a set of armour: body, gloves, boots, helmet...)."""
    return (session or {}).get("set") or []


def piece_meshes(session, meshes):
    """The meshes split by the item they belong to: [(part or None for the main item, name, meshes)]."""
    parts = set_parts(session)
    known = {p.get("itemId") for p in parts}
    groups = [(None, session.get("itemName", "Item"), [m for m in meshes if m.get(PIECE_PROP) not in known])]
    for part in parts:
        groups.append((part, part.get("name", "Piece"), [m for m in meshes if m.get(PIECE_PROP) == part.get("itemId")]))
    return groups


def _piece_collection(scene, name):
    coll = scene.collection.children.get(name)
    if coll is None:
        coll = bpy.data.collections.new(name)
        scene.collection.children.link(coll)
    return coll


def _to_collection(obj, coll):
    for c in list(obj.users_collection):
        c.objects.unlink(obj)
    coll.objects.link(obj)


def sync_set(context, session):
    """Bring in every piece of the set that is not in the scene yet, each in a collection of its own."""
    scene = context.scene
    arm = find_armature(scene)
    parts = set_parts(session)
    if not parts or arm is None:
        return 0
    have = {o.get(PIECE_PROP) for o in scene.objects if o.get(PIECE_PROP)}
    made = 0
    for part in parts:
        if part.get("itemId") in have:
            continue
        paths = [p for p in [part.get("seedGlb")] + list(part.get("seedMore") or []) if p and os.path.isfile(p)]
        if not paths:
            continue
        before = set(bpy.data.objects)
        for path in paths:
            import_seed(context, path, arm, rigid_head=bool(part.get("seedRigidHead")), head_glb=session.get("headGlb"),
                        refit=bool(part.get("seedRefit")), own_rig=bool(part.get("seedOwnRig")))
        coll = _piece_collection(scene, part.get("name") or "Piece")
        for obj in [o for o in scene.objects if o not in before and o.type == "MESH"
                    and o.get(ROLE_PROP) not in ("body", "weapon", "wear", "ref")]:
            obj[PIECE_PROP] = part["itemId"]
            _to_collection(obj, coll)
        made += 1
    return made


WEAR_ROLE = "wear"              # an outfit brought along with a race body: only to look at, never sent


def wear_meshes(scene):
    return [o for o in scene.objects if o.get(ROLE_PROP) == WEAR_ROLE]


def sync_wear(context, session):
    """Make the scene show the outfit this launch asked for (and no other): one already fitted to this
    race, worn on the body's skeleton so it moves with it. It cannot be picked and is never sent."""
    scene = context.scene
    old = wear_meshes(scene)
    wear = (session or {}).get("wear") or {}
    paths = [p for p in (wear.get("glbs") or []) if p and os.path.isfile(p)]
    if old:
        _remove_objects(old)
    arm = find_armature(scene)
    if not paths or arm is None:
        return 0
    made = 0
    for path in paths:
        imported = _import_glb(path)
        for obj in [o for o in imported if o.type == "MESH"]:
            if obj.name.lstrip("_ ").lower().startswith("physics"):
                continue  # the simple mesh the game simulates is never drawn
            world = obj.matrix_world.copy()
            obj.parent = None
            obj.matrix_world = world
            for c in list(obj.users_collection):
                c.objects.unlink(obj)
            scene.collection.objects.link(obj)
            for mod in [m for m in obj.modifiers if m.type == "ARMATURE"]:
                obj.modifiers.remove(mod)
            checks.bind_to_armature(obj, arm)
            obj[ROLE_PROP] = WEAR_ROLE
            obj.hide_select = True
            obj.hide_render = True
            obj.name = "Worn: %s" % _base_name(obj.name)
            made += 1
        _remove_objects([o for o in _alive(imported) if o.get(ROLE_PROP) != WEAR_ROLE])
    scene["bg3mm_wear"] = wear.get("name", "") if made else ""
    return made


# --------------------------------------------------------------------------- operators


class BG3MM_OT_bind(bpy.types.Operator):
    bl_idname = "bg3mm.bind_to_skeleton"
    bl_label = "Bind to Body Skeleton"
    bl_description = "Parent the selected meshes to the body armature and add an Armature modifier"
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        arm = find_armature(context.scene)
        if arm is None:
            self.report({"ERROR"}, "No base body armature in this scene")
            return {"CANCELLED"}
        targets = [o for o in context.selected_objects if o.type == "MESH" and o.get(ROLE_PROP) != "body"]
        if not targets:
            self.report({"ERROR"}, "Select your clothing mesh first")
            return {"CANCELLED"}
        for obj in targets:
            checks.bind_to_armature(obj, arm)
        self.report({"INFO"}, "Bound %d mesh(es) to %s" % (len(targets), arm.name))
        return {"FINISHED"}


class BG3MM_OT_transfer_weights(bpy.types.Operator):
    bl_idname = "bg3mm.transfer_weights"
    bl_label = "Transfer Weights From Body"
    bl_description = (
        "Copy skin weights from the nearest body surface onto the selected meshes. "
        "A good first pass for tight clothing; loose cloth needs manual touch-up"
    )
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        scene = context.scene
        arm = find_armature(scene)
        bodies = skin_meshes(scene)
        if arm is None or not bodies:
            self.report({"ERROR"}, "No base body in this scene")
            return {"CANCELLED"}
        targets = [o for o in context.selected_objects if o.type == "MESH" and o.get(ROLE_PROP) != "body"]
        if not targets:
            self.report({"ERROR"}, "Select your clothing mesh first")
            return {"CANCELLED"}
        # The body with the most vertices is the main skin surface.
        source = max(bodies, key=lambda o: len(o.data.vertices))
        for obj in targets:
            checks.transfer_weights(context, source, obj)
            checks.bind_to_armature(obj, arm)
            checks.limit_and_normalize(context, obj)
        self.report({"INFO"}, "Transferred weights from %s" % source.name)
        return {"FINISHED"}


class BG3MM_OT_head_weights(bpy.types.Operator):
    bl_idname = "bg3mm.head_weights"
    bl_label = "Weight Everything to Head"
    bl_description = (
        "Bind the selected meshes rigidly to the head bone, the way helmets, hats and circlets move. "
        "Replaces any existing weights on them"
    )
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        arm = find_armature(context.scene)
        if arm is None or HEAD_BONE not in arm.data.bones:
            self.report({"ERROR"}, "The body skeleton has no %s bone" % HEAD_BONE)
            return {"CANCELLED"}
        targets = [o for o in context.selected_objects if o.type == "MESH" and o.get(ROLE_PROP) != "body"]
        if not targets:
            self.report({"ERROR"}, "Select your helmet mesh first")
            return {"CANCELLED"}
        for obj in targets:
            obj.vertex_groups.clear()
            group = obj.vertex_groups.new(name=HEAD_BONE)
            group.add(range(len(obj.data.vertices)), 1.0, "REPLACE")
            checks.bind_to_armature(obj, arm)
        self.report({"INFO"}, "Weighted %d mesh(es) to %s" % (len(targets), HEAD_BONE))
        return {"FINISHED"}


# --------------------------------------------------------------------------- avatar -> race body

BODY_KEY_PROP = "bg3mm_body_key"
BODY_LABEL_PROP = "bg3mm_body_label"
_base_items = []  # keeps the enum strings alive for Blender


def _base_enum(self, context):
    global _base_items
    session = read_session(context.scene) or {}
    items = [("AUTO", "Auto (closest height)", "Pick the base body whose height is closest to the avatar")]
    for b in session.get("bases", []):
        items.append((b["key"], "%s  (%.2f m)" % (b["label"], float(b["headHeight"])), "Use the %s skeleton and animations" % b["label"]))
    _base_items = items
    return items


def _avatar_armature(context):
    cands = avatar.avatar_armatures(context.scene, ROLE_PROP)
    active = context.active_object
    if active is not None and active in cands:
        return active
    if active is not None and active.type == "MESH" and active.parent in cands:
        return active.parent
    return cands[0] if len(cands) == 1 else None


class BG3MM_OT_import_avatar(bpy.types.Operator, ImportHelper):
    bl_idname = "bg3mm.import_avatar"
    bl_label = "Import Avatar"
    bl_description = "Import a humanoid model (FBX from Unity, VRM or glTF) to turn into a BG3 body"
    bl_options = {"REGISTER", "UNDO"}

    filter_glob: StringProperty(default="*.fbx;*.obj;*.glb;*.gltf;*.vrm", options={"HIDDEN"})

    def execute(self, context):
        path = self.filepath
        ext = os.path.splitext(path)[1].lower()
        before = set(bpy.data.objects)
        try:
            if ext == ".fbx":
                bpy.ops.import_scene.fbx(filepath=path)
            elif ext == ".obj":
                bpy.ops.wm.obj_import(filepath=path)
            elif ext in {".glb", ".gltf"}:
                bpy.ops.import_scene.gltf(filepath=path)
            elif ext == ".vrm":
                # A VRM file is a binary glTF with extra data; the stock importer reads the model.
                import shutil
                import tempfile
                tmp = os.path.join(tempfile.mkdtemp(prefix="bg3mm_"), os.path.splitext(os.path.basename(path))[0] + ".glb")
                shutil.copyfile(path, tmp)
                bpy.ops.import_scene.gltf(filepath=tmp)
            else:
                self.report({"ERROR"}, "Unsupported file type: %s" % ext)
                return {"CANCELLED"}
        except Exception as exc:
            self.report({"ERROR"}, "Import failed: %s" % exc)
            return {"CANCELLED"}
        imported = [o for o in bpy.data.objects if o not in before]
        for o in imported:
            o[avatar.AVATAR_PROP] = True
        arms = [o for o in imported if o.type == "ARMATURE"]
        placed = ""
        reference = find_armature(context.scene)
        if reference is not None and arms:
            # A base body is loaded to model against. BG3 bodies are stored mirrored front to back, so
            # bring the avatar into the same space and to the same height, right on top of it.
            try:
                context.view_layer.update()
                mapping = avatar.map_bones(arms[0])
                head_z, low = avatar.measure(arms[0], mapping)
                ref_head = reference.data.bones.get(HEAD_BONE)
                fix = avatar.facing_fix(arms[0], mapping)
                if ref_head is not None and head_z - low > 1e-4 and any(o.type == "MESH" for o in imported):
                    from mathutils import Matrix
                    target = (reference.matrix_world @ ref_head.head_local).z * avatar.TOP_OVER_HEAD_JOINT
                    low, top = avatar.extent([o for o in imported if o.type == "MESH"])
                    fit = Matrix.Scale(target / (top - low), 4) @ Matrix.Translation((0.0, 0.0, -low)) @ fix
                    for o in [o for o in imported if o.parent is None or o.parent not in imported]:
                        o.matrix_world = fit @ o.matrix_world
                    placed = " Placed over the base body at its height."
            except RuntimeError as exc:
                placed = " Could not line it up with the base body: %s" % exc
        if not arms:
            self.report(
                {"INFO"},
                "Imported %d object(s) without a skeleton. Convert will size the model to the closest base body "
                "and copy that body's weights onto it." % len(imported))
        else:
            context.view_layer.objects.active = arms[0]
            self.report({"INFO"}, "Imported %d object(s).%s Now press Convert to BG3 Body." % (len(imported), placed))
            # Which bones are the eyes, and which mark parts that should sway: asked straight away, while
            # the avatar still has its own bones (Convert folds them into the BG3 skeleton).
            scene = context.scene
            scene.bg3mm_eyes_chosen = False
            scene.bg3mm_phys_groups.clear()
            if not bpy.app.background:
                try:
                    bpy.ops.bg3mm.avatar_setup("INVOKE_DEFAULT")
                except RuntimeError as exc:
                    print("BG3 Mod Maker: the eyes and physics dialog could not open: %s" % exc)
        return {"FINISHED"}


def _alive(objects):
    """Those of the objects that still exist (a conversion removes some of what was imported)."""
    kept = []
    for obj in objects:
        try:
            obj.name
        except ReferenceError:
            continue
        kept.append(obj)
    return kept


def _import_model(path):
    """Import a model file of any kind the add-on reads; returns the new objects."""
    ext = os.path.splitext(path)[1].lower()
    before = set(bpy.data.objects)
    if ext == ".fbx":
        bpy.ops.import_scene.fbx(filepath=path)
    elif ext == ".obj":
        bpy.ops.wm.obj_import(filepath=path)
    elif ext in {".glb", ".gltf"}:
        bpy.ops.import_scene.gltf(filepath=path)
    elif ext == ".vrm":
        import shutil
        import tempfile
        tmp = os.path.join(tempfile.mkdtemp(prefix="bg3mm_"), os.path.splitext(os.path.basename(path))[0] + ".glb")
        shutil.copyfile(path, tmp)
        bpy.ops.import_scene.gltf(filepath=tmp)
    else:
        raise RuntimeError("Unsupported file type: %s" % ext)
    return [o for o in bpy.data.objects if o not in before]


class BG3MM_OT_import_outfit(bpy.types.Operator, ImportHelper):
    bl_idname = "bg3mm.import_outfit"
    bl_label = "Import Avatar Outfit"
    bl_description = ("Import clothing made for the avatar this body was converted from (same skeleton), and put it "
                      "on this body: resized, arms brought into the rest pose, weights moved to the game's bones")
    bl_options = {"REGISTER", "UNDO"}

    filter_glob: StringProperty(default="*.fbx;*.glb;*.gltf;*.vrm", options={"HIDDEN"})

    def execute(self, context):
        scene = context.scene
        body_arm = find_armature(scene)
        if body_arm is None:
            self.report({"ERROR"}, "There is no body in this scene to put the outfit on")
            return {"CANCELLED"}
        if scene.get("bg3mm_anim_playing"):
            stop_animation(context)
            scene["bg3mm_anim_playing"] = ""
        if context.mode != "OBJECT":
            bpy.ops.object.mode_set(mode="OBJECT")
        try:
            imported = _import_model(self.filepath)
        except Exception as exc:
            self.report({"ERROR"}, "Import failed: %s" % exc)
            return {"CANCELLED"}
        arms = [o for o in imported if o.type == "ARMATURE"]
        if not arms:
            _remove_objects(_alive(imported))
            self.report({"ERROR"}, "The file has no skeleton. An avatar outfit has to come with the avatar's armature")
            return {"CANCELLED"}
        for o in imported:
            o[avatar.AVATAR_PROP] = True
        arm = max(arms, key=lambda o: len(o.data.bones))
        # The avatar's own body, head and hair usually come along in such a file: this scene has them already.
        own = [o.name for o in body_meshes(scene)] + ["body", "head", "hair"]
        try:
            context.view_layer.update()
            meshes, notes, left_out, growth = avatar.convert_outfit(context, arm, body_arm, skip_names=own)
        except RuntimeError as exc:
            _remove_objects(_alive(imported))
            self.report({"ERROR"}, str(exc))
            return {"CANCELLED"}
        _remove_objects([o for o in _alive(imported) if o.type != "MESH"])
        for obj in meshes:
            checks.bind_to_armature(obj, body_arm)
            checks.limit_and_normalize(context, obj, body_arm)
        summary = "%d mesh(es) put on the body (size x%.2f)" % (len(meshes), growth)
        if left_out:
            summary += "; left out the avatar's own %s" % ", ".join(sorted(left_out))
        if notes:
            summary += ". " + "; ".join(notes)
        scene["bg3mm_outfit_info"] = summary
        try:
            bpy.ops.bg3mm.run_checks()
        except RuntimeError:
            pass
        self.report({"INFO"}, summary)
        return {"FINISHED"}


class BG3MM_OT_convert_avatar(bpy.types.Operator):
    bl_idname = "bg3mm.convert_avatar"
    bl_label = "Convert to BG3 Body"
    bl_description = (
        "Match the avatar's bones to the BG3 skeleton, re-pose the mesh onto the base body that is "
        "closest in height, and move the weights across. Bones BG3 has no match for are merged into their parent"
    )
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        scene = context.scene
        session = read_session(scene)
        if session is None or not session.get("bases"):
            self.report({"ERROR"}, "Launch Blender from a custom race in BG3 Mod Maker first.")
            return {"CANCELLED"}
        arm = _avatar_armature(context)
        if arm is None:
            # A model without a skeleton (an OBJ file): fit it to a base body and borrow that body's weights.
            loose = avatar.unrigged_meshes(scene, ROLE_PROP)
            if not loose:
                self.report({"ERROR"}, "Import an avatar first (or select its armature).")
                return {"CANCELLED"}
            return self._convert_unrigged(context, session, loose)
        cleanup = avatar.clean(avatar.avatar_meshes(scene, arm))
        try:
            mapping = avatar.map_bones(arm)
            head_z, low = avatar.measure(arm, mapping)
        except RuntimeError as exc:
            self.report({"ERROR"}, str(exc))
            return {"CANCELLED"}
        # Size by overall height (soles to the top of the head), expressed as the head-joint height
        # a normally proportioned body of that height has. A big-headed model then ends up as tall
        # as the base body, rather than having its neck at the base body's neck.
        low, top = avatar.extent(avatar.avatar_meshes(scene, arm))
        height = (top - low) / avatar.TOP_OVER_HEAD_JOINT
        if height <= 1e-4:
            self.report({"ERROR"}, "The avatar has no height. Check its scale.")
            return {"CANCELLED"}

        choice = scene.bg3mm_base
        bases = session["bases"]
        base = next((b for b in bases if b["key"] == choice), None)
        how = "picked by you"
        if base is None and avatar.plausible_height(height):
            base, how = avatar.pick_base(bases, height), "closest in height (avatar %.2f m)" % height
        elif base is None:
            # A model this small or large is in other units; go by its build instead of its size.
            base = avatar.pick_base_by_shape(bases, arm, mapping, height)
            how = "closest build; the avatar measures %.2f m, so its size was not used" % height
        try:
            url = "%s?token=%s&key=%s" % (session["baseUrl"], session["token"], base["key"])
            with urllib.request.urlopen(url, timeout=600) as resp:
                files = json.loads(resp.read().decode("utf-8"))
        except (urllib.error.URLError, OSError, ValueError) as exc:
            self.report({"ERROR"}, "Could not get the base body from BG3 Mod Maker (is the app open?): %s" % exc)
            return {"CANCELLED"}

        # A base from an earlier conversion is replaced.
        for obj in [o for o in scene.objects if o.get(ROLE_PROP) in {"body", "armature"}]:
            bpy.data.objects.remove(obj, do_unlink=True)
        import_body(context, {"bodyGlb": files["bodyGlb"]})
        base_arm = find_armature(scene)
        for ref in body_meshes(scene):
            ref.hide_viewport = True
            ref.hide_render = True

        scale = float(base["headHeight"]) / height
        try:
            keep = bool(scene.bg3mm_keep_proportions)
            eyes = avatar.find_eyes(arm, mapping) if keep else {}
            if eyes and any(avatar.is_head(o.name) for o in avatar.avatar_meshes(scene, arm)) and avatar.add_eye_bones(context, base_arm):
                mapping.update(eyes)
            else:
                eyes = {}
            # Hair bones hand their weights to the bones of a stock hair physics rig.
            hair_plan = {}
            if keep and session.get("hairRig"):
                try:
                    hair_plan = avatar.plan_hair_rig(context, arm, mapping, session["hairRig"], avatar.facing_fix(arm, mapping))
                except Exception as exc:
                    print("BG3 Mod Maker: hair physics rig skipped: %s" % exc)
                if hair_plan and avatar.add_head_bones(context, base_arm, sorted(set(hair_plan.values()))):
                    mapping.update(hair_plan)
                else:
                    hair_plan = {}
            if hair_plan:
                scene["bg3mm_hair_rig"] = session["hairRig"]["visualId"]
            elif "bg3mm_hair_rig" in scene:
                del scene["bg3mm_hair_rig"]
            # Parts chosen to sway are marked now, while the avatar's own bones still say which they are.
            phys_counts = physgroups.capture(scene, arm, avatar.avatar_meshes(scene, arm))
            meshes, notes, joints = avatar.convert(
                context, arm, base_arm, mapping, scale, avatar.facing_fix(arm, mapping), keep_proportions=keep)
            if joints:
                avatar.move_skeleton(context, base_arm, joints)
                scene["bg3mm_joints"] = json.dumps({k: [v.x, v.y, v.z] for k, v in joints.items()})
            elif "bg3mm_joints" in scene:
                del scene["bg3mm_joints"]
        except RuntimeError as exc:
            self.report({"ERROR"}, str(exc))
            return {"CANCELLED"}
        for obj in meshes:
            checks.bind_to_armature(obj, base_arm)
        phys_made = []
        if phys_counts:
            try:
                phys_made = physgroups.build(context, meshes, checks.bind_to_armature, scene.bg3mm_physics_detail)
            except Exception as exc:
                print("BG3 Mod Maker: physics from bones failed: %s" % exc)

        scene[BODY_KEY_PROP] = base["key"]
        scene[BODY_LABEL_PROP] = base["label"]
        targets = set(mapping.values())
        main = ["Root_M", "Spine1_M", "Spine2_M", "Chest_M", "Neck_M", "Head_M"] + [
            "%s_%s" % (n, s) for s in "LR" for n in ("Scapula", "Shoulder", "Elbow", "Wrist", "Hip", "Knee", "Ankle", "Toes")]
        missing = [m for m in main if m not in targets]
        fingers = sum(1 for t in targets if "Finger" in t)
        summary = "%s base (%s), avatar scaled x%.2f, %d bones matched (%d finger joints)" % (
            base["label"], how, scale, len(mapping), fingers)
        if missing:
            summary += "; no match for: " + ", ".join(missing)
        summary += (". Proportions kept: the race gets its own skeleton" if joints
                    else ". Stretched onto the stock skeleton")
        if hair_plan:
            summary += ". Hair physics: %d hair bones moved onto %d bones of the stock rig %s" % (
                len(hair_plan), len(set(hair_plan.values())), session["hairRig"].get("name", ""))
        if eyes:
            summary += ". Eyes: %s moved onto the face rig's eye bones" % ", ".join(sorted(eyes))
        if phys_counts:
            summary += ". Swaying parts: %s; physics meshes made: %s" % (
                ", ".join("%s (%d vertices)" % (b, n) for b, n in sorted(phys_counts.items())),
                ", ".join(o.name for o in phys_made) or "none")
        summary += ". " + avatar.describe_parts(meshes)
        scene["bg3mm_convert_info"] = summary
        if notes or cleanup:
            scene["bg3mm_convert_info"] = summary + " " + "; ".join(cleanup + notes)
        bpy.ops.bg3mm.run_checks()
        self.report({"INFO"}, summary)
        return {"FINISHED"}


def _fetch_base(session, key):
    url = "%s?token=%s&key=%s" % (session["baseUrl"], session["token"], key)
    with urllib.request.urlopen(url, timeout=600) as resp:
        return json.loads(resp.read().decode("utf-8"))


def _convert_unrigged(self, context, session, meshes):
    scene = context.scene
    bases = session["bases"]
    avatar.clean(meshes)
    low, top = avatar.extent(meshes)
    height = top - low
    if height <= 1e-4:
        self.report({"ERROR"}, "The model has no height. Check its scale.")
        return {"CANCELLED"}
    # Without a skeleton the top of the head is all there is to go by; the head joint sits a little lower.
    choice = scene.bg3mm_base
    base = next((b for b in bases if b["key"] == choice), None) or avatar.pick_base(bases, height / avatar.TOP_OVER_HEAD_JOINT)
    try:
        files = _fetch_base(session, base["key"])
    except (urllib.error.URLError, OSError, ValueError) as exc:
        self.report({"ERROR"}, "Could not get the base body from BG3 Mod Maker (is the app open?): %s" % exc)
        return {"CANCELLED"}
    for obj in [o for o in scene.objects if o.get(ROLE_PROP) in {"body", "armature"}]:
        bpy.data.objects.remove(obj, do_unlink=True)
    import_body(context, {"bodyGlb": files["bodyGlb"]})
    base_arm = find_armature(scene)
    refs = [o for o in body_meshes(scene)]
    source = max(refs, key=lambda o: len(o.data.vertices)) if refs else None

    scale = float(base["headHeight"]) * avatar.TOP_OVER_HEAD_JOINT / height
    avatar.fit_unrigged(meshes, scale, low)
    for obj in meshes:
        if source is not None:
            checks.transfer_weights(context, source, obj)
        checks.bind_to_armature(obj, base_arm)
        checks.limit_and_normalize(context, obj, base_arm)
        obj[avatar.AVATAR_PROP] = True
    for ref in refs:
        ref.hide_viewport = True
        ref.hide_render = True

    scene[BODY_KEY_PROP] = base["key"]
    scene[BODY_LABEL_PROP] = base["label"]
    summary = (
        "%s base, model scaled x%.2f. It had no skeleton, so weights were copied from the base body: "
        "this only works well when the model stands in the same A-pose. Use Show Base Body to compare, "
        "reshape the model to match, then press Transfer Weights From Body again. %s"
        % (base["label"], scale, avatar.describe_parts(meshes)))
    scene["bg3mm_convert_info"] = summary
    bpy.ops.bg3mm.run_checks()
    self.report({"INFO"}, summary)
    return {"FINISHED"}


BG3MM_OT_convert_avatar._convert_unrigged = _convert_unrigged


class BG3MM_OT_toggle_base(bpy.types.Operator):
    bl_idname = "bg3mm.toggle_base"
    bl_label = "Show Base Body"
    bl_description = "Show or hide the stock body the skeleton belongs to, to compare proportions"

    def execute(self, context):
        refs = body_meshes(context.scene)
        show = any(o.hide_viewport for o in refs)
        for o in refs:
            if not any(s.material and s.material.name.startswith(HIDDEN_MATERIAL) for s in o.material_slots):
                o.hide_viewport = not show
        return {"FINISHED"}


def _wear_amounts_changed(scene, _context):
    wear.update_amounts(outfit_meshes(scene), scene.bg3mm_blood, scene.bg3mm_dirt)


class BG3MM_OT_toggle_wear(bpy.types.Operator):
    bl_idname = "bg3mm.toggle_wear"
    bl_label = "Blood & Dirt Preview"
    bl_description = (
        "Show how the item looks on a bloodied, dirty character: the game layers blood and dirt over "
        "clothing from a shared splatter texture. Preview only; it is removed again before sending"
    )
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        scene = context.scene
        meshes = outfit_meshes(scene)
        if not meshes:
            self.report({"ERROR"}, "There is no clothing mesh to preview on")
            return {"CANCELLED"}
        if wear.is_active(meshes):
            wear.remove(meshes)
            self.report({"INFO"}, "Blood & dirt preview off")
            return {"FINISHED"}
        session = read_session(scene) or {}
        try:
            count = wear.apply(meshes, session.get("splatterPng"), scene.bg3mm_blood, scene.bg3mm_dirt)
        except RuntimeError as exc:
            self.report({"ERROR"}, str(exc))
            return {"CANCELLED"}
        if count == 0:
            self.report({"WARNING"}, "No material with a Principled BSDF to preview on")
            return {"CANCELLED"}
        # The overlay only shows in the shaded viewport modes.
        for area in context.screen.areas if context.screen else []:
            if area.type == "VIEW_3D":
                for space in area.spaces:
                    if space.type == "VIEW_3D" and space.shading.type in {"SOLID", "WIREFRAME"}:
                        space.shading.type = "MATERIAL"
        self.report({"INFO"}, "Blood & dirt preview on (Material Preview shading)")
        return {"FINISHED"}


_SIDE = re.compile(r"(?<=[_.\- ])([LlRr])(?=$|[_.\- ])")
_SWAP = {"L": "R", "R": "L", "l": "r", "r": "l"}


def flip_side(name):
    """Shoulder_L -> Shoulder_R, eye_l -> eye_r, Knee_R_Twist -> Knee_L_Twist; centre names unchanged."""
    return _SIDE.sub(lambda m: _SWAP[m.group(1)], name)


def mirror_weights(obj, to_positive, tolerance=1e-4):
    """Give every vertex on one side the weights of its mirror vertex, on the opposite side's groups.

    Returns (vertices given mirrored weights, vertices with no mirror partner).
    """
    from mathutils import kdtree
    mesh = obj.data
    sign = 1.0 if to_positive else -1.0
    names = [g.name for g in obj.vertex_groups]
    index = {n: i for i, n in enumerate(names)}
    # A group for the other side may not exist yet (the item only covered one side).
    for n in list(names):
        other = flip_side(n)
        if other not in index:
            index[other] = len(names)
            names.append(other)
            obj.vertex_groups.new(name=other)
    flipped = [index[flip_side(n)] for n in names]

    source = [v for v in mesh.vertices if v.co.x * sign <= tolerance]
    tree = kdtree.KDTree(len(source))
    for i, v in enumerate(source):
        tree.insert(v.co, i)
    tree.balance()

    new = {}
    missing = 0
    for v in mesh.vertices:
        if abs(v.co.x) <= tolerance:
            # On the centre line: the same weight on both sides.
            own = {g.group: g.weight for g in v.groups}
            merged = {}
            for gi, w in own.items():
                merged[gi] = merged.get(gi, 0.0) + w * 0.5
                merged[flipped[gi]] = merged.get(flipped[gi], 0.0) + w * 0.5
            new[v.index] = merged
        elif v.co.x * sign > tolerance:
            _, i, dist = tree.find((-v.co.x, v.co.y, v.co.z))
            if i is None or dist > max(tolerance * 10, 1e-3):
                missing += 1
                continue
            new[v.index] = {flipped[g.group]: g.weight for g in source[i].groups}
    groups = list(obj.vertex_groups)
    for vi, weights in new.items():
        for g in [g.group for g in mesh.vertices[vi].groups]:
            if g not in weights:
                groups[g].remove([vi])
        for gi, w in weights.items():
            groups[gi].add([vi], w, "REPLACE")
    mesh.update()
    return len(new), missing


class BG3MM_OT_symmetrize(bpy.types.Operator):
    bl_idname = "bg3mm.symmetrize"
    bl_label = "Symmetrize (Keep Weights)"
    bl_description = ("Mirror one half of the selected meshes onto the other, and move the mirrored half's "
                      "weights onto the other side's bones (_L <-> _R), which Blender's own Symmetrize does not do")
    bl_options = {"REGISTER", "UNDO"}

    direction: EnumProperty(
        name="Direction",
        items=[("NEGATIVE_X", "-X to +X", "Copy the -X half onto +X"),
               ("POSITIVE_X", "+X to -X", "Copy the +X half onto -X")],
        default="NEGATIVE_X")
    weights_only: BoolProperty(
        name="Weights only",
        description="Leave the shape alone and only mirror the weights (for a mesh that is already symmetrical)",
        default=False)

    def execute(self, context):
        meshes = [o for o in context.selected_objects if o.type == "MESH" and o.get(ROLE_PROP) != "body"]
        if context.active_object and context.active_object.type == "MESH" and context.active_object not in meshes \
                and context.active_object.get(ROLE_PROP) != "body":
            meshes.append(context.active_object)
        if not meshes:
            self.report({"ERROR"}, "Select the mesh to symmetrize")
            return {"CANCELLED"}
        if context.mode != "OBJECT":
            bpy.ops.object.mode_set(mode="OBJECT")
        done, missing = 0, 0
        for obj in meshes:
            if not self.weights_only:
                for o in context.view_layer.objects:
                    o.select_set(False)
                obj.select_set(True)
                context.view_layer.objects.active = obj
                bpy.ops.object.mode_set(mode="EDIT")
                bpy.ops.mesh.reveal()
                bpy.ops.mesh.select_all(action="SELECT")
                bpy.ops.mesh.symmetrize(direction=self.direction)
                bpy.ops.object.mode_set(mode="OBJECT")
            d, m = mirror_weights(obj, to_positive=self.direction == "NEGATIVE_X")
            done += d
            missing += m
        for o in meshes:
            o.select_set(True)
        if missing:
            self.report({"WARNING"}, "Weights mirrored on %d vertices; %d had no mirror partner and kept theirs" % (done, missing))
        else:
            self.report({"INFO"}, "Symmetrized %d mesh(es); weights mirrored on %d vertices" % (len(meshes), done))
        return {"FINISHED"}


def _weights_of(obj):
    names = [g.name for g in obj.vertex_groups]
    return [{names[g.group]: g.weight for g in v.groups if g.weight > 0.0 and not names[g.group].lower().endswith("_hidden")}
            for v in obj.data.vertices]


def ramp_forearm_twist(obj, arm):
    """Share a turn of the hand smoothly along the forearm.

    The game turns the wrist up to half a turn against the forearm in weapon stances, and its rig
    takes half of that with a twist bone in the forearm. For the skin to follow without a crease,
    how much of the turn a vertex takes has to grow steadily from the elbow to the base of the hand:
    none near the elbow, half (all on the twist bone) just before the wrist, all of it (the wrist
    bone) a little way into the hand. The forearm's share of each vertex's weight is redistributed
    that way; whatever else the vertex is weighted to is left alone.
    """
    changed = 0
    for side in ("L", "R"):
        names = ("Elbow_" + side, "Elbow_Twist_" + side, "Wrist_" + side)
        if any(arm.data.bones.get(n) is None for n in names):
            continue
        elbow = arm.matrix_world @ arm.data.bones[names[0]].head_local
        wrist = arm.matrix_world @ arm.data.bones[names[2]].head_local
        axis = wrist - elbow
        if axis.length_squared < 1e-8:
            continue
        groups = []
        for n in names:
            groups.append(obj.vertex_groups.get(n) or obj.vertex_groups.new(name=n))
        index = [g.index for g in groups]
        all_names = [g.name for g in obj.vertex_groups]
        for v in obj.data.vertices:
            weights = {g.group: g.weight for g in v.groups}
            share = sum(weights.get(i, 0.0) for i in index)
            if share < 0.5:
                continue
            if any("Finger" in all_names[i] or "Thumb" in all_names[i] for i, w in weights.items() if w > 0.0):
                continue
            t = ((obj.matrix_world @ v.co) - elbow).dot(axis) / axis.length_squared
            if t <= 0.2 or t > 1.25:
                continue
            if t < 0.85:
                turn = 0.5 * (t - 0.2) / 0.65
            else:
                turn = min(1.0, 0.5 + 0.5 * (t - 0.85) / 0.25)
            if turn <= 0.5:
                parts = (1.0 - 2.0 * turn, 2.0 * turn, 0.0)
            else:
                parts = (0.0, 2.0 - 2.0 * turn, 2.0 * turn - 1.0)
            for group, part in zip(groups, parts):
                if part * share > 1e-4:
                    group.add([v.index], part * share, "REPLACE")
                elif group.index in weights:
                    group.remove([v.index])
            changed += 1
    return changed


def use_base_weights(context, targets, arm, stock_glb, seam_width=0.03):
    """Give an avatar body the stock base body's skin weights.

    An avatar is weighted to the main bones only. The game's bodies also use helper bones that spread
    a twist along the limb (Elbow_Twist, Shoulder_Twist_01/02, Hip_Twist_01/02) and a few more; without
    them a turned wrist pinches like a sweet wrapper. Each body is carried bone by bone onto the stock
    skeleton, takes the weights of the nearest stock surface there, and gets them back in place.
    Fingers keep the avatar's own weights (hands differ too much to match by position), and so does a
    strip next to the head and other meshes, so the seams still move together.
    """
    from mathutils import kdtree
    imported = _import_glb(stock_glb)
    done = 0
    try:
        stock_arm = next((o for o in imported if o.type == "ARMATURE"), None)
        stock_meshes = [o for o in imported if o.type == "MESH"]
        if stock_arm is None or not stock_meshes:
            raise RuntimeError("The base body could not be loaded.")
        stock_body = max(stock_meshes, key=lambda o: len(o.data.vertices))
        others = [o for o in outfit_meshes(context.scene) if o not in targets]
        for obj in targets:
            original = _weights_of(obj)
            # Where this mesh meets the avatar's other meshes (the neck under the head).
            seam = []
            if others:
                near = kdtree.KDTree(sum(len(o.data.vertices) for o in others))
                n = 0
                for o in others:
                    for v in o.data.vertices:
                        near.insert(o.matrix_world @ v.co, n)
                        n += 1
                near.balance()
                seam = [obj.matrix_world @ v.co for v in obj.data.vertices
                        if near.find(obj.matrix_world @ v.co)[2] < 1e-4]
            seam_tree = None
            if seam:
                seam_tree = kdtree.KDTree(len(seam))
                for i, co in enumerate(seam):
                    seam_tree.insert(co, i)
                seam_tree.balance()

            copy = obj.copy()
            copy.data = obj.data.copy()
            context.scene.collection.objects.link(copy)
            world = obj.matrix_world.copy()
            copy.parent = None
            copy.matrix_world = world
            for mod in list(copy.modifiers):
                copy.modifiers.remove(mod)
            try:
                refit_to_skeleton([copy], arm, stock_arm)
                copy.vertex_groups.clear()
                checks.transfer_weights(context, stock_body, copy)
                stock = _weights_of(copy)
            finally:
                _remove_objects([copy])

            groups = {g.name: g for g in obj.vertex_groups}
            for v in obj.data.vertices:
                mine, theirs = original[v.index], stock[v.index]
                if not theirs:
                    continue
                if any("Finger" in n or "Thumb" in n for n in mine):
                    continue
                keep = 0.0
                if mine.get(HEAD_BONE, 0.0) > 0.0:
                    keep = 1.0
                elif seam_tree is not None:
                    keep = max(0.0, 1.0 - seam_tree.find(obj.matrix_world @ v.co)[2] / seam_width)
                if keep >= 1.0:
                    continue
                final = {}
                for name, w in theirs.items():
                    final[name] = final.get(name, 0.0) + w * (1.0 - keep)
                for name, w in mine.items():
                    final[name] = final.get(name, 0.0) + w * keep
                for name in mine:
                    if name not in final:
                        groups[name].remove([v.index])
                for name, w in final.items():
                    group = groups.get(name)
                    if group is None:
                        group = groups[name] = obj.vertex_groups.new(name=name)
                    group.add([v.index], w, "REPLACE")
            checks.bind_to_armature(obj, arm)
            checks.limit_and_normalize(context, obj, arm)
            done += 1
    finally:
        _remove_objects(_alive(imported))
    return done


class BG3MM_OT_base_weights(bpy.types.Operator):
    bl_idname = "bg3mm.base_weights"
    bl_label = "Use Base Body's Weights"
    bl_description = ("Weight the body like the game's own body, including the twist bones in the forearm, upper arm "
                      "and thigh that stop a turned wrist from pinching. Fingers, the head and the hair keep their weights")
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        scene = context.scene
        session = read_session(scene)
        arm = find_armature(scene)
        key = scene.get(BODY_KEY_PROP)
        if session is None or arm is None or not key:
            self.report({"ERROR"}, "Convert the avatar to a BG3 body first")
            return {"CANCELLED"}
        skin = [o for o in outfit_meshes(scene) if not avatar.is_hair(o.name) and not avatar.is_head(o.name)]
        targets = [o for o in context.selected_objects if o in skin] or skin
        if not targets:
            self.report({"ERROR"}, "No body mesh found (the head and hair are left alone)")
            return {"CANCELLED"}
        if scene.get("bg3mm_anim_playing"):
            stop_animation(context)
            scene["bg3mm_anim_playing"] = ""
        if context.mode != "OBJECT":
            bpy.ops.object.mode_set(mode="OBJECT")
        try:
            stock_glb = _fetch_base(session, key)["bodyGlb"]
            count = use_base_weights(context, targets, arm, stock_glb)
        except (urllib.error.URLError, OSError, ValueError) as exc:
            self.report({"ERROR"}, "Could not reach BG3 Mod Maker (is the app still open?): %s" % exc)
            return {"CANCELLED"}
        except RuntimeError as exc:
            self.report({"ERROR"}, str(exc))
            return {"CANCELLED"}
        self.report({"INFO"}, "%d mesh(es) now use the base body's weights" % count)
        return {"FINISHED"}


# --------------------------------------------------------------------------- outlines

OUTLINE_SUFFIX = "_Outline"
OUTLINE_MATERIAL = "BG3 Outline"


def _outline_material():
    mat = bpy.data.materials.get(OUTLINE_MATERIAL)
    if mat is None:
        mat = bpy.data.materials.new(OUTLINE_MATERIAL)
        mat.use_nodes = True
        shader = next((n for n in mat.node_tree.nodes if n.type == "BSDF_PRINCIPLED"), None)
        if shader is not None:
            shader.inputs["Base Color"].default_value = (0.01, 0.01, 0.01, 1.0)
            shader.inputs["Roughness"].default_value = 1.0
        mat.diffuse_color = (0.01, 0.01, 0.01, 1.0)
    mat.use_backface_culling = True
    return mat


def add_outline(context, obj, thickness):
    """An ink outline the way games without an outline shader do it: a copy of the mesh, a little
    bigger, turned inside out and black. Only its far side is drawn, so it shows as a line around
    the silhouette. Returns the outline object."""
    name = obj.name + OUTLINE_SUFFIX
    old = bpy.data.objects.get(name)
    if old is not None:
        _remove_objects([old])
    shell = obj.copy()
    shell.data = obj.data.copy()
    shell.name = name
    shell.data.name = name
    for collection in obj.users_collection:
        collection.objects.link(shell)
    me = shell.data
    # Vertices that share a place (split for UVs or hard edges) move together, or the shell would tear.
    places = {}
    for v in me.vertices:
        key = (round(v.co.x, 5), round(v.co.y, 5), round(v.co.z, 5))
        entry = places.setdefault(key, [Vector((0.0, 0.0, 0.0)), []])
        entry[0] += v.normal
        entry[1].append(v.index)
    for normal, indices in places.values():
        if normal.length < 1e-9:
            continue
        push = normal.normalized() * thickness
        for i in indices:
            me.vertices[i].co += push
    me.flip_normals()
    attr = me.attributes.get("custom_normal")
    if attr is not None:
        me.attributes.remove(attr)
    me.materials.clear()
    me.materials.append(_outline_material())
    me.update()
    return shell


def outline_meshes(scene):
    return [o for o in outfit_meshes(scene) if o.name.endswith(OUTLINE_SUFFIX)]


class BG3MM_OT_outline_add(bpy.types.Operator):
    bl_idname = "bg3mm.outline_add"
    bl_label = "Add Outline"
    bl_description = ("Give the selected meshes (or all of them) a black ink outline: a slightly bigger, inside-out "
                      "copy that shows only around the silhouette. Press again after editing a mesh to redo it")
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        scene = context.scene
        if context.mode != "OBJECT":
            bpy.ops.object.mode_set(mode="OBJECT")
        if scene.get("bg3mm_anim_playing"):
            stop_animation(context)
            scene["bg3mm_anim_playing"] = ""
        plain = [o for o in outfit_meshes(scene) if not o.name.endswith(OUTLINE_SUFFIX) and not physics.is_physics_mesh(o)]
        targets = [o for o in context.selected_objects if o in plain] or plain
        if not targets:
            self.report({"ERROR"}, "There is no mesh to outline")
            return {"CANCELLED"}
        thickness = scene.bg3mm_outline_mm / 1000.0
        for obj in targets:
            add_outline(context, obj, thickness)
        # Show it the way the game draws it: back faces hidden.
        for area in context.screen.areas if context.screen else []:
            for space in area.spaces:
                if space.type == "VIEW_3D":
                    space.shading.show_backface_culling = True
        self.report({"INFO"}, "Outlined %d mesh(es) at %.1f mm" % (len(targets), scene.bg3mm_outline_mm))
        return {"FINISHED"}


class BG3MM_OT_outline_remove(bpy.types.Operator):
    bl_idname = "bg3mm.outline_remove"
    bl_label = "Remove Outlines"
    bl_description = "Delete the outline copies (of the selected meshes, or all of them)"
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        scene = context.scene
        if context.mode != "OBJECT":
            bpy.ops.object.mode_set(mode="OBJECT")
        outlines = outline_meshes(scene)
        picked = {o.name for o in context.selected_objects}
        chosen = [o for o in outlines if o.name in picked or o.name[:-len(OUTLINE_SUFFIX)] in picked] or outlines
        _remove_objects(chosen)
        self.report({"INFO"}, "%d outline(s) removed" % len(chosen))
        return {"FINISHED"}


# --------------------------------------------------------------------------- weapon positions

ATTACH_PROP = "bg3mm_attach"    # on a marker empty: the skeleton bone a weapon hangs from
ATTACH_BONES = [
    ("Dummy_R_Hand", "Weapon in right hand"),
    ("Dummy_L_Hand", "Weapon in left hand"),
    ("Dummy_Sheath_Hip_L", "Sheathed on left hip"),
    ("Dummy_Sheath_Hip_R", "Sheathed on right hip"),
    ("Dummy_Sheath_Upper_L", "On the back, left"),
    ("Dummy_Sheath_Upper_R", "On the back, right"),
    ("Dummy_Sheath_Lower_L", "Lower back, left"),
    ("Dummy_Sheath_Lower_R", "Lower back, right"),
    ("Dummy_Sheath_Ranged", "Bow on the back"),
    ("Dummy_Sheath_Shield", "Shield on the back"),
    ("Dummy_Sheath_Music", "Instrument on the back"),
]


def attach_markers(scene):
    return [o for o in scene.objects if o.type == "EMPTY" and o.get(ATTACH_PROP)]


def _attach_rest(arm, name):
    return arm.matrix_world @ arm.data.bones[name].matrix_local


def make_attach_markers(context, arm):
    """One marker per place the game hangs a weapon, sitting on its bone and following it."""
    have = {o[ATTACH_PROP]: o for o in attach_markers(context.scene)}
    made = 0
    for name, label in ATTACH_BONES:
        if name in have or arm.data.bones.get(name) is None:
            continue
        marker = bpy.data.objects.new(label, None)
        marker.empty_display_type = "ARROWS"
        marker.empty_display_size = 0.1
        marker.show_name = True
        marker.show_in_front = True
        marker[ATTACH_PROP] = name
        context.scene.collection.objects.link(marker)
        marker.parent = arm
        marker.parent_type = "BONE"
        marker.parent_bone = name
        marker.matrix_world = _attach_rest(arm, name)
        made += 1
    return made


WEAPON_ROLE = "weapon"          # a game weapon shown on a marker: only to look at, never sent

# Left and right markers that mirror each other.
ATTACH_PAIRS = {}
for _a, _b in (("Dummy_R_Hand", "Dummy_L_Hand"), ("Dummy_Sheath_Hip_L", "Dummy_Sheath_Hip_R"),
               ("Dummy_Sheath_Upper_L", "Dummy_Sheath_Upper_R"), ("Dummy_Sheath_Lower_L", "Dummy_Sheath_Lower_R")):
    ATTACH_PAIRS[_a] = _b
    ATTACH_PAIRS[_b] = _a
_MIRRORING = [False]


def _attach_now(arm, name):
    """Where the marker's bone is right now (its rest place unless an animation is playing)."""
    return arm.matrix_world @ arm.pose.bones[name].matrix


def mirrored_attach(arm, marker, partner):
    """Where the partner marker belongs so that it mirrors this one: the change made to this marker
    (how far it was moved and turned from where the game has it), flipped left to right, applied to
    where the game has the partner."""
    name, other = marker[ATTACH_PROP], partner[ATTACH_PROP]
    rest, rest_other = _attach_rest(arm, name), _attach_rest(arm, other)
    local = _attach_now(arm, name).inverted() @ marker.matrix_world
    change = (rest @ local) @ rest.inverted()
    flip = Matrix.Scale(-1.0, 4, (1.0, 0.0, 0.0))
    change_other = flip @ change @ flip
    local_other = rest_other.inverted() @ (change_other @ rest_other)
    return _attach_now(arm, other) @ local_other


def mirror_attach(scene):
    """Make the partner of every selected marker mirror it. Returns how many partners were moved."""
    if _MIRRORING[0] or not getattr(scene, "bg3mm_attach_mirror", False):
        return 0
    markers = {m[ATTACH_PROP]: m for m in attach_markers(scene)}
    if not markers:
        return 0
    arm = find_armature(scene)
    if arm is None:
        return 0
    try:
        chosen = [m for m in markers.values() if m.select_get() and not m.hide_get()]
    except RuntimeError:
        return 0
    moved = 0
    _MIRRORING[0] = True
    try:
        for marker in chosen:
            partner = markers.get(ATTACH_PAIRS.get(marker[ATTACH_PROP], ""))
            if partner is None or partner in chosen:
                continue
            if arm.pose.bones.get(marker[ATTACH_PROP]) is None or arm.pose.bones.get(partner[ATTACH_PROP]) is None:
                continue
            target = mirrored_attach(arm, marker, partner)
            now = partner.matrix_world
            if max(abs(now[i][j] - target[i][j]) for i in range(3) for j in range(4)) > 1e-5:
                partner.matrix_world = target
                moved += 1
    finally:
        _MIRRORING[0] = False
    return moved


@bpy.app.handlers.persistent
def _attach_mirror_handler(scene, depsgraph=None):
    try:
        mirror_attach(scene)
    except Exception as exc:  # never break editing over this
        print("BG3 Mod Maker: could not mirror a weapon marker: %s" % exc)
    try:
        if attach_weapons(scene) or (getattr(scene, "bg3mm_attach_weapons", False) and _chosen_markers(scene)):
            sync_attach_weapons(scene)
    except Exception as exc:
        print("BG3 Mod Maker: could not update the shown weapons: %s" % exc)


def attach_weapons(scene):
    return [o for o in scene.objects if o.get(ROLE_PROP) == WEAPON_ROLE]


def add_attach_weapons(context, session, only=None):
    """Hang one of the game's own weapons on the given markers (all of them without `only`) that have
    none yet, the way the game does: every
    weapon carries a grip point and a sheath point of its own, and the game puts the grip point on a
    hand marker and the sheath point on a sheath marker. It moves with the marker and cannot be
    picked, so it is the marker that gets moved."""
    weapons = (session or {}).get("weapons") or {}
    has = {o.parent for o in attach_weapons(context.scene) if o.parent is not None}
    # The file is Y-up and Blender turns it upright on import; the marker carries the bone's own axes,
    # so that turn is taken out again for the weapon to sit on the bone as it does in game.
    upright = Matrix.Rotation(math.radians(-90.0), 4, "X")
    made = 0
    for marker in (attach_markers(context.scene) if only is None else list(only)):
        path = weapons.get(marker[ATTACH_PROP])
        if marker in has or not path or not os.path.isfile(path):
            continue
        imported = _import_glb(path)
        meshes = [o for o in imported if o.type == "MESH"]
        # The weapon's own point that goes on this marker; without one, its origin does.
        rig = next((o for o in imported if o.type == "ARMATURE"), None)
        wanted = "Dummy_Sheath" if "Sheath" in marker[ATTACH_PROP] else "Dummy_Attachment"
        point = rig.data.bones.get(wanted) if rig is not None else None
        place = (rig.matrix_world @ point.matrix_local).inverted() if point is not None else upright
        for obj in meshes:
            world = obj.matrix_world.copy()
            for mod in [m for m in obj.modifiers if m.type == "ARMATURE"]:
                obj.modifiers.remove(mod)
            obj.vertex_groups.clear()
            for c in list(obj.users_collection):
                c.objects.unlink(obj)
            context.scene.collection.objects.link(obj)
            obj.parent = marker
            obj.matrix_parent_inverse = Matrix.Identity(4)
            obj.matrix_local = place @ world
            obj[ROLE_PROP] = WEAPON_ROLE
            obj.hide_select = True
            obj.hide_render = True
            obj.name = "Weapon: %s" % marker.name
        _remove_objects([o for o in _alive(imported) if o.type != "MESH"])
        made += 1 if meshes else 0
    return made


def _chosen_markers(scene):
    """The markers being worked on: shown and selected."""
    try:
        return [m for m in attach_markers(scene) if not m.hide_get() and m.select_get()]
    except RuntimeError:
        return []


def show_attach_weapons(scene, on):
    """Only the weapon of a selected marker is shown: with all of them on at once the body cannot be
    seen for swords. Returns the selected markers whose weapon has not been loaded yet."""
    chosen = _chosen_markers(scene) if on else []
    have = set()
    for obj in attach_weapons(scene):
        have.add(obj.parent)
        hide = obj.parent not in chosen
        try:
            if obj.hide_get() != hide:
                obj.hide_set(hide)
        except RuntimeError:
            pass
    return [m for m in chosen if m not in have]


_WEAPON_LOAD = [False]


def _load_chosen_weapons():
    """Runs a moment after a marker is picked: bring in its weapon (files are not opened in the
    middle of Blender's own update, where the selection change is noticed)."""
    _WEAPON_LOAD[0] = False
    try:
        context = bpy.context
        scene = context.scene
        if scene is None or not getattr(scene, "bg3mm_attach_weapons", False):
            return None
        missing = show_attach_weapons(scene, True)
        if missing:
            if context.mode != "OBJECT":
                return None
            picked = [o for o in context.view_layer.objects if o.select_get()]
            active = context.view_layer.objects.active
            # Blender's importer expects an active object to be there.
            if active is None:
                context.view_layer.objects.active = missing[0]
            try:
                for marker in missing:
                    try:
                        add_attach_weapons(context, read_session(scene), only=[marker])
                    except Exception as exc:
                        print("BG3 Mod Maker: could not load the weapon for %s: %s" % (marker.name, exc))
            finally:
                # importing changes what is selected; the markers being worked on stay the selection
                context.view_layer.update()
                for o in list(scene.objects):
                    if o is None:
                        continue
                    try:
                        o.select_set(o in picked)
                    except (RuntimeError, ReferenceError):
                        pass
                context.view_layer.objects.active = active if active is not None else (picked[0] if picked else None)
            show_attach_weapons(scene, True)
    except Exception as exc:  # the markers work without the weapons
        import traceback
        print("BG3 Mod Maker: could not load a weapon to show: %s | %s" % (exc, traceback.format_exc().replace("\n", " | ")))
    return None


def sync_attach_weapons(scene, now=False):
    """Show the weapons of the selected markers and hide the rest; a weapon not loaded yet is loaded
    (straight away with `now`, else a moment later)."""
    missing = show_attach_weapons(scene, bool(getattr(scene, "bg3mm_attach_weapons", False)))
    weapons = (read_session(scene) or {}).get("weapons") or {}
    missing = [m for m in missing if weapons.get(m[ATTACH_PROP])]
    if not missing:
        return
    if now:
        _load_chosen_weapons()
    elif not _WEAPON_LOAD[0]:
        _WEAPON_LOAD[0] = True
        bpy.app.timers.register(_load_chosen_weapons, first_interval=0.05)


def _attach_weapons_changed(self, context):
    sync_attach_weapons(context.scene, now=True)


def collect_attach(scene, arm):
    """How far each moved marker was shifted and turned, for the race's skeleton."""
    moved = {}
    if arm is None:
        return moved
    for marker in attach_markers(scene):
        name = marker[ATTACH_PROP]
        if arm.data.bones.get(name) is None:
            continue
        rest = _attach_rest(arm, name)
        now = marker.matrix_world
        shift = (now.translation - rest.translation).length
        turn = (now @ rest.inverted()).to_quaternion()
        if shift < 1e-4 and abs(turn.angle) < 1e-3:
            continue
        # Sent as a change ("+name"): the skeleton the app builds may hold the bone a little elsewhere
        # than this armature does, and the change is what was asked for.
        delta = now.translation - rest.translation
        moved["+" + name] = [delta.x, delta.y, delta.z, turn.w, turn.x, turn.y, turn.z]
    return moved


class BG3MM_OT_attach_show(bpy.types.Operator):
    bl_idname = "bg3mm.attach_show"
    bl_label = "Show Weapon Positions"
    bl_description = ("Show a marker at every place the game hangs a weapon on this body (hands, hips, back). Move "
                      "and rotate a marker to change where and at what angle weapons sit; it is sent with the body")
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        scene = context.scene
        arm = find_armature(scene)
        if arm is None:
            self.report({"ERROR"}, "Convert the avatar to a BG3 body first")
            return {"CANCELLED"}
        if context.mode != "OBJECT":
            bpy.ops.object.mode_set(mode="OBJECT")
        markers = attach_markers(scene)
        if markers and all(not m.hide_get() for m in markers):
            for m in markers:
                m.hide_set(True)
            show_attach_weapons(scene, False)
            return {"FINISHED"}
        if scene.get("bg3mm_anim_playing"):
            stop_animation(context)
            scene["bg3mm_anim_playing"] = ""
        made = make_attach_markers(context, arm)
        for m in attach_markers(scene):
            m.hide_set(False)
        sync_attach_weapons(scene, now=True)
        self.report({"INFO"}, ("%d markers added" % made if made else "Markers shown") + ". Select one to see its weapon")
        return {"FINISHED"}


class BG3MM_OT_attach_reset(bpy.types.Operator):
    bl_idname = "bg3mm.attach_reset"
    bl_label = "Reset Selected"
    bl_description = "Put the selected weapon markers (or all, if none is selected) back where the game has them"
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        scene = context.scene
        arm = find_armature(scene)
        markers = attach_markers(scene)
        chosen = [m for m in markers if m.select_get()] or markers
        if arm is None or not chosen:
            return {"CANCELLED"}
        if scene.get("bg3mm_anim_playing"):
            stop_animation(context)
            scene["bg3mm_anim_playing"] = ""
        for m in chosen:
            m.matrix_world = _attach_rest(arm, m[ATTACH_PROP])
        self.report({"INFO"}, "%d markers reset" % len(chosen))
        return {"FINISHED"}


# --------------------------------------------------------------------------- body areas

AREA_ATTR = "bg3_area"          # per vertex: the game's mark for the body area it belongs to (0 = none)
AREA_VIEW = "BG3 body areas"    # colours for looking at them
_AREAS = {"key": None, "table": {}, "glb": None}
_area_enum = []


def _area_table(scene, session):
    """The game's body areas (name -> mark) and the base body file that carries them."""
    key = scene.get(BODY_KEY_PROP)
    if _AREAS["key"] != key or not _AREAS["table"]:
        base = _fetch_base(session, key)
        _AREAS.update(key=key, table=dict(base.get("regions") or {}), glb=base.get("regionsGlb"))
    return _AREAS["table"]


def _area_items(self, context):
    global _area_enum
    table = _AREAS["table"]
    _area_enum = [("0", "(no area: never hidden)", "")] + [
        (str(v), n.replace("_", " "), n) for n, v in sorted(table.items(), key=lambda kv: kv[0].lower())]
    return _area_enum


def _area_colour(value):
    if value <= 0:
        return (0.55, 0.55, 0.55, 1.0)
    import colorsys
    r, g, b = colorsys.hsv_to_rgb((value * 0.61803) % 1.0, 0.75, 0.95)
    return (r, g, b, 1.0)


def area_meshes(scene):
    return [o for o in outfit_meshes(scene) if o.data.attributes.get(AREA_ATTR) is not None]


def refresh_area_view(obj):
    mesh = obj.data
    marks = mesh.attributes.get(AREA_ATTR)
    if marks is None:
        return
    view = mesh.color_attributes.get(AREA_VIEW)
    if view is None:
        view = mesh.color_attributes.new(AREA_VIEW, "FLOAT_COLOR", "POINT")
        marks = mesh.attributes.get(AREA_ATTR)
    for i, item in enumerate(marks.data):
        view.data[i].color = _area_colour(item.value)
    try:
        mesh.color_attributes.active_color = view
    except (AttributeError, TypeError):
        pass
    mesh.update()


def show_areas(context, on):
    for area in context.screen.areas if context.screen else []:
        if area.type != "VIEW_3D":
            continue
        for space in area.spaces:
            if space.type == "VIEW_3D":
                if on:
                    space.shading.type = "SOLID"
                    space.shading.color_type = "VERTEX"
                else:
                    space.shading.color_type = "MATERIAL"
    context.scene["bg3mm_areas_shown"] = bool(on)


AREA_BASE = "bg3_area_base"     # per vertex: the mark it got from the base body, before editing by hand
AREA_SUFFIX = "_Hidden"         # vertex group "<area>_Hidden": its vertices belong to that body area
AREA_GROUPED = "bg3mm_area_groups"  # set on a mesh whose area groups cover every area (made by the add-on)


def _area_groups(obj, table):
    """Vertex groups that name a body area ("feet_Hidden", "Torso_hidden"...): group index -> mark."""
    lookup = {n.lower().replace(" ", "_"): v for n, v in table.items()}
    found = {}
    for group in obj.vertex_groups:
        name = group.name.lower().replace(" ", "_")
        if name.endswith(AREA_SUFFIX.lower()):
            value = lookup.get(name[:-len(AREA_SUFFIX)])
            if value is not None:
                found[group.index] = value
    return found


def read_area_groups(obj, table):
    """Take the areas from the "<area>_Hidden" vertex groups: a vertex is in the area whose group holds
    it with the most weight (0.5 or more). Where the add-on made the groups itself they say everything,
    so a vertex in none is in no area; groups made by hand only overrule what was marked."""
    groups = _area_groups(obj, table)
    if not groups:
        return False
    had_marks = obj.data.attributes.get(AREA_ATTR) is not None
    marks = obj.data.attributes.get(AREA_ATTR) or obj.data.attributes.new(AREA_ATTR, "INT", "POINT")
    # What each vertex was marked with before any editing by hand: settles a vertex left in two groups.
    base = obj.data.attributes.get(AREA_BASE)
    if base is None:
        base = obj.data.attributes.new(AREA_BASE, "INT", "POINT")
        marks = obj.data.attributes.get(AREA_ATTR)
        if had_marks:
            for i, item in enumerate(marks.data):
                base.data[i].value = item.value
    complete = bool(obj.get(AREA_GROUPED))
    doubled = 0
    for v in obj.data.vertices:
        found = [(g.weight, groups[g.group]) for g in v.groups if g.group in groups and g.weight >= 0.5]
        if not found:
            if complete:
                marks.data[v.index].value = 0
            continue
        top = max(w for w, _ in found)
        values = [value for w, value in found if w >= top - 1e-4]
        if len(values) > 1:
            # Added to a new area without being taken out of the old one: the new one is meant.
            doubled += 1
            was = base.data[v.index].value
            values = [value for value in values if value != was] or values
        marks.data[v.index].value = values[0]
    obj["bg3mm_area_doubled"] = doubled
    refresh_area_view(obj)
    return True


def write_area_groups(obj, table):
    """Make one "<area>_Hidden" vertex group per area from the marks, to edit with the weight tools."""
    marks = obj.data.attributes.get(AREA_ATTR)
    if marks is None:
        return
    for index in sorted(_area_groups(obj, table), reverse=True):
        obj.vertex_groups.remove(obj.vertex_groups[index])
    by_value = {}
    for i, item in enumerate(marks.data):
        if item.value > 0:
            by_value.setdefault(item.value, []).append(i)
    names = {v: n for n, v in table.items()}
    for value, verts in sorted(by_value.items(), key=lambda kv: names.get(kv[0], "").lower()):
        if value in names:
            obj.vertex_groups.new(name=names[value] + AREA_SUFFIX).add(verts, 1.0, "REPLACE")
    obj[AREA_GROUPED] = True


def sync_areas(context, scene, session):
    """Bring the marks up to date with the area vertex groups before they are looked at or sent."""
    skin = [o for o in outfit_meshes(scene) if not avatar.is_hair(o.name) and not avatar.is_head(o.name)]
    if not any(g.name.lower().endswith(AREA_SUFFIX.lower()) for o in skin for g in o.vertex_groups):
        return
    table = _area_table(scene, session)
    arm = find_armature(scene)
    # A body with a few groups made by hand and nothing else: the rest is marked from the base first.
    bare = [o for o in skin if _area_groups(o, table) and o.data.attributes.get(AREA_ATTR) is None]
    if bare and arm is not None and _AREAS["glb"]:
        mark_areas_from_base(context, bare, arm, table, _AREAS["glb"], make_groups=False)
    for obj in skin:
        read_area_groups(obj, table)


def mark_areas_from_base(context, targets, arm, table, stock_glb, make_groups=True):
    """Give each vertex the area of the nearest point on the base body (carried there bone by bone)."""
    from mathutils import kdtree
    imported = _import_glb(stock_glb)
    values = sorted(set(table.values()))
    done = 0
    try:
        stock_arm = next((o for o in imported if o.type == "ARMATURE"), None)
        meshes = [o for o in imported if o.type == "MESH" and o.data.color_attributes]
        if stock_arm is None or not meshes:
            raise RuntimeError("The base body carries no area marks.")
        stock = max(meshes, key=lambda o: len(o.data.vertices))
        colours = stock.data.color_attributes[0]
        marks = [0] * len(stock.data.vertices)
        if colours.domain == "POINT":
            pairs = ((i, colours.data[i].color) for i in range(len(stock.data.vertices)))
        else:
            pairs = ((loop.vertex_index, colours.data[loop.index].color) for loop in stock.data.loops)
        for vi, c in pairs:
            raw = c[1] * 255.0
            near = min(values, key=lambda v: abs(v - raw)) if values else 0
            marks[vi] = near if abs(near - raw) <= 3.0 else 0
        tree = kdtree.KDTree(len(stock.data.vertices))
        for v in stock.data.vertices:
            tree.insert(stock.matrix_world @ v.co, v.index)
        tree.balance()
        for obj in targets:
            copy = obj.copy()
            copy.data = obj.data.copy()
            context.scene.collection.objects.link(copy)
            world = obj.matrix_world.copy()
            copy.parent = None
            copy.matrix_world = world
            for mod in list(copy.modifiers):
                copy.modifiers.remove(mod)
            try:
                refit_to_skeleton([copy], arm, stock_arm)
                found = [marks[tree.find(copy.matrix_world @ v.co)[1]] for v in copy.data.vertices]
            finally:
                _remove_objects([copy])
            attr = obj.data.attributes.get(AREA_ATTR) or obj.data.attributes.new(AREA_ATTR, "INT", "POINT")
            for i, value in enumerate(found):
                attr.data[i].value = value
            base = obj.data.attributes.get(AREA_BASE) or obj.data.attributes.new(AREA_BASE, "INT", "POINT")
            for i, value in enumerate(found):
                base.data[i].value = value
            if make_groups:
                write_area_groups(obj, table)
            refresh_area_view(obj)
            done += 1
    finally:
        _remove_objects(_alive(imported))
    return done


def collect_areas(scene):
    """Areas set in this file, as points the app matches to the exported vertices."""
    points = []
    for obj in area_meshes(scene):
        marks = obj.data.attributes[AREA_ATTR]
        for v in obj.data.vertices:
            co = obj.matrix_world @ v.co
            points.append([round(co.x, 5), round(co.y, 5), round(co.z, 5), int(marks.data[v.index].value)])
    return points


class BG3MM_OT_areas_mark(bpy.types.Operator):
    bl_idname = "bg3mm.areas_mark"
    bl_label = "Mark Body Areas From Base"
    bl_description = ("Mark which part of the body each vertex belongs to (torso, thighs, hands...), copied from the base "
                      "body. The game hides the areas a worn item covers. Running it again replaces your changes")
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        scene = context.scene
        session = read_session(scene)
        arm = find_armature(scene)
        if session is None or arm is None or not scene.get(BODY_KEY_PROP):
            self.report({"ERROR"}, "Convert the avatar to a BG3 body first")
            return {"CANCELLED"}
        targets = [o for o in outfit_meshes(scene) if not avatar.is_hair(o.name) and not avatar.is_head(o.name)]
        if not targets:
            self.report({"ERROR"}, "No body mesh found (the head and hair have no areas)")
            return {"CANCELLED"}
        if context.mode != "OBJECT":
            bpy.ops.object.mode_set(mode="OBJECT")
        try:
            table = _area_table(scene, session)
            count = mark_areas_from_base(context, targets, arm, table, _AREAS["glb"])
        except (urllib.error.URLError, OSError, ValueError) as exc:
            self.report({"ERROR"}, "Could not reach BG3 Mod Maker (is the app still open?): %s" % exc)
            return {"CANCELLED"}
        except RuntimeError as exc:
            self.report({"ERROR"}, str(exc))
            return {"CANCELLED"}
        show_areas(context, True)
        self.report({"INFO"}, "Areas marked on %d mesh(es)" % count)
        return {"FINISHED"}


class BG3MM_OT_area_assign(bpy.types.Operator):
    bl_idname = "bg3mm.area_assign"
    bl_label = "Assign"
    bl_description = "Put the selected vertices (Edit Mode) in the chosen body area"
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        scene = context.scene
        value = int(scene.bg3mm_area) if scene.bg3mm_area.isdigit() else 0
        was_edit = context.mode == "EDIT_MESH"
        if was_edit:
            bpy.ops.object.mode_set(mode="OBJECT")
        count = 0
        for obj in area_meshes(scene):
            if was_edit and not obj.select_get() and obj is not context.active_object:
                continue
            marks = obj.data.attributes[AREA_ATTR]
            picked = [v.index for v in obj.data.vertices if v.select]
            if not picked:
                continue
            for i in picked:
                marks.data[i].value = value
            count += len(picked)
            table = _AREAS["table"]
            groups = _area_groups(obj, table)
            if groups or obj.get(AREA_GROUPED):
                for index in groups:
                    obj.vertex_groups[index].remove(picked)
                name = next((n for n, v in table.items() if v == value), None)
                if name is not None:
                    group = next((obj.vertex_groups[i] for i, v in groups.items() if v == value), None)
                    if group is None:
                        group = obj.vertex_groups.new(name=name + AREA_SUFFIX)
                    group.add(picked, 1.0, "REPLACE")
            refresh_area_view(obj)
        if was_edit:
            bpy.ops.object.mode_set(mode="EDIT")
        if count == 0:
            self.report({"WARNING"}, "Select vertices of the body in Edit Mode first")
            return {"CANCELLED"}
        self.report({"INFO"}, "%d vertices assigned" % count)
        return {"FINISHED"}


class BG3MM_OT_area_select(bpy.types.Operator):
    bl_idname = "bg3mm.area_select"
    bl_label = "Select"
    bl_description = "Select the vertices of the chosen body area (switches to Edit Mode)"
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        scene = context.scene
        value = int(scene.bg3mm_area) if scene.bg3mm_area.isdigit() else 0
        if context.mode != "OBJECT":
            bpy.ops.object.mode_set(mode="OBJECT")
        try:
            sync_areas(context, scene, read_session(scene) or {})
        except Exception as exc:
            print("BG3 Mod Maker: could not read the area groups: %s" % exc)
        meshes = area_meshes(scene)
        if not meshes:
            self.report({"ERROR"}, "Mark the body areas first")
            return {"CANCELLED"}
        count = 0
        for o in context.view_layer.objects:
            o.select_set(False)
        for obj in meshes:
            marks = obj.data.attributes[AREA_ATTR]
            for poly in obj.data.polygons:
                poly.select = False
            for edge in obj.data.edges:
                edge.select = False
            for v in obj.data.vertices:
                v.select = marks.data[v.index].value == value
                count += v.select
            obj.select_set(True)
        context.view_layer.objects.active = meshes[0]
        bpy.ops.object.mode_set(mode="EDIT")
        try:
            bpy.ops.mesh.select_mode(type="VERT")
        except RuntimeError:
            pass
        self.report({"INFO"}, "%d vertices in this area" % count)
        return {"FINISHED"}


class BG3MM_OT_areas_view(bpy.types.Operator):
    bl_idname = "bg3mm.areas_view"
    bl_label = "Show Areas"
    bl_description = "Colour the body by area in the viewport, or go back to its materials"

    def execute(self, context):
        turning_on = not context.scene.get("bg3mm_areas_shown")
        if turning_on:
            if context.mode != "OBJECT":
                bpy.ops.object.mode_set(mode="OBJECT")
            try:
                sync_areas(context, context.scene, read_session(context.scene) or {})
            except Exception as exc:
                print("BG3 Mod Maker: could not read the area groups: %s" % exc)
        show_areas(context, turning_on)
        return {"FINISHED"}


COVERED_GROUP = "BG3 covered"   # on the reference body: the skin the item being fitted hides in game


def covered_shown(scene):
    """Whether the body is currently cut the way the game cuts it under the item."""
    for obj in skin_meshes(scene):
        mod = obj.modifiers.get(COVERED_GROUP)
        if mod is not None and mod.show_viewport:
            return True
    return False


def set_covered(context, session, hide):
    """Cut from the reference body the areas the item hides in game (or put them back).

    The areas come from the race body as points; each body vertex takes the area of the nearest one.
    A Mask modifier does the cutting, so the body itself is not changed and keeps moving with the rig.
    """
    from mathutils import kdtree
    scene = context.scene
    bodies = skin_meshes(scene)
    if not hide:
        for obj in bodies:
            mod = obj.modifiers.get(COVERED_GROUP)
            if mod is not None:
                mod.show_viewport = False
        return 0
    hidden = set(int(v) for v in (session.get("hiddenAreas") or []))
    path = session.get("bodyAreasFile")
    if not hidden or not path or not os.path.isfile(path):
        raise RuntimeError("This item has no list of body areas it hides.")
    with open(path, "r", encoding="utf-8") as f:
        points = json.load(f)
    tree = kdtree.KDTree(len(points))
    for i, pt in enumerate(points):
        tree.insert((pt[0], pt[1], pt[2]), i)
    tree.balance()
    total = 0
    for obj in bodies:
        group = obj.vertex_groups.get(COVERED_GROUP)
        if group is not None:
            obj.vertex_groups.remove(group)
        mod = obj.modifiers.get(COVERED_GROUP)
        # Only the body's skin has areas. The head and hair touch it at the neck, and are never cut.
        if avatar.is_head(obj.name) or avatar.is_hair(obj.name):
            if mod is not None:
                obj.modifiers.remove(mod)
            continue
        marked = set()
        for v in obj.data.vertices:
            _, index, distance = tree.find(obj.matrix_world @ v.co)
            if distance < 0.004 and int(points[index][3]) in hidden:
                marked.add(v.index)
        # As in the app's viewer: a face goes only when every corner of it is in a hidden area, and a
        # vertex goes only when every face around it does, so nothing next to a kept area disappears.
        keep = set()
        for poly in obj.data.polygons:
            if not all(i in marked for i in poly.vertices):
                keep.update(poly.vertices)
        covered = sorted(marked - keep)
        group = obj.vertex_groups.new(name=COVERED_GROUP)
        if covered:
            group.add(covered, 1.0, "REPLACE")
        total += len(covered)
        if mod is None:
            mod = obj.modifiers.new(COVERED_GROUP, "MASK")
        mod.vertex_group = COVERED_GROUP
        mod.invert_vertex_group = True
        mod.show_viewport = True
        mod.show_render = False
    return total


class BG3MM_OT_toggle_covered(bpy.types.Operator):
    bl_idname = "bg3mm.toggle_covered"
    bl_label = "Hide Covered Skin"
    bl_description = ("Cut from the body the areas this item hides in game, to see what will really show next to "
                      "the item. Press again to bring the whole body back")

    def execute(self, context):
        scene = context.scene
        session = read_session(scene)
        if session is None:
            return {"CANCELLED"}
        if context.mode != "OBJECT":
            bpy.ops.object.mode_set(mode="OBJECT")
        try:
            count = set_covered(context, session, not covered_shown(scene))
        except (RuntimeError, OSError, ValueError) as exc:
            self.report({"ERROR"}, str(exc))
            return {"CANCELLED"}
        if count:
            self.report({"INFO"}, "Hidden as in game: %s" % ", ".join(session.get("hiddenAreaNames") or []))
        return {"FINISHED"}


# --------------------------------------------------------------------------- test animations

_ANIMS = {"key": None, "items": []}
_anim_enum = []  # keeps the enum strings alive for Blender
ANIM_ACTION = "BG3 test animation"


def _api_url(session, name):
    return session["submitUrl"].rsplit("/", 1)[0] + "/" + name


def _anim_body(scene, session):
    return scene.get(BODY_KEY_PROP) or session.get("bodyKey")


def _load_animations(scene, session):
    body = _anim_body(scene, session)
    key = (session.get("token"), body)
    if _ANIMS["key"] != key:
        url = "%s?token=%s&body=%s" % (_api_url(session, "animations"), session["token"], urllib.parse.quote(body or ""))
        with urllib.request.urlopen(url, timeout=600) as resp:
            _ANIMS["items"] = json.loads(resp.read().decode("utf-8"))
        _ANIMS["key"] = key
    return _ANIMS["items"]


def _anim_items(self, context):
    global _anim_enum
    words = (context.scene.bg3mm_anim_filter or "").lower().split()
    items = _ANIMS["items"]
    if words:
        picked = [a for a in items if all(w in a["label"].lower() for w in words)][:200]
    else:
        picked = [a for a in items if a.get("featured")]
    _anim_enum = [(str(a["n"]), a["label"].replace("_", " "), a["label"]) for a in picked] or [("NONE", "(nothing found)", "")]
    return _anim_enum


def _action_fcurves(action):
    """Every curve of an action, in both the old layout and the layered one (Blender 4.4+)."""
    try:
        curves = list(action.fcurves)
        if curves:
            return curves
    except AttributeError:
        pass
    curves = []
    for layer in getattr(action, "layers", []):
        for strip in layer.strips:
            for bag in getattr(strip, "channelbags", []):
                curves.extend(bag.fcurves)
    return curves


def _spline_value(knots, controls, t):
    """A point on the quadratic B-spline the game stores an animated channel as.

    The file holds one control value per knot. The curve passes near the controls, not through them:
    between knots k-1 and k it blends controls k-2, k-1 and k.
    """
    last = len(knots) - 1
    k = 0
    while k <= last and knots[k] <= t:
        k += 1
    if k > last:
        return controls[last]

    def knot(i):
        return knots[min(max(i, 0), last)]

    def control(i):
        return controls[min(max(i, 0), last)]

    ka, kb, kc, kd = knot(k - 2), knot(k - 1), knot(k), knot(k + 1)
    span = kc - kb
    if span <= 1e-9:
        return control(k)
    n0 = (kc - t) ** 2 / (span * (kc - ka)) if kc - ka > 1e-9 else 0.0
    n2 = (t - kb) ** 2 / (span * (kd - kb)) if kd - kb > 1e-9 else 0.0
    return control(k - 2) * n0 + control(k - 1) * (1.0 - n0 - n2) + control(k) * n2


def smooth_action(action):
    """Turn an imported game animation into what the game actually plays.

    The game stores each animated channel as a smooth curve (a quadratic B-spline) with coarsely
    rounded control values. The converted file carries those control values as if they were poses,
    one per knot, so playing them directly shows every rounding step as jitter. Each channel is
    evaluated as its curve on every whole frame instead, and rotations are kept unit length.
    """
    start, end = action.frame_range
    frames = list(range(int(round(start)), int(round(end)) + 1))
    if len(frames) < 2:
        return
    rotations = {}
    for fc in _action_fcurves(action):
        points = fc.keyframe_points
        if len(points) < 3:
            for key in points:
                key.interpolation = "LINEAR"
            continue
        knots = [key.co[0] for key in points]
        controls = [key.co[1] for key in points]
        if fc.data_path.endswith("rotation_quaternion"):
            rotations.setdefault(fc.data_path, {})[fc.array_index] = (fc, knots, controls)
            continue
        _write_keys(fc, frames, [_spline_value(knots, controls, f) for f in frames])
    for parts in rotations.values():
        # The same rotation can be written with either sign; make neighbours agree before blending.
        if len(parts) == 4 and len({len(parts[k][1]) for k in parts}) == 1:
            previous = None
            for i in range(len(parts[0][1])):
                q = [parts[k][2][i] for k in range(4)]
                if previous is not None and sum(x * y for x, y in zip(q, previous)) < 0.0:
                    q = [-x for x in q]
                    for k in range(4):
                        parts[k][2][i] = q[k]
                previous = q
        values = {k: [_spline_value(parts[k][1], parts[k][2], f) for f in frames] for k in parts}
        if len(parts) == 4:
            for i in range(len(frames)):
                length = sum(values[k][i] ** 2 for k in range(4)) ** 0.5
                if length > 1e-9:
                    for k in range(4):
                        values[k][i] /= length
        for k, (fc, _knots, _controls) in parts.items():
            _write_keys(fc, frames, values[k])


def _write_keys(fc, frames, values):
    points = fc.keyframe_points
    points.clear()
    points.add(len(frames))
    for key, frame, value in zip(points, frames, values):
        key.co = (frame, value)
        key.interpolation = "LINEAR"
    fc.update()


def stop_animation(context):
    """Back to the rest pose, as the mesh has to be for checking and sending."""
    scene = context.scene
    screen = context.screen
    if screen is not None and screen.is_animation_playing:
        try:
            bpy.ops.screen.animation_cancel(restore_frame=False)
        except RuntimeError:
            pass
    arm = find_armature(scene)
    if arm is None:
        return
    if arm.animation_data is not None:
        arm.animation_data.action = None
    for bone in arm.pose.bones:
        bone.location = (0.0, 0.0, 0.0)
        bone.rotation_quaternion = (1.0, 0.0, 0.0, 0.0)
        bone.rotation_euler = (0.0, 0.0, 0.0)
        bone.scale = (1.0, 1.0, 1.0)
    old = bpy.data.actions.get(ANIM_ACTION)
    if old is not None and old.users == 0:
        bpy.data.actions.remove(old)


class BG3MM_OT_anim_list(bpy.types.Operator):
    bl_idname = "bg3mm.anim_list"
    bl_label = "Load Animation List"
    bl_description = "Get the list of the game's animations for this body from BG3 Mod Maker"

    def execute(self, context):
        session = read_session(context.scene)
        if session is None or not _anim_body(context.scene, session):
            self.report({"ERROR"}, "No body to animate yet")
            return {"CANCELLED"}
        try:
            count = len(_load_animations(context.scene, session))
        except (urllib.error.URLError, OSError, ValueError) as exc:
            self.report({"ERROR"}, "Could not reach BG3 Mod Maker (is the app still open?): %s" % exc)
            return {"CANCELLED"}
        self.report({"INFO"}, "%d animations" % count)
        return {"FINISHED"}


class BG3MM_OT_anim_play(bpy.types.Operator):
    bl_idname = "bg3mm.anim_play"
    bl_label = "Play"
    bl_description = "Play the chosen game animation on the body, to look for clipping in motion"

    def execute(self, context):
        scene = context.scene
        session = read_session(scene)
        arm = find_armature(scene)
        if session is None or arm is None:
            self.report({"ERROR"}, "No body armature to animate")
            return {"CANCELLED"}
        try:
            items = _load_animations(scene, session)
            chosen = next((a for a in items if str(a["n"]) == scene.bg3mm_anim), None)
            if chosen is None:
                chosen = next((a for a in items if a.get("featured")), None)
            if chosen is None:
                self.report({"ERROR"}, "The game has no animations for this body")
                return {"CANCELLED"}
            url = "%s?token=%s&body=%s&id=%s" % (
                _api_url(session, "animation"), session["token"],
                urllib.parse.quote(_anim_body(scene, session)), urllib.parse.quote(chosen["id"]))
            with urllib.request.urlopen(url, timeout=600) as resp:
                glb = json.loads(resp.read().decode("utf-8"))["glb"]
        except urllib.error.HTTPError as exc:
            detail = exc.read().decode("utf-8", "replace")
            try:
                detail = json.loads(detail).get("error", detail)
            except ValueError:
                pass
            self.report({"ERROR"}, str(detail))
            return {"CANCELLED"}
        except (urllib.error.URLError, OSError, ValueError) as exc:
            self.report({"ERROR"}, "Could not reach BG3 Mod Maker (is the app still open?): %s" % exc)
            return {"CANCELLED"}

        if context.mode != "OBJECT":
            bpy.ops.object.mode_set(mode="OBJECT")
        stop_animation(context)
        # The game's animations are sampled 30 times a second; at another rate every key would fall
        # between two frames.
        scene.render.fps = 30
        scene.render.fps_base = 1.0
        before_objects = set(bpy.data.objects)
        before_actions = set(bpy.data.actions)
        try:
            bpy.ops.import_scene.gltf(filepath=glb, disable_bone_shape=True)
        except TypeError:
            bpy.ops.import_scene.gltf(filepath=glb)
        actions = [a for a in bpy.data.actions if a not in before_actions]
        _remove_objects([o for o in bpy.data.objects if o not in before_objects])
        if not actions:
            self.report({"ERROR"}, "That animation has no movement in it")
            return {"CANCELLED"}
        action = max(actions, key=lambda a: a.frame_range[1] - a.frame_range[0])
        for other in actions:
            if other is not action:
                bpy.data.actions.remove(other)
        action.name = ANIM_ACTION
        try:
            smooth_action(action)
        except Exception as exc:  # playback still works, only less smoothly
            print("BG3 Mod Maker: could not smooth the animation: %s" % exc)
        data = arm.animation_data_create()
        data.action = action
        try:  # Blender 4.4+: an action is used through one of its slots
            if getattr(action, "slots", None) and data.action_slot is None:
                data.action_slot = action.slots[0]
        except (AttributeError, TypeError, RuntimeError):
            pass
        start, end = action.frame_range
        scene.frame_start = int(start)
        scene.frame_end = max(int(end), int(start) + 1)
        physics.sync_cache(scene)
        scene.frame_set(int(start))
        screen = context.screen
        if screen is not None and not screen.is_animation_playing:
            try:
                bpy.ops.screen.animation_play()
            except RuntimeError:
                pass
        scene["bg3mm_anim_playing"] = chosen["label"]
        self.report({"INFO"}, "Playing %s" % chosen["label"])
        return {"FINISHED"}


class BG3MM_OT_anim_stop(bpy.types.Operator):
    bl_idname = "bg3mm.anim_stop"
    bl_label = "Stop"
    bl_description = "Stop the animation and put the body back in its rest pose"

    def execute(self, context):
        stop_animation(context)
        context.scene["bg3mm_anim_playing"] = ""
        return {"FINISHED"}


# --------------------------------------------------------------------------- cloth physics

class BG3MM_OT_physics_make(bpy.types.Operator):
    bl_idname = "bg3mm.physics_make"
    bl_label = "Make Physics Mesh"
    bl_description = ("Make the simple mesh the game simulates for the selected mesh: a copy with fewer faces, named "
                      "Physics_…, drawn as a wire. The selected mesh gets a Physics vertex group and follows it")
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        scene = context.scene
        if context.mode != "OBJECT":
            bpy.ops.object.mode_set(mode="OBJECT")
        if scene.get("bg3mm_anim_playing"):
            stop_animation(context)
            scene["bg3mm_anim_playing"] = ""
        physics.preview_off(scene)
        plain = [o for o in outfit_meshes(scene) if not physics.is_physics_mesh(o) and not o.name.endswith(OUTLINE_SUFFIX)]
        targets = [o for o in context.selected_objects if o in plain]
        if not targets and context.active_object in plain:
            targets = [context.active_object]
        if not targets:
            self.report({"ERROR"}, "Select the clothing mesh that should move")
            return {"CANCELLED"}
        made = [physics.make_physics_mesh(context, obj, scene.bg3mm_physics_detail, checks.bind_to_armature) for obj in targets]
        for o in context.view_layer.objects:
            o.select_set(False)
        made[-1].select_set(True)
        context.view_layer.objects.active = made[-1]
        self.report({"INFO"}, "%s made (%d faces). Now mark what is held: select those vertices and press Hold"
                    % (", ".join(o.name for o in made), sum(len(o.data.polygons) for o in made)))
        return {"FINISHED"}


_SPRING_ITEMS = []


def _spring_items(self, context):
    """The swinging parts of this session's private-part skeleton, for the drop-down."""
    r = springs.rig(read_session(context.scene))
    items = [(g["group"], g["label"], "Vertex group %s: the share of a vertex that swings with the game's %s bone" % (g["group"], g["bone"]))
             for g in (r["groups"] if r else [])] or [("NONE", "None", "")]
    # Blender keeps only a reference to these strings; they have to outlive the call.
    _SPRING_ITEMS[:] = items
    return _SPRING_ITEMS


def _spring_target(context):
    r = springs.rig(read_session(context.scene))
    name = context.scene.bg3mm_spring_group
    return (r, name) if r and name in springs.group_names(r) else (r, None)


class BG3MM_OT_spring_merge(bpy.types.Operator):
    bl_idname = "bg3mm.spring_merge"
    bl_label = "Merge Active Group In"
    bl_description = ("Add the weights of the active mesh's active vertex group (the one highlighted in its Vertex "
                      "Groups list) into the chosen physics group. Do it for each group the model came with that "
                      "belongs to that part")
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        r, target = _spring_target(context)
        obj = context.active_object
        if target is None:
            self.report({"ERROR"}, "This file has no private-part physics to set up")
            return {"CANCELLED"}
        if obj is None or not springs.is_private(obj):
            self.report({"ERROR"}, "Select the mesh named PrivatePart… first")
            return {"CANCELLED"}
        source = obj.vertex_groups.active
        if source is None:
            self.report({"ERROR"}, "Pick a vertex group in the mesh's Vertex Groups list first")
            return {"CANCELLED"}
        if source.name == target:
            self.report({"ERROR"}, "That is the physics group itself; pick the group to merge into it")
            return {"CANCELLED"}
        mode = context.mode
        if mode != "OBJECT":
            bpy.ops.object.mode_set(mode="OBJECT")
        source_name = source.name
        # A group that is one of the body's bones keeps holding the mesh on the body; only a spare group is removed.
        arm = find_armature(context.scene)
        is_bone = arm is not None and source_name in arm.data.bones
        count = springs.merge(obj, source_name, target, remove=context.scene.bg3mm_spring_remove and not is_bone)
        group = obj.vertex_groups.get(target)
        if group is not None:
            obj.vertex_groups.active_index = group.index
        if mode == "EDIT_MESH":
            bpy.ops.object.mode_set(mode="EDIT")
        elif mode == "PAINT_WEIGHT":
            bpy.ops.object.mode_set(mode="WEIGHT_PAINT")
        if count == 0:
            self.report({"WARNING"}, "%s has no weights to merge" % source_name)
            return {"CANCELLED"}
        self.report({"INFO"}, "%s merged into %s (%d vertices)" % (source_name, springs.label_of(r, target), count))
        return {"FINISHED"}


class BG3MM_OT_spring_assign(bpy.types.Operator):
    bl_idname = "bg3mm.spring_assign"
    bl_label = "Assign"
    bl_description = ("In Edit Mode: put the selected vertices of the private part in the chosen physics group "
                      "(Assign), or take them out of it (Remove)")
    bl_options = {"REGISTER", "UNDO"}

    value: FloatProperty(default=1.0, min=0.0, max=1.0)

    def execute(self, context):
        r, target = _spring_target(context)
        if target is None:
            self.report({"ERROR"}, "This file has no private-part physics to set up")
            return {"CANCELLED"}
        if context.mode != "EDIT_MESH":
            self.report({"ERROR"}, "Go into Edit Mode on the PrivatePart mesh and select the vertices first")
            return {"CANCELLED"}
        count = springs.assign(context, target, self.value)
        if count == 0:
            self.report({"WARNING"}, "No vertices of a PrivatePart mesh are selected")
            return {"CANCELLED"}
        self.report({"INFO"}, "%d vertices %s %s" % (count, "taken out of" if self.value <= 0.0 else "put in", springs.label_of(r, target)))
        return {"FINISHED"}


class BG3MM_OT_spring_paint(bpy.types.Operator):
    bl_idname = "bg3mm.spring_paint"
    bl_label = "Paint"
    bl_description = ("Weight-paint the chosen physics group on the active private-part mesh: red swings fully "
                      "with that part, blue stays with the body")
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        r, target = _spring_target(context)
        obj = context.active_object
        if target is None or obj is None or not springs.is_private(obj):
            self.report({"ERROR"}, "Select the mesh named PrivatePart… first")
            return {"CANCELLED"}
        if context.mode != "OBJECT":
            bpy.ops.object.mode_set(mode="OBJECT")
        group = springs.ensure(obj, target)
        obj.vertex_groups.active_index = group.index
        bpy.ops.object.mode_set(mode="WEIGHT_PAINT")
        return {"FINISHED"}


class BG3MM_OT_spring_from_game(bpy.types.Operator):
    bl_idname = "bg3mm.spring_from_game"
    bl_label = "Copy From Game's Piece"
    bl_description = ("Fill the physics groups of the PrivatePart meshes from the game's own piece: each vertex takes "
                      "the weights of the nearest part of it. A starting point for a shape close to the game's")
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        scene = context.scene
        r = springs.rig(read_session(scene))
        targets = springs.private_meshes(outfit_meshes(scene))
        if r is None or not targets:
            self.report({"ERROR"}, "There is no mesh named PrivatePart… to set up")
            return {"CANCELLED"}
        if context.mode != "OBJECT":
            bpy.ops.object.mode_set(mode="OBJECT")
        try:
            springs.copy_from_game(r, targets, _import_glb, _remove_objects)
        except Exception as exc:
            self.report({"ERROR"}, "Could not copy from the game's piece: %s" % exc)
            return {"CANCELLED"}
        self.report({"INFO"}, springs.describe(outfit_meshes(scene), r))
        return {"FINISHED"}


class BG3MM_OT_physics_weight(bpy.types.Operator):
    bl_idname = "bg3mm.physics_weight"
    bl_label = "Hold"
    bl_description = ("In Edit Mode: set how freely the selected vertices move. Hold keeps them on the body's animation "
                      "(a waistband, a collar); Free leaves them to the physics")
    bl_options = {"REGISTER", "UNDO"}

    value: FloatProperty(default=0.0, min=0.0, max=1.0)

    def execute(self, context):
        if context.mode != "EDIT_MESH":
            self.report({"ERROR"}, "Go into Edit Mode and select the vertices first")
            return {"CANCELLED"}
        count = physics.set_weight(context, self.value)
        if count == 0:
            self.report({"WARNING"}, "No vertices are selected")
            return {"CANCELLED"}
        self.report({"INFO"}, "%d vertices set to %s" % (count, "held" if self.value <= 0.0 else "free" if self.value >= 1.0 else "%.2f" % self.value))
        return {"FINISHED"}


class BG3MM_OT_physics_paint(bpy.types.Operator):
    bl_idname = "bg3mm.physics_paint"
    bl_label = "Paint"
    bl_description = ("Weight-paint the Physics group of the active mesh: blue (0) is held on the body, red (1) moves "
                      "freely, the colours between move a little")
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        obj = context.active_object
        if obj is None or obj.type != "MESH" or obj not in outfit_meshes(context.scene):
            self.report({"ERROR"}, "Select a clothing mesh or its physics mesh")
            return {"CANCELLED"}
        if context.mode != "OBJECT":
            bpy.ops.object.mode_set(mode="OBJECT")
        group = physics.ensure_group(obj)
        obj.vertex_groups.active_index = group.index
        bpy.ops.object.mode_set(mode="WEIGHT_PAINT")
        return {"FINISHED"}


class BG3MM_OT_physics_soften(bpy.types.Operator):
    bl_idname = "bg3mm.physics_soften"
    bl_label = "Soften"
    bl_description = ("Blend the Physics weights of the active mesh, so the cloth does not bend sharply where held "
                      "meets free (the game's own clothes have such a gradient)")
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        obj = context.active_object
        if obj is None or obj.type != "MESH" or physics.group_of(obj) is None:
            self.report({"ERROR"}, "Select a mesh that has a Physics group")
            return {"CANCELLED"}
        mode = context.mode
        if mode != "OBJECT":
            bpy.ops.object.mode_set(mode="OBJECT")
        group = physics.group_of(obj)
        held = [v.index for v in obj.data.vertices if all(not (ge.group == group.index and ge.weight > 0.0) for ge in v.groups)]
        obj.vertex_groups.active_index = group.index
        with context.temp_override(object=obj, active_object=obj, selected_objects=[obj]):
            bpy.ops.object.mode_set(mode="WEIGHT_PAINT")
            bpy.ops.object.vertex_group_smooth(group_select_mode="ACTIVE", factor=0.5, repeat=3)
            bpy.ops.object.mode_set(mode="OBJECT")
        # What was held stays held: only the free side fades towards it.
        if held:
            group.add(held, 0.0, "REPLACE")
        if mode == "EDIT_MESH":
            bpy.ops.object.mode_set(mode="EDIT")
        self.report({"INFO"}, "Physics weights of %s blended" % obj.name)
        return {"FINISHED"}


class BG3MM_OT_physics_preview(bpy.types.Operator):
    bl_idname = "bg3mm.physics_preview"
    bl_label = "Preview Physics"
    bl_description = ("Simulate the physics meshes with Blender's cloth and let the clothing follow, to watch under a "
                      "test animation. It shows what is held and what swings; the game's own motion differs")

    def execute(self, context):
        scene = context.scene
        if context.mode != "OBJECT":
            bpy.ops.object.mode_set(mode="OBJECT")
        if physics.preview_active(scene):
            physics.preview_off(scene)
            self.report({"INFO"}, "Physics preview off")
            return {"FINISHED"}
        if scene.get("bg3mm_anim_playing"):
            stop_animation(context)
            scene["bg3mm_anim_playing"] = ""
        scene.frame_set(scene.frame_start)
        notes = physics.preview_on(context, outfit_meshes(scene), body_meshes(scene))
        if not physics.preview_active(scene):
            self.report({"ERROR"}, " ".join(notes))
            return {"CANCELLED"}
        self.report({"WARNING"} if notes else {"INFO"}, " ".join(notes) or "Physics preview on: play a test animation to see it move")
        return {"FINISHED"}


class BG3MM_OT_move_to_body(bpy.types.Operator):
    bl_idname = "bg3mm.move_to_body"
    bl_label = "Move onto Body's Armature"
    bl_description = ("Keep the item in the shape it has now and hand it from the fitting armature "
                      "to the body's own armature (also done when sending)")
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        try:
            count = move_to_body_armature(context, find_armature(context.scene))
        except RuntimeError as exc:
            self.report({"ERROR"}, str(exc))
            return {"CANCELLED"}
        self.report({"INFO"}, "%d mesh(es) now on the body's armature" % count)
        return {"FINISHED"}


class BG3MM_OT_run_checks(bpy.types.Operator):
    bl_idname = "bg3mm.run_checks"
    bl_label = "Run Checks"
    bl_description = "Check mesh, materials, textures, armature and weights"

    def execute(self, context):
        if on_fit_rig(context.scene):
            self.report({"WARNING"}, "Still on the fitting armature: move the item onto the body's armature first (or just Send)")
            return {"CANCELLED"}
        results = checks.run_all(context.scene, outfit_meshes(context.scene), find_armature(context.scene))
        context.scene["bg3mm_results"] = json.dumps(results)
        errors = sum(1 for r in results if r["status"] == "error")
        if errors:
            self.report({"WARNING"}, "%d check(s) failed" % errors)
        else:
            self.report({"INFO"}, "All checks passed")
        return {"FINISHED"}


class BG3MM_OT_fix(bpy.types.Operator):
    bl_idname = "bg3mm.fix"
    bl_label = "Fix"
    bl_description = "Apply the automatic fix for this check"
    bl_options = {"REGISTER", "UNDO"}

    check: StringProperty()

    def execute(self, context):
        scene = context.scene
        arm = find_armature(scene)
        message = checks.apply_fix(context, self.check, outfit_meshes(scene), arm)
        bpy.ops.bg3mm.run_checks()
        self.report({"INFO"}, message)
        return {"FINISHED"}


class BG3MM_OT_set_piece(bpy.types.Operator):
    bl_idname = "bg3mm.set_piece"
    bl_label = "Selected to This Piece"
    bl_description = "Make the selected meshes part of this piece of the set: they are sent back with it"
    bl_options = {"REGISTER", "UNDO"}

    piece: StringProperty(default="")

    def execute(self, context):
        scene = context.scene
        session = read_session(scene)
        part = next((p for p in set_parts(session) if p.get("itemId") == self.piece), None)
        name = part.get("name", "Piece") if part else (session or {}).get("itemName", "Item")
        coll = _piece_collection(scene, name)
        moved = 0
        for obj in context.selected_objects:
            if obj.type != "MESH" or obj.get(ROLE_PROP) in ("body", "weapon", "wear", "ref"):
                continue
            if part:
                obj[PIECE_PROP] = part["itemId"]
            elif PIECE_PROP in obj:
                del obj[PIECE_PROP]
            _to_collection(obj, coll)
            moved += 1
        if moved == 0:
            self.report({"ERROR"}, "Select the meshes that belong to %s first." % name)
            return {"CANCELLED"}
        self.report({"INFO"}, "%d mesh(es) now belong to %s" % (moved, name))
        return {"FINISHED"}


class BG3MM_OT_send(bpy.types.Operator):
    bl_idname = "bg3mm.send"
    bl_label = "Send Back to Mod Maker"
    bl_description = "Validate, export the clothing mesh and hand it to BG3 Mod Maker"

    force: BoolProperty(default=False)

    def execute(self, context):
        scene = context.scene
        session = read_session(scene)
        if session is None:
            self.report({"ERROR"}, "This file is not linked to a BG3 Mod Maker item. Launch Blender from the app.")
            return {"CANCELLED"}

        arm = find_armature(scene)
        if scene.get("bg3mm_anim_playing"):
            stop_animation(context)
            scene["bg3mm_anim_playing"] = ""
        # An item fitted on another body's armature is handed to this body's own first.
        try:
            move_to_body_armature(context, arm)
        except RuntimeError as exc:
            self.report({"ERROR"}, str(exc))
            return {"CANCELLED"}
        # The preview's modifiers would be baked into the export; a hidden physics mesh would be left out.
        if physics.preview_active(scene):
            physics.preview_off(scene)
        physics.reveal(scene)
        meshes = outfit_meshes(scene)
        if session.get("kind") == "body" and not scene.get(BODY_KEY_PROP):
            self.report({"ERROR"}, "Import your avatar and press Convert to BG3 Body first.")
            return {"CANCELLED"}
        # The blood & dirt preview rewires base colour; the export must see the real material.
        had_wear = wear.is_active(meshes)
        if had_wear:
            wear.remove(meshes)
        if session.get("kind") != "body":
            if set_parts(session):
                return self._send_set(context, scene, session, arm, meshes, had_wear)
            if any(m.get(PIECE_PROP) for m in meshes):
                self._restore_wear(scene, had_wear)
                self.report({"ERROR"}, "This file holds several pieces of a set. Open it from the app with 'Open the set in Blender'.")
                return {"CANCELLED"}
        results = checks.run_all(scene, meshes, arm)
        scene["bg3mm_results"] = json.dumps(results)
        if any(r["status"] == "error" for r in results):
            self._restore_wear(scene, had_wear)
            self.report({"ERROR"}, "Fix the failed checks first (see the BG3 Mod Maker panel)")
            return {"CANCELLED"}

        out_path = session["outGlb"]
        os.makedirs(os.path.dirname(out_path), exist_ok=True)
        try:
            checks.export_glb(context, meshes, arm, out_path)
        except Exception as exc:  # exporter failures are reported, not swallowed
            self._restore_wear(scene, had_wear)
            self.report({"ERROR"}, "Export failed: %s" % exc)
            return {"CANCELLED"}
        self._restore_wear(scene, had_wear)

        # Private parts painted with physics groups go out a second time, on the game's swinging skeleton.
        private_rig = None
        spring_rig = springs.rig(session) if session.get("kind") == "body" else None
        if spring_rig is not None:
            try:
                if springs.export(context, spring_rig, meshes, arm, os.path.join(os.path.dirname(out_path), "private.glb"),
                                  _import_glb, _remove_objects, checks.export_glb, checks.limit_and_normalize):
                    private_rig = spring_rig.get("visualId")
            except Exception as exc:  # the piece then simply follows the hips
                print("BG3 Mod Maker: could not export the private part for physics: %s" % exc)

        if bpy.data.filepath:
            bpy.ops.wm.save_mainfile()

        if session.get("kind") == "body":
            try:
                sync_areas(context, scene, session)
            except Exception as exc:  # the app then marks the areas itself
                print("BG3 Mod Maker: could not read the area groups: %s" % exc)
        payload = {
            "token": session["token"],
            "glbPath": out_path,
            "meshNames": [m.name for m in meshes],
            "validation": results,
            "bodyKey": scene.get(BODY_KEY_PROP),
            "joints": self._joints(scene, arm, session),
            "hairRig": scene.get("bg3mm_hair_rig"),
            "regions": collect_areas(scene) if session.get("kind") == "body" else None,
            "cloth": physics.collect(meshes) or None,
            "physics": physgroups.settings(scene, meshes) or None,
            "privateRig": private_rig,
        }
        try:
            req = urllib.request.Request(
                session["submitUrl"],
                data=json.dumps(payload).encode("utf-8"),
                headers={"Content-Type": "application/json"},
                method="POST",
            )
            with urllib.request.urlopen(req, timeout=120) as resp:
                body = json.loads(resp.read().decode("utf-8") or "{}")
        except urllib.error.HTTPError as exc:
            detail = exc.read().decode("utf-8", "replace")
            try:
                detail = json.loads(detail).get("error", detail)
            except ValueError:
                pass
            self.report({"ERROR"}, "Mod Maker rejected the mesh: %s" % detail)
            return {"CANCELLED"}
        except (urllib.error.URLError, OSError) as exc:
            self.report({"ERROR"}, "Could not reach BG3 Mod Maker (is the app still open?): %s" % exc)
            return {"CANCELLED"}

        scene["bg3mm_last_sent"] = body.get("message", "Sent")
        self.report({"INFO"}, "Sent to BG3 Mod Maker")
        return {"FINISHED"}

    def _send_set(self, context, scene, session, arm, meshes, had_wear):
        """A set: every piece is checked, exported and handed to its own item."""
        groups = [g for g in piece_meshes(session, meshes) if g[2]]
        if not groups:
            self._restore_wear(scene, had_wear)
            self.report({"ERROR"}, "There is no mesh to send.")
            return {"CANCELLED"}
        checked = []
        failed = []
        for part, name, group in groups:
            results = checks.run_all(scene, group, arm)
            checked.append(results)
            if any(r["status"] == "error" for r in results):
                failed.append(name)
        scene["bg3mm_results"] = json.dumps([r for results in checked for r in results])
        if failed:
            self._restore_wear(scene, had_wear)
            self.report({"ERROR"}, "Fix the failed checks first (see the BG3 Mod Maker panel): %s" % ", ".join(failed))
            return {"CANCELLED"}
        try:
            for part, name, group in groups:
                out_path = (part or session)["outGlb"]
                os.makedirs(os.path.dirname(out_path), exist_ok=True)
                checks.export_glb(context, group, arm, out_path)
        except Exception as exc:
            self._restore_wear(scene, had_wear)
            self.report({"ERROR"}, "Export failed: %s" % exc)
            return {"CANCELLED"}
        self._restore_wear(scene, had_wear)
        if bpy.data.filepath:
            bpy.ops.wm.save_mainfile()

        sent = []
        for (part, name, group), results in zip(groups, checked):
            payload = {
                "token": (part or session)["token"],
                "glbPath": (part or session)["outGlb"],
                "meshNames": [m.name for m in group],
                "validation": results,
                "bodyKey": scene.get(BODY_KEY_PROP),
                "joints": None,
                "hairRig": scene.get("bg3mm_hair_rig") if part is None else None,
                "regions": None,
                "cloth": physics.collect(group) or None,
                "physics": physgroups.settings(scene, group) or None,
                "privateRig": None,
            }
            try:
                req = urllib.request.Request(
                    session["submitUrl"],
                    data=json.dumps(payload).encode("utf-8"),
                    headers={"Content-Type": "application/json"},
                    method="POST",
                )
                with urllib.request.urlopen(req, timeout=300) as resp:
                    json.loads(resp.read().decode("utf-8") or "{}")
                sent.append(name)
            except urllib.error.HTTPError as exc:
                detail = exc.read().decode("utf-8", "replace")
                try:
                    detail = json.loads(detail).get("error", detail)
                except ValueError:
                    pass
                self.report({"ERROR"}, "Mod Maker rejected %s: %s (sent before it: %s)" % (name, detail, ", ".join(sent) or "none"))
                return {"CANCELLED"}
            except (urllib.error.URLError, OSError) as exc:
                self.report({"ERROR"}, "Could not reach BG3 Mod Maker (is the app still open?): %s" % exc)
                return {"CANCELLED"}
        scene["bg3mm_last_sent"] = "Sent %d pieces: %s" % (len(sent), ", ".join(sent))
        self.report({"INFO"}, "Sent %d pieces to BG3 Mod Maker" % len(sent))
        return {"FINISHED"}

    @staticmethod
    def _joints(scene, arm, session):
        """Joint positions of a body that keeps its own proportions, plus any weapon markers that were moved."""
        joints = json.loads(scene["bg3mm_joints"]) if scene.get("bg3mm_joints") else {}
        if session.get("kind") == "body":
            joints.update(collect_attach(scene, arm))
        return joints or None

    @staticmethod
    def _restore_wear(scene, had_wear):
        if not had_wear:
            return
        session = read_session(scene) or {}
        try:
            wear.apply(outfit_meshes(scene), session.get("splatterPng"), scene.bg3mm_blood, scene.bg3mm_dirt)
        except RuntimeError:
            pass  # the preview simply stays off


# --------------------------------------------------------------------------- panel

ICONS = {"ok": "CHECKMARK", "warning": "ERROR", "error": "CANCEL"}


class BG3MM_PT_panel(bpy.types.Panel):
    bl_label = "BG3 Mod Maker"
    bl_idname = "BG3MM_PT_panel"
    bl_space_type = "VIEW_3D"
    bl_region_type = "UI"
    bl_category = "BG3 Mod Maker"

    def draw(self, context):
        layout = self.layout
        scene = context.scene
        session = read_session(scene)

        box = layout.box()
        if session is None:
            box.label(text="Not linked to a mod item", icon="INFO")
            box.label(text="Launch Blender from BG3 Mod Maker.")
            return
        if prop.is_prop(session):
            prop.draw(layout, scene, session, ICONS, _wrap)
            gamemodels.draw(layout, scene)
            return
        box.label(text=session.get("itemName", "Item"), icon="MOD_CLOTH")
        box.label(text="Mod: %s" % session.get("projectName", ""))
        is_body = session.get("kind") == "body"
        if is_body:
            box.label(text="Base: %s" % (scene.get(BODY_LABEL_PROP) or "chosen on convert"))
        else:
            box.label(text="Body: %s" % session.get("bodyLabel", ""))
        if session.get("seedLabel"):
            box.label(text="Started from %s" % session["seedLabel"], icon="INFO")
        if set_parts(session) and not is_body:
            pieces = layout.box()
            pieces.label(text="Set: each piece is sent to its own item", icon="OUTLINER_COLLECTION")
            for part, name, group in piece_meshes(session, outfit_meshes(scene)):
                row = pieces.row(align=True)
                row.label(text="%s (%d)" % (name, len(group)))
                op = row.operator(BG3MM_OT_set_piece.bl_idname, text="Selected here", icon="FORWARD")
                op.piece = part.get("itemId", "") if part else ""

        # The panel is split into tabs; what is sent last (check, send) stays below all of them.
        row = layout.row(align=True)
        row.prop(scene, "bg3mm_tab", expand=True)
        tab = scene.bg3mm_tab
        converted = bool(scene.get("bg3mm_convert_info"))

        if tab == "MODEL":
            gamemodels.draw(layout, scene)
            col = layout.column(align=True)
            if is_body:
                col.label(text="1. Avatar")
                col.operator(BG3MM_OT_import_avatar.bl_idname, icon="IMPORT")
                col.prop(scene, "bg3mm_base", text="Base")
                col.prop(scene, "bg3mm_keep_proportions")
                row = col.row()
                row.scale_y = 1.3
                row.operator(BG3MM_OT_convert_avatar.bl_idname, icon="ARMATURE_DATA")
                info = scene.get("bg3mm_convert_info")
                if info:
                    for line in _wrap(str(info), 44):
                        sub = col.row()
                        sub.scale_y = 0.7
                        sub.label(text=line)
                    col.operator(BG3MM_OT_toggle_base.bl_idname, icon="HIDE_OFF")
            else:
                col.label(text="1. Fit")
                col.operator(BG3MM_OT_import_outfit.bl_idname, icon="IMPORT")
                if scene.get("bg3mm_outfit_info"):
                    for line in _wrap(str(scene["bg3mm_outfit_info"]), 44):
                        sub = col.row()
                        sub.scale_y = 0.7
                        sub.label(text=line)
                if on_fit_rig(scene):
                    tip = layout.box()
                    for line in _wrap("The item is on a copy of the armature it was made for. Scale and pose the "
                                      "“Fitting armature” (and sculpt) until it fits. Sending moves it onto "
                                      "this body's armature.", 44):
                        sub = tip.row()
                        sub.scale_y = 0.7
                        sub.label(text=line)
                    tip.operator(BG3MM_OT_move_to_body.bl_idname, icon="ARMATURE_DATA")

        elif tab == "RIG":
            col = layout.column(align=True)
            if is_body:
                if converted:
                    col.operator(BG3MM_OT_base_weights.bl_idname, icon="MOD_DATA_TRANSFER")
                    col.separator()
                    col.label(text="Weapons")
                    markers = attach_markers(scene)
                    shown = bool(markers) and all(not m.hide_get() for m in markers)
                    col.operator(BG3MM_OT_attach_show.bl_idname, icon="HIDE_OFF" if shown else "HIDE_ON", depress=shown)
                    col.prop(scene, "bg3mm_attach_weapons")
                    col.prop(scene, "bg3mm_attach_mirror")
                    if markers:
                        col.operator(BG3MM_OT_attach_reset.bl_idname, icon="LOOP_BACK")
                        moved = len(collect_attach(scene, find_armature(scene)))
                        sub = col.row()
                        sub.scale_y = 0.7
                        sub.label(text="%d moved; sent with the body." % moved if moved else "Move or rotate a marker to change it.")
                    col.separator()
                    col.label(text="Body areas (hidden under clothes)")
                    col.operator(BG3MM_OT_areas_mark.bl_idname, icon="GROUP_VCOL")
                    if area_meshes(scene):
                        shown = bool(scene.get("bg3mm_areas_shown"))
                        col.operator(BG3MM_OT_areas_view.bl_idname, icon="HIDE_OFF" if shown else "HIDE_ON", depress=shown)
                        col.prop(scene, "bg3mm_area", text="")
                        row = col.row(align=True)
                        row.operator(BG3MM_OT_area_assign.bl_idname, icon="CHECKMARK")
                        row.operator(BG3MM_OT_area_select.bl_idname, icon="RESTRICT_SELECT_OFF")
                    else:
                        sub = col.row()
                        sub.scale_y = 0.7
                        sub.label(text="Not marked: the app marks them itself.")
                    doubled = sum(int(o.get("bg3mm_area_doubled") or 0) for o in area_meshes(scene))
                    if doubled:
                        for line in _wrap("%d vertices are in two area groups at once; the one you added them to is used." % doubled, 44):
                            sub = col.row()
                            sub.scale_y = 0.7
                            sub.label(text=line, icon="INFO")
                    for line in _wrap("Areas are vertex groups named like feet_Hidden or Torso_Hidden: "
                                      "weight a vertex 1 to put it in that area.", 44):
                        sub = col.row()
                        sub.scale_y = 0.7
                        sub.label(text=line)
                    col.separator()
                    col.operator(BG3MM_OT_transfer_weights.bl_idname, icon="MOD_DATA_TRANSFER")
                else:
                    col.label(text="Convert the avatar first (Model tab).", icon="INFO")
            else:
                col.operator(BG3MM_OT_bind.bl_idname, icon="ARMATURE_DATA")
                col.operator(BG3MM_OT_transfer_weights.bl_idname, icon="MOD_DATA_TRANSFER")
                if session.get("hiddenAreas"):
                    cut = covered_shown(scene)
                    col.operator(BG3MM_OT_toggle_covered.bl_idname, icon="HIDE_ON" if cut else "HIDE_OFF", depress=cut)
                if session.get("kind") in {"helmet", "hair"}:
                    col.label(text="Hair and helmets move with the head:", icon="INFO")
                col.operator(BG3MM_OT_head_weights.bl_idname, icon="BONE_DATA")

            col = layout.column(align=True)
            col.label(text="Symmetrize (keeps weights)")
            row = col.row(align=True)
            row.operator(BG3MM_OT_symmetrize.bl_idname, text="-X to +X", icon="MOD_MIRROR").direction = "NEGATIVE_X"
            row.operator(BG3MM_OT_symmetrize.bl_idname, text="+X to -X").direction = "POSITIVE_X"

        elif tab == "PHYSICS":
            col = layout.column(align=True)
            col.label(text="Physics (cloth that moves)")
            col.prop(scene, "bg3mm_physics_detail", slider=True)
            col.operator(BG3MM_OT_physics_make.bl_idname, icon="MOD_CLOTH")
            row = col.row(align=True)
            row.operator(BG3MM_OT_physics_weight.bl_idname, text="Hold", icon="PINNED").value = 0.0
            row.operator(BG3MM_OT_physics_weight.bl_idname, text="Free", icon="UNPINNED").value = 1.0
            row = col.row(align=True)
            row.operator(BG3MM_OT_physics_paint.bl_idname, icon="WPAINT_HLT")
            row.operator(BG3MM_OT_physics_soften.bl_idname, icon="MOD_SMOOTH")
            previewing = physics.preview_active(scene)
            col.operator(BG3MM_OT_physics_preview.bl_idname, icon="HIDE_OFF" if previewing else "HIDE_ON", depress=previewing)
            for line in _wrap(physics.describe(outfit_meshes(scene)) + " A mesh named Physics… is simulated and never "
                              "drawn; the Physics vertex group says how freely a vertex moves (0 held, 1 free).", 44):
                sub = col.row()
                sub.scale_y = 0.7
                sub.label(text=line)
            physgroups.draw(col, context)

            spring_rig = springs.rig(session) if is_body else None
            if spring_rig is not None:
                col = layout.column(align=True)
                col.label(text="Private parts physics")
                col.prop(scene, "bg3mm_spring_group", text="Part")
                col.operator(BG3MM_OT_spring_merge.bl_idname, icon="AUTOMERGE_ON")
                col.prop(scene, "bg3mm_spring_remove")
                row = col.row(align=True)
                row.operator(BG3MM_OT_spring_assign.bl_idname, text="Assign", icon="ADD").value = 1.0
                row.operator(BG3MM_OT_spring_assign.bl_idname, text="Remove", icon="REMOVE").value = 0.0
                row.operator(BG3MM_OT_spring_paint.bl_idname, icon="WPAINT_HLT")
                col.operator(BG3MM_OT_spring_from_game.bl_idname, icon="IMPORT")
                for line in _wrap(springs.describe(outfit_meshes(scene), spring_rig) + " A weight in a physics group is the "
                                  "share of the vertex that swings with that part; the rest stays on the body.", 44):
                    sub = col.row()
                    sub.scale_y = 0.7
                    sub.label(text=line)

        else:
            if find_armature(scene) is not None:
                col = layout.column(align=True)
                col.label(text="Test in motion")
                if not _ANIMS["items"]:
                    col.operator(BG3MM_OT_anim_list.bl_idname, icon="ANIM")
                else:
                    col.prop(scene, "bg3mm_anim_filter", text="", icon="VIEWZOOM")
                    col.prop(scene, "bg3mm_anim", text="")
                    row = col.row(align=True)
                    row.operator(BG3MM_OT_anim_play.bl_idname, icon="PLAY")
                    row.operator(BG3MM_OT_anim_stop.bl_idname, icon="SNAP_FACE")
                    playing = scene.get("bg3mm_anim_playing")
                    if playing:
                        sub = col.row()
                        sub.scale_y = 0.7
                        sub.label(text="Playing: %s" % str(playing).replace("_", " "))

            col = layout.column(align=True)
            col.label(text="Outline (anime look)")
            col.prop(scene, "bg3mm_outline_mm")
            row = col.row(align=True)
            row.operator(BG3MM_OT_outline_add.bl_idname, icon="MOD_SOLIDIFY")
            if outline_meshes(scene):
                row.operator(BG3MM_OT_outline_remove.bl_idname, text="Remove")

            col = layout.column(align=True)
            col.label(text="Preview")
            active = wear.is_active(outfit_meshes(scene))
            col.operator(BG3MM_OT_toggle_wear.bl_idname, icon="HIDE_OFF" if active else "HIDE_ON", depress=active)
            if active:
                col.prop(scene, "bg3mm_blood", slider=True)
                col.prop(scene, "bg3mm_dirt", slider=True)

        col = layout.column(align=True)
        col.label(text="2. Check")
        col.operator(BG3MM_OT_run_checks.bl_idname, icon="VIEWZOOM")

        raw = scene.get("bg3mm_results")
        if raw:
            try:
                results = json.loads(raw)
            except ValueError:
                results = []
            box = layout.box()
            for r in results:
                row = box.row()
                row.label(text=r["label"], icon=ICONS.get(r["status"], "DOT"))
                if r.get("fix") and r["status"] != "ok":
                    op = row.operator(BG3MM_OT_fix.bl_idname, text="Fix")
                    op.check = r["check"]
                if r.get("message") and r["status"] != "ok":
                    for line in _wrap(r["message"], 44):
                        sub = box.row()
                        sub.scale_y = 0.7
                        sub.label(text="    " + line)

        col = layout.column(align=True)
        col.label(text="3. Send")
        row = col.row()
        row.scale_y = 1.6
        row.operator(BG3MM_OT_send.bl_idname, icon="EXPORT")
        last = scene.get("bg3mm_last_sent")
        if last:
            col.label(text=str(last), icon="CHECKMARK")


def _wrap(text, width):
    words, lines, cur = text.split(), [], ""
    for w in words:
        if len(cur) + len(w) + 1 > width and cur:
            lines.append(cur)
            cur = w
        else:
            cur = (cur + " " + w).strip()
    if cur:
        lines.append(cur)
    return lines


CLASSES = (
    BG3MM_OT_bind,
    BG3MM_OT_transfer_weights,
    BG3MM_OT_head_weights,
    BG3MM_OT_import_avatar,
    BG3MM_OT_import_outfit,
    BG3MM_OT_convert_avatar,
    BG3MM_OT_toggle_base,
    BG3MM_OT_toggle_wear,
    BG3MM_OT_symmetrize,
    BG3MM_OT_base_weights,
    BG3MM_OT_outline_add,
    BG3MM_OT_outline_remove,
    BG3MM_OT_attach_show,
    BG3MM_OT_attach_reset,
    BG3MM_OT_toggle_covered,
    BG3MM_OT_areas_mark,
    BG3MM_OT_area_assign,
    BG3MM_OT_area_select,
    BG3MM_OT_areas_view,
    BG3MM_OT_anim_list,
    BG3MM_OT_anim_play,
    BG3MM_OT_anim_stop,
    BG3MM_OT_physics_make,
    BG3MM_OT_physics_weight,
    BG3MM_OT_physics_paint,
    BG3MM_OT_physics_soften,
    BG3MM_OT_physics_preview,
    BG3MM_OT_spring_merge,
    BG3MM_OT_spring_assign,
    BG3MM_OT_spring_paint,
    BG3MM_OT_spring_from_game,
    BG3MM_OT_move_to_body,
    BG3MM_OT_run_checks,
    BG3MM_OT_fix,
    BG3MM_OT_set_piece,
    BG3MM_OT_send,
    BG3MM_PT_panel,
) + prop.CLASSES + gamemodels.CLASSES


def register():
    for cls in CLASSES:
        bpy.utils.register_class(cls)
    gamemodels.register_props()
    physgroups.register()
    bpy.types.Scene.bg3mm_tab = EnumProperty(
        name="Tab",
        items=[
            ("MODEL", "Model", "Bring the model in and fit or convert it"),
            ("RIG", "Rig", "Weights, weapon places, body areas"),
            ("PHYSICS", "Physics", "Parts that move on their own"),
            ("LOOK", "Look", "Try it in motion, outline, wear"),
        ],
        default="MODEL")
    bpy.types.Scene.bg3mm_blood = FloatProperty(
        name="Blood", description="How bloodied the character is in the preview",
        min=0.0, max=1.0, default=0.6, update=_wear_amounts_changed)
    bpy.types.Scene.bg3mm_dirt = FloatProperty(
        name="Dirt", description="How dirty the character is in the preview",
        min=0.0, max=1.0, default=0.4, update=_wear_amounts_changed)


    bpy.types.Scene.bg3mm_keep_proportions = BoolProperty(
        name="Keep my proportions",
        description=(
            "Keep the avatar's own limb lengths: the race gets a skeleton of its own that stock animations drive. "
            "Off: stretch the avatar so its joints sit on the stock skeleton"),
        default=True)
    bpy.types.Scene.bg3mm_base = EnumProperty(
        name="Base body", description="Which BG3 body gives the skeleton and animations", items=_base_enum)
    bpy.types.Scene.bg3mm_outline_mm = FloatProperty(
        name="Thickness (mm)", description="How far the outline stands out from the surface, in millimetres",
        min=0.2, max=30.0, default=2.0)
    bpy.types.Scene.bg3mm_physics_detail = FloatProperty(
        name="Detail", description="How much of the mesh's detail the physics mesh keeps. The game's own are about a fifth to a quarter of the drawn mesh",
        min=0.02, max=1.0, default=0.25, subtype="FACTOR")
    bpy.types.Scene.bg3mm_attach_mirror = BoolProperty(
        name="Mirror left and right", description="Moving or turning a hand, hip or back marker does the same, mirrored, to its partner on the other side. Select both markers of a pair to move them independently",
        default=True)
    if _attach_mirror_handler not in bpy.app.handlers.depsgraph_update_post:
        bpy.app.handlers.depsgraph_update_post.append(_attach_mirror_handler)
    bpy.types.Scene.bg3mm_attach_weapons = BoolProperty(
        name="Real weapons", description="Show one of the game's own weapons on the marker that is selected (sword in hand, bow or shield on the back…), to see how a weapon will sit there. Select several markers to see several",
        default=True, update=_attach_weapons_changed)
    bpy.types.Scene.bg3mm_spring_group = EnumProperty(
        name="Part", description="Which swinging part of the private parts the buttons below work on", items=_spring_items)
    bpy.types.Scene.bg3mm_spring_remove = BoolProperty(
        name="Remove the merged group", description="After merging, delete the group that was merged in (a group that is one of the body's bones is always kept)",
        default=False)
    bpy.types.Scene.bg3mm_area = EnumProperty(
        name="Body area", description="The area to assign the selected vertices to, or to select", items=_area_items)
    bpy.types.Scene.bg3mm_anim_filter = StringProperty(
        name="Find", description="Words to look for in the animation names, e.g. \"melee\", \"bow shoot\", \"cast\". Empty shows a short everyday list",
        default="")
    bpy.types.Scene.bg3mm_anim = EnumProperty(
        name="Animation", description="A game animation to play on the body", items=_anim_items)


def unregister():
    physgroups.unregister()
    if hasattr(bpy.types.Scene, "bg3mm_tab"):
        del bpy.types.Scene.bg3mm_tab
    gamemodels.unregister_props()
    del bpy.types.Scene.bg3mm_base
    del bpy.types.Scene.bg3mm_anim
    del bpy.types.Scene.bg3mm_area
    del bpy.types.Scene.bg3mm_physics_detail
    del bpy.types.Scene.bg3mm_spring_group
    del bpy.types.Scene.bg3mm_attach_weapons
    del bpy.types.Scene.bg3mm_attach_mirror
    if _attach_mirror_handler in bpy.app.handlers.depsgraph_update_post:
        bpy.app.handlers.depsgraph_update_post.remove(_attach_mirror_handler)
    del bpy.types.Scene.bg3mm_spring_remove
    del bpy.types.Scene.bg3mm_outline_mm
    del bpy.types.Scene.bg3mm_anim_filter
    del bpy.types.Scene.bg3mm_keep_proportions
    del bpy.types.Scene.bg3mm_blood
    del bpy.types.Scene.bg3mm_dirt
    for cls in reversed(CLASSES):
        bpy.utils.unregister_class(cls)
