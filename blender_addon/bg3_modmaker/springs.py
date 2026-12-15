"""Private parts that swing.

The game does not simulate a private part as cloth. It hangs the piece on a small skeleton of its own:
the hips and pelvis it shares with the body, plus a few extra bones (shaft, tip, scrotum) that a physics
file makes swing, the way hair bones do. So a private part swings when its vertices are weighted to
those extra bones.

Here that is done with plain vertex groups, one per swinging bone ("Shaft_Physics", "Tip_Physics",
"Scrotum_Physics"), on the meshes named "PrivatePart…". A weight in such a group is the share of the
vertex that follows that swinging bone; whatever is left over stays with the body (the hips), which is
what keeps the base attached. The groups can be painted, assigned to selected vertices, filled from
groups the model already came with (Merge), or copied from the game's own piece.

On Send the meshes are also exported a second time, bound to the game's private-part skeleton with
weights worked out from those groups. The app ships that copy, and the game swings it.
"""

import os

import bpy
from mathutils import kdtree

ROLE_PROP = "bg3mm_role"


def rig(session):
    """The game's private-part skeleton for this session, or None (the race has no private parts, or no swinging ones)."""
    r = (session or {}).get("privateRig")
    return r if r and r.get("groups") else None


def is_private(obj):
    return obj.type == "MESH" and obj.name.lstrip("_ ").lower().startswith("private")


def private_meshes(meshes):
    return [o for o in meshes if is_private(o)]


def group_names(r):
    return [g["group"] for g in r["groups"]]


def label_of(r, group):
    return next((g["label"] for g in r["groups"] if g["group"] == group), group)


def _weights(obj, group):
    """Vertex index -> weight, for the vertices that have any."""
    out = {}
    if group is None:
        return out
    for v in obj.data.vertices:
        for ge in v.groups:
            if ge.group == group.index and ge.weight > 0.0:
                out[v.index] = ge.weight
    return out


def ensure(obj, name):
    return obj.vertex_groups.get(name) or obj.vertex_groups.new(name=name)


def merge(obj, source_name, target_name, remove=False):
    """Add one vertex group's weights into a physics group (never above 1). Returns the number of vertices touched."""
    source = obj.vertex_groups.get(source_name)
    if source is None or source_name == target_name:
        return 0
    add = _weights(obj, source)
    target = ensure(obj, target_name)
    have = _weights(obj, target)
    for index, weight in add.items():
        target.add([index], min(1.0, have.get(index, 0.0) + weight), "REPLACE")
    if remove:
        obj.vertex_groups.remove(obj.vertex_groups.get(source_name))
    return len(add)


def assign(context, target_name, value):
    """Give the selected vertices of the private-part meshes being edited one weight in a physics group."""
    objects = [o for o in context.objects_in_mode if is_private(o)] if context.mode == "EDIT_MESH" else []
    if not objects:
        return 0
    bpy.ops.object.mode_set(mode="OBJECT")
    changed = 0
    try:
        for obj in objects:
            picked = [v.index for v in obj.data.vertices if v.select]
            if not picked:
                continue
            group = ensure(obj, target_name)
            if value <= 0.0:
                group.remove(picked)
            else:
                group.add(picked, value, "REPLACE")
            changed += len(picked)
    finally:
        bpy.ops.object.mode_set(mode="EDIT")
    return changed


def capture(obj, r):
    """Weights a mesh has on the swinging bones themselves (the game's own piece does), per physics group."""
    return {g["group"]: _weights(obj, obj.vertex_groups.get(g["bone"])) for g in r["groups"]}


def apply_captured(obj, captured):
    made = 0
    for name, weights in captured.items():
        if not weights:
            continue
        group = ensure(obj, name)
        for index, weight in weights.items():
            group.add([index], min(1.0, weight), "REPLACE")
        made += 1
    return made


def copy_from_game(r, targets, import_glb, remove_objects):
    """Fill the physics groups from the game's own piece: each vertex takes the weights of the nearest part of it."""
    path = r.get("glb")
    if not path or not os.path.isfile(path):
        raise RuntimeError("the game's own piece is not available")
    imported = import_glb(path)
    try:
        sources = [o for o in imported if o.type == "MESH"]
        # The most detailed meshes only: lower-detail copies sit in the same place.
        sources = [o for o in sources if "_LOD" not in o.name.upper()] or sources
        points = []
        for src in sources:
            per_bone = {g["group"]: _weights(src, src.vertex_groups.get(g["bone"])) for g in r["groups"]}
            for v in src.data.vertices:
                points.append((src.matrix_world @ v.co, {name: w.get(v.index, 0.0) for name, w in per_bone.items()}))
        if not points:
            raise RuntimeError("the game's own piece has no mesh")
        tree = kdtree.KDTree(len(points))
        for i, (co, _) in enumerate(points):
            tree.insert(co, i)
        tree.balance()
        total = 0
        for obj in targets:
            groups = {name: ensure(obj, name) for name in group_names(r)}
            for v in obj.data.vertices:
                near = tree.find_n(obj.matrix_world @ v.co, 4)
                wsum = sum(1.0 / max(d, 1e-5) for _, _, d in near)
                for name, group in groups.items():
                    w = sum(points[i][1][name] / max(d, 1e-5) for _, i, d in near) / wsum
                    if w > 0.004:
                        group.add([v.index], min(1.0, w), "REPLACE")
                        total += 1
                    else:
                        group.remove([v.index])
        return total
    finally:
        remove_objects([o for o in imported if _exists(o)])


