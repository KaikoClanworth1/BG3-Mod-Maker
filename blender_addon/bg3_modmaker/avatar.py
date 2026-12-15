"""Convert a humanoid avatar (Unity / VRChat, VRM, Mixamo, MMD-style names) to a BG3 body.

The avatar keeps its mesh and materials. Its skeleton is replaced by a BG3 body skeleton:

  * every avatar bone that has a BG3 counterpart is matched by name and hierarchy;
  * the mesh is re-posed so each matched joint sits exactly on the BG3 joint (BG3 bodies rest in
    an A-pose with their own proportions; game animations move the BG3 joints, so the mesh has
    to bend where they are);
  * weights of matched bones move to the BG3 bone, weights of everything else (hair, ears,
    tails, skirts...) are folded into the nearest matched parent;
  * BG3 bones with no counterpart simply stay in the skeleton without weights.
"""

import re

import bpy
import numpy as np
from mathutils import Matrix, Vector

AVATAR_PROP = "bg3mm_avatar"

FINGERS = ("Thumb", "Index", "Middle", "Ring", "Pinky")
# BG3 finger chains: index, middle and thumb have three joints; ring and pinky have a metacarpal (0) too.
BG3_FINGER = {"Thumb": "ThumbFinger", "Index": "IndexFinger", "Middle": "MiddleFinger", "Ring": "RingFinger", "Pinky": "PinkyFinger"}

_SIDE_L = {"l", "left", "hidari"}
_SIDE_R = {"r", "right", "migi"}
_NOISE = {"j", "bip", "bip01", "bip001", "mixamorig", "def", "bone", "armature", "c", "center", "centre", "valvebiped", "jnt", "joint"}

_LIMB_KEYS = {
    "shoulder": ("shoulder", "clavicle", "collar", "collarbone"),
    "upperarm": ("upperarm", "uparm", "arm", "bicep"),
    "lowerarm": ("lowerarm", "forearm", "elbow", "lowarm"),
    "hand": ("hand", "wrist"),
    "upperleg": ("upperleg", "upleg", "thigh", "leg", "femur"),
    "lowerleg": ("lowerleg", "lowleg", "calf", "shin", "knee", "leg"),
    "foot": ("foot", "ankle"),
    "toes": ("toes", "toe", "toebase", "ball"),
}
_FINGER_KEYS = {
    "Thumb": ("thumb",),
    "Index": ("index", "indexfinger", "pointer", "fore"),
    "Middle": ("middle", "middlefinger", "mid"),
    "Ring": ("ring", "ringfinger"),
    "Pinky": ("pinky", "pinkyfinger", "little", "littlefinger", "pinkie"),
}


def _tokens(name):
    """Split a bone name into lower-case words: separators, camelCase and letter/digit borders."""
    name = name.split(":")[-1]
    name = name.replace("左", " left ").replace("右", " right ")
    name = re.sub(r"([a-z])([A-Z])", r"\1 \2", name)
    name = re.sub(r"([A-Za-z])(\d)", r"\1 \2", name)
    name = re.sub(r"(\d)([A-Za-z])", r"\1 \2", name)
    return [t for t in re.split(r"[^A-Za-z0-9]+", name.lower()) if t]


def _classify(name):
    """(side, key) where side is 'L', 'R' or '' and key is the name without side and filler words."""
    toks = _tokens(name)
    side = ""
    rest = []
    for t in toks:
        if t in _SIDE_L and not side:
            side = "L"
        elif t in _SIDE_R and not side:
            side = "R"
        elif t in _NOISE:
            continue
        else:
            rest.append(t)
    # "LeftArm" style names split fine; "lArm" / "ArmL" style ones carry the side glued on.
    if not side and rest:
        joined = "".join(rest)
        for prefix, s in (("left", "L"), ("right", "R")):
            if joined.startswith(prefix) and len(joined) > len(prefix):
                side = s
                rest = [joined[len(prefix):]]
    return side, "".join(t for t in rest if not t.isdigit()), [int(t) for t in rest if t.isdigit()]


def _depth(bone):
    d = 0
    while bone.parent is not None:
        bone = bone.parent
        d += 1
    return d


def _is_descendant(bone, ancestor):
    while bone is not None:
        if bone == ancestor:
            return True
        bone = bone.parent
    return False


