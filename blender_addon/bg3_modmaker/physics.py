"""Cloth physics the way the game's own clothes have it.

A piece of clothing that moves has a second, simple mesh that is never drawn: the physics mesh. The
game simulates that one, and the drawn mesh follows it. Here:

* a mesh whose name starts with "Physics" is a physics mesh;
* a vertex group named "Physics" says how freely a vertex moves: weight 0 keeps it on the body's
  animation (held), weight 1 leaves it to the simulation. The physics mesh needs one (some of it must
  be held, or the cloth falls off); a drawn mesh with one follows the physics mesh nearest to it.

The weights travel to the app with the mesh, which writes them the way the game reads them.
"""

import bpy
from mathutils import kdtree

GROUP = "Physics"
PREFIX = "Physics_"
PIN_GROUP = "BG3 physics pin"          # preview only: Blender pins where the weight is 1, the game where it is 0
CLOTH_MOD = "BG3 Physics"
FOLLOW_MOD = "BG3 Follow Physics"
COLLIDE_MOD = "BG3 Physics Collision"
PREVIEW_PROP = "bg3mm_physics_preview"


def is_physics_mesh(obj):
    name = obj if isinstance(obj, str) else obj.name
    return name.lstrip("_ ").lower().startswith("physics")


def group_of(obj):
    """The object's Physics vertex group (whatever its capitals), or None."""
    for g in obj.vertex_groups:
        if g.name.lower() == GROUP.lower():
            return g
    return None


def ensure_group(obj, default=1.0):
    g = group_of(obj)
    if g is None:
        g = obj.vertex_groups.new(name=GROUP)
        g.add(range(len(obj.data.vertices)), default, "REPLACE")
    return g


def weights(obj):
    """Physics weight of every vertex (0 where it is not in the group)."""
    g = group_of(obj)
    out = [0.0] * len(obj.data.vertices)
    if g is None:
        return out
    index = g.index
    for v in obj.data.vertices:
        for ge in v.groups:
            if ge.group == index:
                out[v.index] = ge.weight
                break
    return out


def physics_meshes(meshes):
    return [o for o in meshes if is_physics_mesh(o)]


def followers(meshes):
    return [o for o in meshes if not is_physics_mesh(o) and group_of(o) is not None]


def reveal(scene):
    """A hidden physics mesh would be left out of what is sent; show them all."""
    shown = 0
    for obj in scene.objects:
        if obj.type == "MESH" and is_physics_mesh(obj) and (obj.hide_get() or obj.hide_viewport):
            obj.hide_viewport = False
            obj.hide_set(False)
            shown += 1
    return shown


def make_physics_mesh(context, obj, ratio, bind):
    """A simple copy of a mesh to simulate: fewer faces, same weights, drawn as a wire."""
    ensure_group(obj)
    name = PREFIX + obj.name
    old = bpy.data.objects.get(name)
    if old is not None:
        data = old.data
        bpy.data.objects.remove(old, do_unlink=True)
        if data is not None and data.users == 0:
            bpy.data.meshes.remove(data)
    copy = obj.copy()
    copy.data = obj.data.copy()
    copy.name = name
    copy.data.name = name
    for collection in obj.users_collection:
        collection.objects.link(copy)
    if copy.data.shape_keys:
        copy.shape_key_clear()
    armatures = [m.object for m in copy.modifiers if m.type == "ARMATURE" and m.object is not None]
    for mod in list(copy.modifiers):
        copy.modifiers.remove(mod)
    # Vertices that share a place become one (texture seams leave doubles): the simulation holds the
    # cloth together along its edges, so a seam left open would let a panel fall away on its own.
    import bmesh
    bm = bmesh.new()
    bm.from_mesh(copy.data)
    bmesh.ops.remove_doubles(bm, verts=bm.verts, dist=0.0001)
    bm.to_mesh(copy.data)
    bm.free()
    copy.data.update()
    if ratio < 0.999:
        mod = copy.modifiers.new("Simplify", "DECIMATE")
        mod.ratio = ratio
        mod.use_collapse_triangulate = True
        with context.temp_override(object=copy, active_object=copy, selected_objects=[copy]):
            bpy.ops.object.modifier_apply(modifier=mod.name)
    for arm in armatures[:1]:
        bind(copy, arm)
        # Simplifying merges vertices and their bone weights: back to the game's four bones a vertex.
        from . import checks
        checks.limit_and_normalize(context, copy, arm)
    copy.display_type = "WIRE"
    copy.show_in_front = True
    copy.hide_render = True
    return copy


def set_weight(context, value):
    """Give the selected vertices of the meshes being edited one Physics weight."""
    objects = [o for o in context.objects_in_mode if o.type == "MESH"] if context.mode == "EDIT_MESH" else []
    if not objects:
        return 0
    bpy.ops.object.mode_set(mode="OBJECT")
    changed = 0
    try:
        for obj in objects:
            picked = [v.index for v in obj.data.vertices if v.select]
            if not picked:
                continue
            ensure_group(obj).add(picked, value, "REPLACE")
            changed += len(picked)
    finally:
        bpy.ops.object.mode_set(mode="EDIT")
    return changed