def _exists(obj):
    try:
        return obj.name in bpy.data.objects
    except ReferenceError:
        return False


def counts(meshes, r):
    """Physics group -> how many vertices of the private-part meshes are in it."""
    out = {}
    for name in group_names(r):
        out[name] = sum(len(_weights(o, o.vertex_groups.get(name))) for o in private_meshes(meshes))
    return out


def describe(meshes, r):
    parts = private_meshes(meshes)
    if not parts:
        return "No mesh is named PrivatePart…, so there is nothing to make swing."
    c = counts(meshes, r)
    if not any(c.values()):
        return "Nothing swings yet: no vertex is in a physics group, so the piece follows the hips rigidly."
    return "Swinging: " + ", ".join("%s %d" % (label_of(r, name), n) for name, n in c.items() if n) + " vertices."


def export(context, r, meshes, body_arm, path, import_glb, remove_objects, export_glb, limit):
    """Write the private-part meshes once more, bound to the game's private-part skeleton.

    Per vertex: the physics groups give the share each swinging bone gets (scaled down if they add up
    to more than 1). That share is taken out of the vertex's pelvis weight first, then out of its other
    body bones; body bones the small skeleton does not have count as the pelvis. Returns True when a
    file was written.
    """
    parts = private_meshes(meshes)
    if os.path.isfile(path):
        os.remove(path)
    c = counts(meshes, r)
    if not parts or not any(c.values()):
        return False
    rig_path = r.get("glb")
    if not rig_path or not os.path.isfile(rig_path):
        return False
    imported = import_glb(rig_path)
    made = []
    renamed = []
    try:
        rig_arm = next((o for o in imported if o.type == "ARMATURE"), None)
        if rig_arm is None:
            raise RuntimeError("the game's private-part file came without a skeleton")
        rig_bones = set(b.name for b in rig_arm.data.bones)
        root = "Root_M" if "Root_M" in rig_bones else sorted(rig_bones)[0]
        body_bones = set(b.name for b in body_arm.data.bones) if body_arm is not None else set()
        spring = {g["group"]: g["bone"] for g in r["groups"] if g["bone"] in rig_bones}
        for obj in parts:
            name = obj.name
            names = {g.index: g.name for g in obj.vertex_groups}
            plan = []
            for v in obj.data.vertices:
                swing, held = {}, {}
                for ge in v.groups:
                    if ge.weight <= 0.0:
                        continue
                    gname = names[ge.group]
                    if gname in spring:
                        swing[spring[gname]] = swing.get(spring[gname], 0.0) + ge.weight
                    elif gname in body_bones:
                        bone = gname if gname in rig_bones else root
                        held[bone] = held.get(bone, 0.0) + ge.weight
                s = sum(swing.values())
                if s > 1.0:
                    swing = {b: w / s for b, w in swing.items()}
                    s = 1.0
                h = sum(held.values())
                final = dict(swing)
                if h <= 0.0:
                    held = {root: 1.0}
                else:
                    held = {b: w / h for b, w in held.items()}
                # The swinging share comes out of the pelvis first (on the body's skeleton that is where a
                # swinging vertex is held), and only then, evenly, out of the other bones.
                take = min(s, held.get(root, 0.0))
                if root in held:
                    held[root] -= take
                left = s - take
                others = sum(held.values())
                if left > 1e-6 and others > 1e-6:
                    keep = max(0.0, others - left) / others
                    held = {b: w * keep for b, w in held.items()}
                for b, w in held.items():
                    if w > 1e-6:
                        final[b] = final.get(b, 0.0) + w
                plan.append(final)
            copy = obj.copy()
            copy.data = obj.data.copy()
            for collection in obj.users_collection:
                collection.objects.link(copy)
            obj.name = name + "__body"
            renamed.append((obj, name))
            copy.name = name
            copy.data.name = name
            if copy.data.shape_keys:
                copy.shape_key_clear()
            for mod in list(copy.modifiers):
                copy.modifiers.remove(mod)
            copy.vertex_groups.clear()
            groups = {}
            for index, final in enumerate(plan):
                for bone, weight in final.items():
                    if weight <= 0.0:
                        continue
                    group = groups.get(bone)
                    if group is None:
                        group = groups[bone] = copy.vertex_groups.new(name=bone)
                    group.add([index], weight, "REPLACE")
            world = copy.matrix_world.copy()
            copy.parent = rig_arm
            copy.matrix_parent_inverse = rig_arm.matrix_world.inverted()
            copy.matrix_world = world
            copy.modifiers.new("Armature", "ARMATURE").object = rig_arm
            limit(context, copy, rig_arm)
            made.append(copy)
        for o in imported:
            if o.type == "MESH" and _exists(o):
                o.hide_set(False)
        export_glb(context, made, rig_arm, path)
        return True
    finally:
        remove_objects([o for o in made if _exists(o)])
        for obj, name in renamed:
            obj.name = name
            if obj.data.users == 1:
                obj.data.name = name
        remove_objects([o for o in imported if _exists(o)])