def map_bones(arm):
    """Avatar bone name -> BG3 bone name, for every bone that has a counterpart."""
    bones = list(arm.data.bones)
    info = {b.name: _classify(b.name) for b in bones}
    mapping = {}

    def find(side, keys, under=None, exclude=()):
        hits = [b for b in bones
                if info[b.name][0] == side and info[b.name][1] in keys and b.name not in exclude
                and (under is None or _is_descendant(b, under))]
        return min(hits, key=_depth) if hits else None

    hips = find("", ("hips", "hip", "pelvis", "waist")) or find("", ("root",))
    head = find("", ("head",))
    if hips is None or head is None:
        raise RuntimeError(
            "This does not look like a humanoid skeleton: no %s bone was found. "
            "Rename the bones to Unity humanoid names (Hips, Spine, Chest, Neck, Head...) and try again."
            % ("hips" if hips is None else "head"))
    if not _is_descendant(head, hips):
        raise RuntimeError("The head bone is not connected to the hips through the spine.")

    mapping[hips.name] = "Root_M"
    mapping[head.name] = "Head_M"
    chain = []
    b = head.parent
    while b is not None and b != hips:
        chain.append(b)
        b = b.parent
    chain.reverse()
    necks = [c for c in chain if "neck" in info[c.name][1]]
    spine = [c for c in chain if c not in necks]
    if necks:
        mapping[necks[0].name] = "Neck_M"
    if len(spine) == 1:
        mapping[spine[0].name] = "Spine2_M"
    elif len(spine) == 2:
        mapping[spine[0].name] = "Spine1_M"
        mapping[spine[1].name] = "Chest_M"
    elif len(spine) >= 3:
        mapping[spine[0].name] = "Spine1_M"
        mapping[spine[1].name] = "Spine2_M"
        mapping[spine[-1].name] = "Chest_M"

    for side in ("L", "R"):
        shoulder = find(side, _LIMB_KEYS["shoulder"], hips)
        upper = find(side, _LIMB_KEYS["upperarm"], shoulder or hips, exclude=[shoulder.name] if shoulder else ())
        lower = find(side, _LIMB_KEYS["lowerarm"], upper, exclude=[upper.name]) if upper else None
        hand = find(side, _LIMB_KEYS["hand"], lower or upper) if upper else None
        if upper is not None and shoulder is None:
            # Some rigs call the collar bone "shoulder" and others have none at all.
            pass
        for bone, target in ((shoulder, "Scapula"), (upper, "Shoulder"), (lower, "Elbow"), (hand, "Wrist")):
            if bone is not None:
                mapping[bone.name] = "%s_%s" % (target, side)

        thigh = find(side, _LIMB_KEYS["upperleg"], hips)
        shin = find(side, _LIMB_KEYS["lowerleg"], thigh, exclude=[thigh.name]) if thigh else None
        foot = find(side, _LIMB_KEYS["foot"], shin or thigh) if thigh else None
        toes = find(side, _LIMB_KEYS["toes"], foot) if foot else None
        for bone, target in ((thigh, "Hip"), (shin, "Knee"), (foot, "Ankle"), (toes, "Toes")):
            if bone is not None:
                mapping[bone.name] = "%s_%s" % (target, side)

        if hand is None:
            continue
        for finger in FINGERS:
            keys = _FINGER_KEYS[finger]
            joints = [b for b in bones if b != hand and _is_descendant(b, hand)
                      and any(info[b.name][1].replace("hand", "").replace("finger", "").startswith(k.replace("finger", "")) for k in keys)]
            # One chain per finger: the bones on the path from the deepest match up to the hand.
            if not joints:
                continue
            tip = max(joints, key=_depth)
            path = []
            b = tip
            while b is not None and b != hand:
                if b in joints:
                    path.append(b)
                b = b.parent
            path.reverse()
            # Drop a trailing "end"/"tip" bone when the chain is longer than the game's.
            limit = 4 if finger in ("Ring", "Pinky") else 3
            path = [p for p in path if not re.search(r"(end|tip|nub)$", info[p.name][1])] or path
            if len(path) > limit:
                path = path[-limit:] if finger in ("Ring", "Pinky") or len(path) == limit + 1 and "meta" in info[path[0].name][1] else path[:limit]
            first = 0 if (finger in ("Ring", "Pinky") and len(path) == 4) else 1
            for i, bone in enumerate(path):
                mapping[bone.name] = "%s%d_%s" % (BG3_FINGER[finger], first + i, side)
    return mapping


def avatar_armatures(scene, role_prop):
    return [o for o in scene.objects if o.type == "ARMATURE" and o.get(role_prop) != "armature"]


def avatar_meshes(scene, arm):
    out = []
    for o in scene.objects:
        if o.type != "MESH":
            continue
        if any(m.type == "ARMATURE" and m.object == arm for m in o.modifiers) or o.parent == arm:
            out.append(o)
    return out


# Stock bodies: top of the skull over the height of the head joint (1.835 / 1.674 on the human female).
TOP_OVER_HEAD_JOINT = 1.096


EYE_BONES = {"L": "eye_l", "R": "eye_r"}
# Body bones the game's face rig also has; a head mesh may only be weighted to these and the eyes.
HEAD_RIG_BONES = {"Root_M", "Spine1_M", "Spine2_M", "Chest_M", "Neck_M", "Head_M", "Scapula_L", "Scapula_R", "eye_l", "eye_r"}


def is_head(name):
    """Meshes named "head…" (the neck and head) become the race's head on the game's face rig."""
    return name.lstrip("_ ").lower().startswith("head")


def find_eyes(arm, mapping, chosen=True):
    """Avatar eye bones -> the face rig's eye bone, for bones under the head that carry an eye.

    Bones the user picked in the "Eyes and Physics Bones" dialog are used as they are (an empty
    choice means no moving eye on that side); without a choice the bones are found by name."""
    scene = bpy.context.scene
    if chosen and getattr(scene, "bg3mm_eyes_chosen", False):
        picked = {}
        for prop, target in (("bg3mm_eye_l", "eye_l"), ("bg3mm_eye_r", "eye_r")):
            name = getattr(scene, prop, "")
            if name and name in arm.data.bones and name not in mapping:
                picked[name] = target
        return picked
    head = next((n for n, t in mapping.items() if t == "Head_M"), None)
    if head is None:
        return {}
    head_bone = arm.data.bones[head]
    found = {}
    for bone in arm.data.bones:
        if bone.name in mapping or not _is_descendant(bone, head_bone) or bone == head_bone:
            continue
        side, key, _ = _classify(bone.name)
        if side in EYE_BONES and key in ("eye", "eyeball", "iris", "pupil"):
            found[bone.name] = EYE_BONES[side]
    return found


def plan_hair_rig(context, arm, mapping, rig, pre):
    """Which stock hair physics bone each of the avatar's hair bones should hand its weights to.

    The game moves hair with a compiled physics file that belongs to a stock hairstyle's skeleton,
    so the avatar's hair borrows that skeleton. Each hair bone of the avatar (a bone under the head
    that hair meshes are weighted to) is matched to the nearest physics bone of the stock rig,
    after bringing the stock rig to the avatar's head size. Returns {avatar bone: stock bone}.
    """
    import os
    head_name = next((n for n, t in mapping.items() if t == "Head_M"), None)
    path = rig.get("glb") if rig else None
    if head_name is None or not path or not os.path.isfile(path):
        return {}
    hair = [o for o in avatar_meshes(context.scene, arm) if is_hair(o.name)]
    if not hair:
        return {}
    head_bone = arm.data.bones[head_name]
    # Bones under the head that hair is weighted to and that have no BG3 counterpart yet.
    weighted = set()
    for obj in hair:
        names = {g.index: g.name for g in obj.vertex_groups}
        for v in obj.data.vertices:
            for ge in v.groups:
                if ge.weight > 0.0:
                    weighted.add(names.get(ge.group))
    candidates = [b for b in arm.data.bones
                  if b.name in weighted and b.name not in mapping and b != head_bone and _is_descendant(b, head_bone)]
    if not candidates:
        return {}

    world = pre @ arm.matrix_world
    head_pos = world @ head_bone.head_local
    top = max(float((np.concatenate([_world_points(o) for o in hair + [m for m in avatar_meshes(context.scene, arm) if is_head(m.name)]])
                     @ np.array(pre).T)[:, 2].max()), head_pos.z + 1e-6)
    own_skull = top - head_pos.z

    before = set(bpy.data.objects)
    try:
        bpy.ops.import_scene.gltf(filepath=path, disable_bone_shape=True)
    except TypeError:
        bpy.ops.import_scene.gltf(filepath=path)
    temp = [o for o in bpy.data.objects if o not in before]
    plan = {}
    try:
        stock = next((o for o in temp if o.type == "ARMATURE"), None)
        if stock is None or stock.data.bones.get("Head_M") is None:
            return {}
        s_head = stock.matrix_world @ stock.data.bones["Head_M"].head_local
        s_top = stock.data.bones.get("Socket_Hair_Top_M")
        stock_skull = ((stock.matrix_world @ s_top.head_local) - s_head).length if s_top is not None else 0.171
        k = own_skull / stock_skull if stock_skull > 1e-6 else 1.0
        spring = {}
        for name in rig.get("springBones", []):
            b = stock.data.bones.get(name)
            if b is not None:
                spring[name] = ((stock.matrix_world @ b.head_local) - s_head) * k
        if not spring:
            return {}
        for bone in candidates:
            offset = (world @ bone.head_local) - head_pos
            plan[bone.name] = min(spring, key=lambda n: (spring[n] - offset).length)
    finally:
        _remove_temp(temp)
    return plan