def collect(meshes):
    """For the app: per mesh with a Physics group, every vertex's place and weight."""
    out = []
    for obj in meshes:
        if group_of(obj) is None:
            continue
        w = weights(obj)
        world = obj.matrix_world
        points = []
        for v in obj.data.vertices:
            p = world @ v.co
            points.append([round(p.x, 5), round(p.y, 5), round(p.z, 5), round(w[v.index], 4)])
        out.append({"mesh": obj.name, "points": points})
    return out


def describe(meshes):
    """One line on what is set up, for the panel."""
    phys = physics_meshes(meshes)
    follow = followers(meshes)
    if not phys and not follow:
        return "Nothing moves on its own yet."
    if not phys:
        return "%d mesh(es) have a Physics group but there is no physics mesh." % len(follow)
    loose = [o.name for o in phys if group_of(o) is None or min(weights(o) or [1.0]) > 0.01]
    if loose:
        return "Nothing holds %s: give some of it weight 0 (Hold)." % ", ".join(loose)
    if not follow:
        return "No drawn mesh has a Physics group, so nothing follows %s." % phys[0].name
    return "%d mesh(es) follow %d physics mesh(es)." % (len(follow), len(phys))


# --------------------------------------------------------------------------- preview

def preview_active(scene):
    return bool(scene.get(PREVIEW_PROP))


def sync_cache(scene):
    """The simulation starts where the animation starts."""
    for obj in scene.objects:
        if obj.type != "MESH":
            continue
        mod = obj.modifiers.get(CLOTH_MOD)
        if mod is not None:
            mod.point_cache.frame_start = max(0, scene.frame_start)
            mod.point_cache.frame_end = max(scene.frame_end, scene.frame_start + 1)


def preview_off(scene):
    for obj in scene.objects:
        if obj.type != "MESH":
            continue
        for name in (CLOTH_MOD, FOLLOW_MOD, COLLIDE_MOD):
            mod = obj.modifiers.get(name)
            if mod is not None:
                obj.modifiers.remove(mod)
        pin = obj.vertex_groups.get(PIN_GROUP)
        if pin is not None:
            obj.vertex_groups.remove(pin)
    scene[PREVIEW_PROP] = 0


def preview_on(context, meshes, bodies):
    """Simulate the physics meshes with Blender's own cloth and let the drawn meshes follow, so the
    result can be watched under a test animation. Blender's cloth is not the game's: it shows what is
    held, what swings and roughly how, not the exact motion. Returns notes for the user."""
    scene = context.scene
    preview_off(scene)
    notes = []
    phys = [o for o in physics_meshes(meshes) if group_of(o) is not None]
    if not phys:
        return ["There is no physics mesh with a Physics group to simulate."]
    for obj in phys:
        w = weights(obj)
        pin = obj.vertex_groups.new(name=PIN_GROUP)
        for i, value in enumerate(w):
            pin.add([i], 1.0 - value, "REPLACE")
        mod = obj.modifiers.new(CLOTH_MOD, "CLOTH")
        mod.settings.vertex_group_mass = PIN_GROUP
        mod.settings.quality = 7
        mod.settings.mass = 0.15
        mod.settings.air_damping = 2.0
        mod.collision_settings.use_collision = True
        mod.collision_settings.distance_min = 0.004
        mod.collision_settings.use_self_collision = False
    for body in bodies:
        if body.modifiers.get(COLLIDE_MOD) is None:
            body.modifiers.new(COLLIDE_MOD, "COLLISION")
            body.collision.thickness_outer = 0.004
    trees = []
    for obj in phys:
        tree = kdtree.KDTree(len(obj.data.vertices))
        world = obj.matrix_world
        for v in obj.data.vertices:
            tree.insert(world @ v.co, v.index)
        tree.balance()
        trees.append((obj, tree))
    for obj in followers(meshes):
        w = weights(obj)
        moving = [v for v in obj.data.vertices if w[v.index] > 0.01]
        if not moving:
            continue
        step = max(1, len(moving) // 150)
        world = obj.matrix_world
        sample = [world @ v.co for v in moving[::step]]
        target = min(trees, key=lambda t: sum(t[1].find(p)[2] for p in sample))[0]
        mod = obj.modifiers.new(FOLLOW_MOD, "SURFACE_DEFORM")
        mod.target = target
        mod.vertex_group = group_of(obj).name
        try:
            with context.temp_override(object=obj, active_object=obj, selected_objects=[obj]):
                bpy.ops.object.surfacedeform_bind(modifier=mod.name)
        except RuntimeError as exc:
            notes.append("%s could not follow %s here: %s" % (obj.name, target.name, exc))
        if not mod.is_bound:
            obj.modifiers.remove(mod)
            if not notes or obj.name not in notes[-1]:
                notes.append("%s could not follow %s in this preview (the game is not affected)." % (obj.name, target.name))
    sync_cache(scene)
    scene[PREVIEW_PROP] = 1
    return notes