def _remove_temp(objects):
    for obj in objects:
        data = obj.data
        kind = obj.type
        bpy.data.objects.remove(obj, do_unlink=True)
        if data is not None and data.users == 0:
            if kind == "MESH":
                bpy.data.meshes.remove(data)
            elif kind == "ARMATURE":
                bpy.data.armatures.remove(data)


def add_head_bones(context, base_arm, names):
    """Give the base skeleton extra bones under the head (they are placed by move_skeleton)."""
    if context.mode != "OBJECT":
        bpy.ops.object.mode_set(mode="OBJECT")
    context.view_layer.objects.active = base_arm
    bpy.ops.object.mode_set(mode="EDIT")
    try:
        bones = base_arm.data.edit_bones
        head = bones.get("Head_M")
        if head is None:
            return False
        for name in names:
            if bones.get(name) is None:
                extra = bones.new(name)
                extra.head = head.head.copy()
                extra.tail = head.head + Vector((0.0, 0.0, 0.03))
                extra.parent = head
        return True
    finally:
        bpy.ops.object.mode_set(mode="OBJECT")


def add_eye_bones(context, base_arm):
    """Give the base skeleton the two eye bones of the face rig (they are placed by move_skeleton)."""
    if context.mode != "OBJECT":
        bpy.ops.object.mode_set(mode="OBJECT")
    context.view_layer.objects.active = base_arm
    bpy.ops.object.mode_set(mode="EDIT")
    try:
        bones = base_arm.data.edit_bones
        head = bones.get("Head_M")
        if head is None:
            return False
        for name in EYE_BONES.values():
            if bones.get(name) is None:
                eye = bones.new(name)
                eye.head = head.head.copy()
                eye.tail = head.head + Vector((0.0, 0.03, 0.0))
                eye.parent = head
        return True
    finally:
        bpy.ops.object.mode_set(mode="OBJECT")


def _head_safe(target):
    """The nearest bone the face rig has for a body bone it lacks."""
    if target in HEAD_RIG_BONES:
        return target
    if target.startswith("Hair_"):
        return "Head_M"
    if target.endswith("_L") and target.split("_")[0] in ("Shoulder", "Elbow", "Wrist") or "Finger" in target and target.endswith("_L"):
        return "Scapula_L"
    if target.endswith("_R") and target.split("_")[0] in ("Shoulder", "Elbow", "Wrist") or "Finger" in target and target.endswith("_R"):
        return "Scapula_R"
    return "Root_M"


def is_hair(name):
    """Meshes named "hair…" become the race's own hairstyle; everything else is its body."""
    return name.lstrip("_ ").lower().startswith("hair")


def describe_parts(meshes):
    hair = [o.name for o in meshes if is_hair(o.name)]
    body = [o.name for o in meshes if not is_hair(o.name)]
    if not hair:
        return ("Body: %s. No mesh is named \"hair\", so the race gets no hairstyle of its own; "
                "name the hair mesh \"hair\" to make it the default hair." % ", ".join(body))
    return "Body: %s. Default hair: %s." % (", ".join(body) or "none (name the body and head meshes)", ", ".join(hair))


def unrigged_meshes(scene, role_prop):
    """Imported avatar meshes that have no skeleton at all (an OBJ file)."""
    return [o for o in scene.objects
            if o.type == "MESH" and o.get(AVATAR_PROP) and o.get(role_prop) != "body"
            and not any(m.type == "ARMATURE" and m.object is not None for m in o.modifiers)]


def _world_points(obj):
    n = len(obj.data.vertices)
    co = np.empty(n * 3, dtype=np.float64)
    obj.data.vertices.foreach_get("co", co)
    return np.concatenate([co.reshape(n, 3), np.ones((n, 1))], axis=1) @ np.array(obj.matrix_world).T


def extent(meshes):
    """Lowest and highest point of the meshes, in metres."""
    zs = [_world_points(o)[:, 2] for o in meshes if len(o.data.vertices)]
    return float(min(z.min() for z in zs)), float(max(z.max() for z in zs))


def fit_unrigged(meshes, scale, ground):
    """Stand the model on the ground, centred, at the base body's height, with transforms applied."""
    pts = [_world_points(o) for o in meshes]
    allp = np.concatenate(pts)
    cx = float((allp[:, 0].min() + allp[:, 0].max()) / 2)
    cy = float((allp[:, 1].min() + allp[:, 1].max()) / 2)
    for obj, p in zip(meshes, pts):
        if obj.data.shape_keys is not None:
            obj.shape_key_clear()
        if obj.data.users > 1:
            obj.data = obj.data.copy()
        out = (p[:, :3] - np.array([cx, cy, ground])) * scale
        out[:, 1] *= -1.0  # BG3 bodies are stored mirrored front to back; see facing_fix
        obj.data.vertices.foreach_set("co", out.reshape(-1))
        obj.parent = None
        obj.matrix_world = Matrix.Identity(4)
        finish_mesh(obj, True)


def clean(meshes):
    """Tidy imported avatar meshes before measuring and converting them.

    Removes vertices that belong to no face (strays far from the model throw the height off),
    material slots no face uses (so a mesh is not split by material for nothing), and vertex
    colours (the game reads them as shader masks, and its converter accepts at most two sets).
    Returns a list of notes about what was removed.
    """
    import bmesh
    notes = []
    for obj in meshes:
        me = obj.data
        if me.users > 1:
            obj.data = me = me.copy()
        rest_shape_keys(obj)
        bm = bmesh.new()
        bm.from_mesh(me)
        # Avatars often hide optional parts by collapsing them to a point. Faces with no area cannot
        # be converted for the game, so they go, along with whatever is left hanging.
        faces_before = len(bm.faces)
        bmesh.ops.dissolve_degenerate(bm, dist=1e-7, edges=bm.edges[:])
        flat = [f for f in bm.faces if f.calc_area() < 1e-14]
        if flat:
            bmesh.ops.delete(bm, geom=flat, context="FACES")
        if len(bm.faces) != faces_before:
            notes.append("%s: removed %d collapsed faces" % (obj.name, faces_before - len(bm.faces)))
        loose = [v for v in bm.verts if not v.link_faces]
        if loose:
            notes.append("%s: removed %d stray vertices" % (obj.name, len(loose)))
            bmesh.ops.delete(bm, geom=loose, context="VERTS")
        # Faces whose UVs all sit on one point (parts that were never unwrapped) have no tangent
        # direction, which the game's converter cannot store. Spread their corners a hair apart.
        import math
        spread = 0

        def collapsed(face, layer):
            uvs = [loop[layer].uv for loop in face.loops]
            area = 0.0
            for a, b in zip(uvs, uvs[1:] + uvs[:1]):
                area += a.x * b.y - b.x * a.y
            return abs(area) <= 1e-10

        # A UV map this mesh does not use at all (every face on one point) is dropped outright.
        layers = bm.loops.layers.uv.values()
        if len(layers) > 1 and len(bm.faces) > 0:
            empty = [l for l in layers if sum(1 for f in bm.faces if collapsed(f, l)) > 0.95 * len(bm.faces)]
            for layer in empty[:len(layers) - 1] if len(empty) == len(layers) else empty:
                notes.append("%s: dropped the unused UV map %s" % (obj.name, layer.name))
                bm.loops.layers.uv.remove(layer)
        for layer in bm.loops.layers.uv.values():
            for face in bm.faces:
                if not collapsed(face, layer):
                    continue
                uvs = [loop[layer].uv for loop in face.loops]
                centre = uvs[0].copy()
                for k, loop in enumerate(face.loops):
                    angle = 2.0 * math.pi * k / len(face.loops)
                    loop[layer].uv = (centre.x + 0.002 * math.cos(angle), centre.y + 0.002 * math.sin(angle))
                spread += 1
        if spread:
            notes.append("%s: gave %d faces without a UV layout a tiny one" % (obj.name, spread))
        bm.to_mesh(me)
        bm.free()
        for attr in list(me.color_attributes):
            me.color_attributes.remove(attr)
        used = sorted(set(p.material_index for p in me.polygons))
        if len(used) < len(me.materials):
            mats = [me.materials[i] for i in used]
            remap = {old: new for new, old in enumerate(used)}
            index = [remap[p.material_index] for p in me.polygons]
            me.materials.clear()
            for m in mats:
                me.materials.append(m)
            me.polygons.foreach_set("material_index", index)
        me.update()
    return notes


def measure(arm, mapping):
    """Height of the avatar's head joint above its lowest point, in metres."""
    world = arm.matrix_world
    head = next(name for name, target in mapping.items() if target == "Head_M")
    head_z = (world @ arm.data.bones[head].head_local).z
    # The ground is the lowest point of the mesh (soles); without a mesh, the lowest joint.
    low = None
    for obj in avatar_meshes(bpy.context.scene, arm):
        n = len(obj.data.vertices)
        if n == 0:
            continue
        co = np.empty(n * 3, dtype=np.float64)
        obj.data.vertices.foreach_get("co", co)
        pts = np.concatenate([co.reshape(n, 3), np.ones((n, 1))], axis=1) @ np.array(obj.matrix_world).T
        z = float(pts[:, 2].min())
        low = z if low is None else min(low, z)
    if low is None:
        low = min((world @ b.head_local).z for b in arm.data.bones)
    return head_z, low


def pick_base(bases, head_height):
    """The base body whose head joint is closest in height."""
    return min(bases, key=lambda b: abs(float(b["headHeight"]) - head_height))


def _stretch(direction, factor):
    d = direction.normalized()
    m = Matrix.Identity(4)
    for r in range(3):
        for c in range(3):
            m[r][c] += (factor - 1.0) * d[r] * d[c]
    return m


def _twist(src_dir_rotated, src_side, tgt_side, axis):
    """Rotation about axis that turns the (already aimed) side vector onto the target side vector."""
    a = src_side - axis * src_side.dot(axis)
    b = tgt_side - axis * tgt_side.dot(axis)
    if a.length < 1e-6 or b.length < 1e-6:
        return Matrix.Identity(4)
    angle = a.angle(b)
    if a.cross(b).dot(axis) < 0:
        angle = -angle
    return Matrix.Rotation(angle, 4, axis)


# For aiming a bone: the BG3 joint its far end points at.
_AIM = {
    "Root_M": "Spine1_M", "Spine1_M": "Spine2_M", "Spine2_M": "Chest_M", "Chest_M": "Neck_M", "Neck_M": "Head_M",
}
for _s in ("L", "R"):
    _AIM.update({
        "Scapula_%s" % _s: "Shoulder_%s" % _s, "Shoulder_%s" % _s: "Elbow_%s" % _s, "Elbow_%s" % _s: "Wrist_%s" % _s,
        "Wrist_%s" % _s: "MiddleFinger1_%s" % _s,
        "Hip_%s" % _s: "Knee_%s" % _s, "Knee_%s" % _s: "Ankle_%s" % _s, "Ankle_%s" % _s: "Toes_%s" % _s,
    })
    for _f in BG3_FINGER.values():
        for _i in range(0, 3):
            _AIM["%s%d_%s" % (_f, _i, _s)] = "%s%d_%s" % (_f, _i + 1, _s)


def facing_fix(arm, mapping):
    """Turn the avatar into the space BG3 bodies are stored in.

    Converted BG3 bodies come out mirrored: they face +Y and their "_L" bones sit at +X. A normal
    avatar faces -Y with its left at +X, so it has to be mirrored front to back (the game's own
    conversion mirrors it again, so it ends up the right way round in game). Returns a matrix that
    puts the left side at +X and the toes at +Y; its determinant is negative when it mirrors.
    """
    by_target = {t: n for n, t in mapping.items()}
    world = arm.matrix_world

    def pos(target):
        name = by_target.get(target)
        return None if name is None else world @ arm.data.bones[name].head_local

    sx = 1.0
    for left, right in (("Shoulder_L", "Shoulder_R"), ("Hip_L", "Hip_R"), ("Scapula_L", "Scapula_R")):
        l, r = pos(left), pos(right)
        if l is not None and r is not None and abs(l.x - r.x) > 1e-6:
            sx = 1.0 if l.x > r.x else -1.0
            break
    # Facing: toes are in front of ankles; failing that, assume the usual -Y.
    forward = -1.0
    votes = [pos("Toes_" + s).y - pos("Ankle_" + s).y for s in "LR" if pos("Toes_" + s) is not None and pos("Ankle_" + s) is not None]
    if votes and abs(sum(votes)) > 1e-6:
        forward = 1.0 if sum(votes) > 0 else -1.0
    return Matrix.Diagonal((sx, forward, 1.0, 1.0))


def rest_shape_keys(obj):
    """Put every shape key of a mesh at zero, so the mesh shows (and is measured in) its base shape.
    The shape keys themselves stay: the game has blend shapes, and they are sent along."""
    keys = obj.data.shape_keys
    if keys is None:
        return
    for block in keys.key_blocks:
        block.value = 0.0
    obj.show_only_shape_key = False
    obj.active_shape_key_index = 0


def _set_points(me, points, moved=None):
    """Give a mesh new vertex positions (n x 3). Its shape keys follow: each keeps its offset from the
    base shape, turned and scaled per vertex by `moved` (n x 3 x 3) when the vertices were."""
    n = len(me.vertices)
    keys = me.shape_keys
    # Blender keeps positions as 32-bit numbers; reading and writing them in that form is a straight copy,
    # many times quicker than through 64-bit arrays. With hundreds of shape keys that is most of the time.
    flat = np.ascontiguousarray(points, dtype=np.float32).reshape(-1)
    if keys is not None and n:
        old = np.empty(n * 3, dtype=np.float32)
        keys.reference_key.data.foreach_get("co", old)
        old = old.reshape(n, 3)
        target = flat.reshape(n, 3)
        co = np.empty(n * 3, dtype=np.float32)
        for block in keys.key_blocks:
            if block == keys.reference_key:
                continue
            block.data.foreach_get("co", co)
            offset = co.reshape(n, 3) - old
            rows = np.flatnonzero(offset.any(axis=1))
            if rows.size == 0:
                # moves nothing: it simply sits on the new base shape
                block.data.foreach_set("co", flat)
                continue
            out = target.copy()
            if moved is not None:
                # only the vertices the shape key moves need turning and scaling
                out[rows] += np.einsum("nij,nj->ni", moved[rows], offset[rows].astype(np.float64)).astype(np.float32)
            else:
                out[rows] += offset[rows]
            block.data.foreach_set("co", out.reshape(-1))
        keys.reference_key.data.foreach_set("co", flat)
    me.vertices.foreach_set("co", flat)


def finish_mesh(obj, mirrored):
    """After a mirroring conversion the faces point inwards: turn them back out."""
    me = obj.data
    if mirrored:
        me.flip_normals()
        # Stored custom normals describe the unmirrored surface.
        attr = me.attributes.get("custom_normal")
        if attr is not None:
            me.attributes.remove(attr)
    me.update()


def plausible_height(h):
    """True when a head-joint height looks like a real character in metres (not a unit mix-up)."""
    return 0.95 <= h <= 2.2


def pick_base_by_shape(bases, arm, mapping, head_height):
    """For a model whose size says nothing (wrong units, tiny or huge): the base whose legs are
    the closest share of its height."""
    by_target = {t: n for n, t in mapping.items()}
    hip = by_target.get("Hip_L") or by_target.get("Hip_R")
    if hip is None or head_height <= 0:
        return pick_base(bases, 1.674)
    world = arm.matrix_world
    low = min((world @ b.head_local).z for b in arm.data.bones if b.name in mapping)
    share = ((world @ arm.data.bones[hip].head_local).z - low) / head_height
    scored = [b for b in bases if b.get("legShare")]
    if not scored:
        return pick_base(bases, 1.674)
    return min(scored, key=lambda b: abs(float(b["legShare"]) - share))


def move_skeleton(context, base_arm, joints):
    """Slide the base skeleton's joints to where the avatar has them (orientations stay as they are).

    Bones without a matched joint ride along with their parent. This is only how the skeleton looks
    and poses in Blender; the game skeleton is rebuilt from the same joint positions by the app.
    """
    if context.mode != "OBJECT":
        bpy.ops.object.mode_set(mode="OBJECT")
    context.view_layer.objects.active = base_arm
    bpy.ops.object.mode_set(mode="EDIT")
    try:
        bones = base_arm.data.edit_bones
        inverse = base_arm.matrix_world.inverted()
        delta = {}

        def visit(bone, inherited):
            d = (inverse @ joints[bone.name]) - bone.head if bone.name in joints else inherited
            delta[bone.name] = d.copy()
            for child in bone.children:
                visit(child, d)

        for bone in [b for b in bones if b.parent is None]:
            visit(bone, Vector((0.0, 0.0, 0.0)))
        for bone in bones:
            bone.use_connect = False
        for bone in bones:
            d = delta[bone.name]
            bone.head = bone.head + d
            bone.tail = bone.tail + d
    finally:
        bpy.ops.object.mode_set(mode="OBJECT")


def _apply_deform(meshes, arm, base_arm, mapping, deform, root, pre):
    """Move meshes skinned to an avatar's skeleton by a per-bone deformation and hand their weights to
    the BG3 bones. Returns report lines."""
    base_bones = set(b.name for b in base_arm.data.bones)
    report = []
    for obj in meshes:
        me = obj.data
        n = len(me.vertices)
        obj_world = obj.matrix_world.copy()
        world = np.array(pre @ obj_world)
        co = np.empty(n * 3, dtype=np.float64)
        me.vertices.foreach_get("co", co)
        pos = np.concatenate([co.reshape(n, 3), np.ones((n, 1))], axis=1) @ world.T  # world space, homogeneous

        # The model's shading normals (often hand-tuned on faces) are carried through the conversion.
        loops = len(me.loops)
        corner = np.empty(loops * 3, dtype=np.float64)
        me.corner_normals.foreach_get("vector", corner)
        corner = corner.reshape(loops, 3) @ np.linalg.inv(world[:3, :3])  # to world space
        loop_vertex = np.empty(loops, dtype=np.int64)
        me.loops.foreach_get("vertex_index", loop_vertex)
        poly_total = np.empty(len(me.polygons), dtype=np.int64)
        me.polygons.foreach_get("loop_total", poly_total)
        loop_poly = np.repeat(np.arange(len(me.polygons), dtype=np.int64), poly_total)
        blend = np.zeros((n, 3, 3))

        # Collect weights per vertex, already keyed by the BG3 bone they will end up on.
        group_bone = {}
        for g in obj.vertex_groups:
            if g.name in arm.data.bones:
                group_bone[g.index] = g.name
        fold = {}
        for name in group_bone.values():
            b = arm.data.bones[name]
            while b is not None and (b.name not in mapping or mapping[b.name] not in base_bones):
                b = b.parent
            fold[name] = mapping[b.name] if b is not None else "Root_M"
        # A head goes on the face rig, which has only the torso bones and the eyes; everything else
        # only knows the body skeleton, which has no working eye bones.
        if is_head(obj.name):
            fold = {name: _head_safe(target) for name, target in fold.items()}
        elif is_hair(obj.name) and any(t.startswith("Hair_") for t in fold.values()):
            # Hair on a stock physics rig: that skeleton has the head and its own hair bones only.
            fold = {name: (target if target.startswith("Hair_") else "Head_M") for name, target in fold.items()}
        else:
            fold = {name: ("Head_M" if target in EYE_BONES.values() or target.startswith("Hair_") else target)
                    for name, target in fold.items()}

        out = np.zeros((n, 4))
        total = np.zeros(n)
        new_weights = [dict() for _ in range(n)]
        mats = {name: np.array(deform[name]) for name in set(group_bone.values())}
        root_m = np.array(root)
        for v in me.vertices:
            p = pos[v.index]
            for ge in v.groups:
                name = group_bone.get(ge.group)
                if name is None or ge.weight <= 0.0:
                    continue
                out[v.index] += ge.weight * (mats[name] @ p)
                blend[v.index] += ge.weight * mats[name][:3, :3]
                total[v.index] += ge.weight
                tgt = fold[name]
                new_weights[v.index][tgt] = new_weights[v.index].get(tgt, 0.0) + ge.weight
        loose = total <= 1e-8
        if loose.any():
            out[loose] = pos[loose] @ root_m.T
            blend[loose] = root_m[:3, :3]
            total[loose] = 1.0
        out = out[:, :3] / total[:, None]
        turned = np.einsum("lij,lj->li", blend[loop_vertex], corner)
        length = np.linalg.norm(turned, axis=1)
        turned[length > 1e-9] /= length[length > 1e-9][:, None]
        turned[length <= 1e-9] = (0.0, 0.0, 1.0)

        # how each vertex was turned and scaled on the way (from its own space to the result)
        moved = np.einsum("nij,jk->nik", blend / total[:, None, None], world[:3, :3])
        _set_points(me, out, moved)
        for mod in [m for m in obj.modifiers if m.type == "ARMATURE"]:
            obj.modifiers.remove(mod)
        obj.parent = None
        obj.matrix_world = Matrix.Identity(4)
        finish_mesh(obj, (pre @ obj_world).determinant() < 0)
        try:
            # Turning the faces back out reorders each face's corners; match normals up by face and vertex.
            after = np.empty(loops, dtype=np.int64)
            me.loops.foreach_get("vertex_index", after)
            old_key = loop_poly * (n + 1) + loop_vertex
            new_key = loop_poly * (n + 1) + after
            order = np.argsort(old_key)
            at = order[np.searchsorted(old_key[order], new_key)]
            me.polygons.foreach_set("use_smooth", [True] * len(me.polygons))
            me.normals_split_custom_set(turned[at].tolist())
            me.update()
        except Exception as exc:
            report.append("%s: shading normals could not be carried over (%s)" % (obj.name, exc))

        obj.vertex_groups.clear()
        groups = {}
        for i, weights in enumerate(new_weights):
            if not weights:
                continue
            top = sorted(weights.items(), key=lambda kv: kv[1], reverse=True)[:4]
            s = sum(w for _, w in top)
            for name, w in top:
                g = groups.get(name)
                if g is None:
                    g = groups[name] = obj.vertex_groups.new(name=name)
                g.add([i], w / s, "REPLACE")
        if loose.any():
            report.append("%s: %d vertices had no bone weights" % (obj.name, int(loose.sum())))
        obj[AVATAR_PROP] = True
    return report


def convert(context, arm, base_arm, mapping, scale, pre=None, keep_proportions=False):
    """Re-pose the avatar's meshes onto the base skeleton and hand their weights to its bones.

    With keep_proportions the limbs are only turned into the base body's rest pose (BG3 bodies
    rest in an A-pose) and every joint stays at the avatar's own spacing; the positions of the
    matched joints are returned so a skeleton with those proportions can be made. Without it the
    mesh is stretched so every joint lands on the stock skeleton's joint.

    Returns (meshes, report lines, joints). The avatar armature is removed.
    """
    if context.mode != "OBJECT":
        bpy.ops.object.mode_set(mode="OBJECT")
    meshes = avatar_meshes(context.scene, arm)
    if not meshes:
        raise RuntimeError("No mesh is attached to the avatar's skeleton.")

    # Work from the rest pose and the base shape; shape keys are kept and follow the conversion.
    arm.data.pose_position = "REST"
    for obj in meshes:
        if obj.data.users > 1:
            obj.data = obj.data.copy()
        rest_shape_keys(obj)
    context.view_layer.update()

    pre = pre or Matrix.Identity(4)
    grow = Matrix.Scale(scale, 4)
    a_world = pre @ arm.matrix_world
    b_world = base_arm.matrix_world
    bones = list(arm.data.bones)
    by_target = {t: n for n, t in mapping.items()}

    def src_pos(name):
        return grow @ (a_world @ arm.data.bones[name].head_local)

    def tgt_pos(name):
        b = base_arm.data.bones.get(name)
        return None if b is None else b_world @ b.head_local

    # World-space deformation of every avatar bone: uniform growth to the base's height, then for
    # matched bones a move onto the BG3 joint, aimed and stretched at the next BG3 joint.
    deform = {}
    rotation = {}
    joints = {}

    # Limbs the game solves with IK (hip-knee-ankle, shoulder-elbow-wrist) must stay unbroken chains
    # in the skeleton, so their own skeleton cannot move the middle joints one by one. Each limb is
    # instead scaled as a whole to the avatar's limb length: the avatar's limb is aimed like the stock
    # one and its two segments share out that length in the stock ratio.
    limb = {}
    if keep_proportions:
        for side in "LR":
            for names in (("Hip", "Knee", "Ankle"), ("Shoulder", "Elbow", "Wrist")):
                r, m, e = ("%s_%s" % (n, side) for n in names)
                if not all(t in by_target and tgt_pos(t) is not None for t in (r, m, e)):
                    continue
                own = (src_pos(by_target[m]) - src_pos(by_target[r])).length + (src_pos(by_target[e]) - src_pos(by_target[m])).length
                stock = (tgt_pos(m) - tgt_pos(r)).length + (tgt_pos(e) - tgt_pos(m)).length
                if own < 1e-6 or stock < 1e-6:
                    continue
                s = own / stock
                limb[r] = ("root", s, None)
                limb[m] = ("mid", s, r)
                limb[e] = ("end", s, m)

    for bone in sorted(bones, key=_depth):
        target = mapping.get(bone.name)
        parent = bone.parent.name if bone.parent is not None else None
        if target is None or tgt_pos(target) is None:
            deform[bone.name] = deform[parent] if parent in deform else None
            rotation[bone.name] = rotation.get(parent, Matrix.Identity(4))
            continue
        s_head, t_head = src_pos(bone.name), tgt_pos(target)
        aim = _AIM.get(target)
        aim_src = by_target.get(aim) if aim else None
        if aim == "Neck_M" and aim_src is None:
            aim, aim_src = "Head_M", by_target.get("Head_M")
        rot = Matrix.Identity(4)
        stretch = Matrix.Identity(4)
        aimed = None
        # With its own skeleton the avatar only has to be put in the same pose as the base body, and
        # the only real difference is the arms (T-pose against BG3's A-pose with relaxed hands). The
        # spine, legs, feet and head stay exactly as modelled; the skeleton is fitted to them instead.
        arm_part = target.startswith(("Shoulder_", "Elbow_", "Wrist_", "ThumbFinger", "IndexFinger", "MiddleFinger", "RingFinger", "PinkyFinger"))
        limb_segment = target in limb and limb[target][0] in ("root", "mid")
        if keep_proportions and not arm_part and not limb_segment:
            pass
        elif aim_src is not None and tgt_pos(aim) is not None:
            s_dir = src_pos(aim_src) - s_head
            t_dir = tgt_pos(aim) - t_head
            if s_dir.length > 1e-5 and t_dir.length > 1e-5:
                aimed = (s_dir.copy(), t_dir.copy())
                rot = s_dir.rotation_difference(t_dir).to_matrix().to_4x4()
                if target.startswith("Wrist"):
                    side = target[-1]
                    i_src, p_src = by_target.get("IndexFinger1_" + side), by_target.get("PinkyFinger1_" + side) or by_target.get("RingFinger1_" + side)
                    p_tgt = "PinkyFinger1_" + side if by_target.get("PinkyFinger1_" + side) else "RingFinger1_" + side
                    if i_src and p_src:
                        s_side = rot.to_3x3() @ (src_pos(i_src) - src_pos(p_src))
                        t_side = tgt_pos("IndexFinger1_" + side) - tgt_pos(p_tgt)
                        rot = _twist(None, s_side, t_side, t_dir.normalized()) @ rot
                stretch = _stretch(t_dir, t_dir.length / s_dir.length)
        elif target.startswith(("Wrist", "ThumbFinger", "IndexFinger", "MiddleFinger", "RingFinger", "PinkyFinger")):
            rot = rotation.get(parent, Matrix.Identity(4))  # last joint follows the one before it
        rotation[bone.name] = rot
        if keep_proportions:
            # Forward kinematics with the avatar's own bone lengths: the joint goes where its
            # (already turned) parent carries it, not where the stock skeleton has it.
            stretch = Matrix.Identity(4)
            parent_deform = deform.get(parent)
            role = limb.get(target)
            if role is not None and role[0] in ("mid", "end") and role[2] in joints:
                # The stock limb, scaled to this avatar's limb length, hanging off the limb's first joint.
                t_head = joints[role[2]] + role[1] * (tgt_pos(target) - tgt_pos(role[2]))
            elif target == "Root_M" or parent_deform is None:
                t_head = Vector((t_head.x, t_head.y, s_head.z))
            else:
                t_head = parent_deform @ (a_world @ bone.head_local)
            if role is not None and role[0] in ("root", "mid") and aimed is not None:
                stretch = _stretch(aimed[1], role[1] * aimed[1].length / aimed[0].length)
            joints[target] = t_head.copy()
        deform[bone.name] = Matrix.Translation(t_head) @ stretch @ rot @ Matrix.Translation(-s_head) @ grow

    root = deform[by_target["Root_M"]]
    for name in list(deform):
        if deform[name] is None:
            deform[name] = root  # bones above the hips ride along with them

    report = _apply_deform(meshes, arm, base_arm, mapping, deform, root, pre)

    if keep_proportions:
        # Stand the result on the ground.
        low = None
        for obj in meshes:
            n = len(obj.data.vertices)
            if n == 0:
                continue
            co = np.empty(n * 3, dtype=np.float64)
            obj.data.vertices.foreach_get("co", co)
            z = float(co.reshape(n, 3)[:, 2].min())
            low = z if low is None else min(low, z)
        if low is not None and abs(low) > 1e-6:
            for obj in meshes:
                n = len(obj.data.vertices)
                co = np.empty(n * 3, dtype=np.float64)
                obj.data.vertices.foreach_get("co", co)
                co = co.reshape(n, 3)
                co[:, 2] -= low
                _set_points(obj.data, co)
                obj.data.update()
            for name in joints:
                joints[name].z -= low

    # The avatar's own skeleton (and helper empties under it) is no longer needed.
    doomed = [arm] + [o for o in context.scene.objects if o.type != "MESH" and o.parent == arm]
    for o in doomed:
        data = o.data if o.type == "ARMATURE" else None
        bpy.data.objects.remove(o, do_unlink=True)
        if data is not None and data.users == 0:
            bpy.data.armatures.remove(data)
    return meshes, report, joints


def outfit_deform(arm, body_arm, mapping, pre):
    """How each bone of an avatar's skeleton has to move for clothing made for that avatar to land on
    a body that was converted from it (or on any BG3 body).

    Nothing from the body's own conversion is needed: every matched bone goes to where the body's
    skeleton has that joint, is turned to point at the next joint and stretched to reach it. For a
    body that kept the avatar's proportions that reproduces the conversion (same size, arms from the
    T-pose into the rest pose); on a stock body it stretches the clothing onto its proportions.
    Returns (deformation per avatar bone, the hips' deformation for anything unmatched).
    """
    a_world = pre @ arm.matrix_world
    b_world = body_arm.matrix_world
    by_target = {t: n for n, t in mapping.items()}

    def src(name):
        return a_world @ arm.data.bones[name].head_local

    def tgt(name):
        b = body_arm.data.bones.get(name)
        return None if b is None else b_world @ b.head_local

    if "Root_M" not in by_target or tgt("Root_M") is None:
        raise RuntimeError("The outfit's skeleton has no hips bone this body's skeleton can be matched to.")

    # Overall size: how much longer the body's spine is than the avatar's.
    chain = [t for t in ("Root_M", "Spine1_M", "Spine2_M", "Chest_M", "Neck_M", "Head_M") if t in by_target and tgt(t) is not None]
    growth = 1.0
    if len(chain) >= 2:
        own = sum((src(by_target[y]) - src(by_target[x])).length for x, y in zip(chain, chain[1:]))
        theirs = sum((tgt(y) - tgt(x)).length for x, y in zip(chain, chain[1:]))
        if own > 1e-6 and theirs > 1e-6:
            growth = theirs / own
    grow = Matrix.Scale(growth, 4)

    deform = {}
    rotation = {}
    for bone in sorted(arm.data.bones, key=_depth):
        target = mapping.get(bone.name)
        parent = bone.parent.name if bone.parent is not None else None
        if target is None or tgt(target) is None:
            deform[bone.name] = deform[parent] if parent in deform else None
            rotation[bone.name] = rotation.get(parent, Matrix.Identity(4))
            continue
        s_head, t_head = grow @ src(bone.name), tgt(target)
        aim = _AIM.get(target)
        aim_src = by_target.get(aim) if aim else None
        if aim == "Neck_M" and aim_src is None:
            aim, aim_src = "Head_M", by_target.get("Head_M")
        rot = Matrix.Identity(4)
        stretch = Matrix.Identity(4)
        if aim_src is not None and tgt(aim) is not None:
            s_dir = grow @ src(aim_src) - s_head
            t_dir = tgt(aim) - t_head
            if s_dir.length > 1e-5 and t_dir.length > 1e-5:
                rot = s_dir.rotation_difference(t_dir).to_matrix().to_4x4()
                if target.startswith("Wrist"):
                    side = target[-1]
                    i_src = by_target.get("IndexFinger1_" + side)
                    p_name = "PinkyFinger1_" + side if by_target.get("PinkyFinger1_" + side) else "RingFinger1_" + side
                    p_src = by_target.get(p_name)
                    if i_src and p_src and tgt("IndexFinger1_" + side) is not None and tgt(p_name) is not None:
                        s_side = rot.to_3x3() @ (grow @ src(i_src) - grow @ src(p_src))
                        t_side = tgt("IndexFinger1_" + side) - tgt(p_name)
                        rot = _twist(None, s_side, t_side, t_dir.normalized()) @ rot
                stretch = _stretch(t_dir, t_dir.length / s_dir.length)
        elif target.startswith(("Wrist", "ThumbFinger", "IndexFinger", "MiddleFinger", "RingFinger", "PinkyFinger")):
            rot = rotation.get(parent, Matrix.Identity(4))
        rotation[bone.name] = rot
        deform[bone.name] = Matrix.Translation(t_head) @ stretch @ rot @ Matrix.Translation(-s_head) @ grow

    root = deform[by_target["Root_M"]]
    for name in list(deform):
        if deform[name] is None:
            deform[name] = root
    return deform, root, growth


def convert_outfit(context, arm, body_arm, skip_names=()):
    """Bring clothing made for an avatar onto the body in the scene: same steps as the body itself
    went through, worked out from the two skeletons. Meshes whose name is one of skip_names (the
    avatar's own body parts, which such a file usually carries along) are left out.

    Returns (meshes, report lines, names left out, growth). The outfit's avatar skeleton is removed.
    """
    if context.mode != "OBJECT":
        bpy.ops.object.mode_set(mode="OBJECT")
    skip = {n.lower() for n in skip_names}

    def base(name):
        head, _, tail = name.rpartition(".")
        return (head if head and tail.isdigit() else name).lower()

    left_out = []
    meshes = []
    for obj in avatar_meshes(context.scene, arm):
        if base(obj.name) in skip:
            left_out.append(obj.name)
            data = obj.data
            bpy.data.objects.remove(obj, do_unlink=True)
            if data.users == 0:
                bpy.data.meshes.remove(data)
        else:
            meshes.append(obj)
    if not meshes:
        raise RuntimeError("The file has no clothing mesh on the avatar's skeleton (only the avatar's own body parts).")

    arm.data.pose_position = "REST"
    for obj in meshes:
        if obj.data.users > 1:
            obj.data = obj.data.copy()
        rest_shape_keys(obj)
    context.view_layer.update()
    report = clean(meshes)

    mapping = map_bones(arm)
    pre = facing_fix(arm, mapping)
    deform, root, growth = outfit_deform(arm, body_arm, mapping, pre)
    report += _apply_deform(meshes, arm, body_arm, mapping, deform, root, pre)

    doomed = [arm] + [o for o in context.scene.objects if o.type != "MESH" and o.parent == arm]
    for o in doomed:
        data = o.data if o.type == "ARMATURE" else None
        bpy.data.objects.remove(o, do_unlink=True)
        if data is not None and data.users == 0:
            bpy.data.armatures.remove(data)
    for obj in meshes:
        if AVATAR_PROP in obj:
            del obj[AVATAR_PROP]
    return meshes, report, left_out, growth
