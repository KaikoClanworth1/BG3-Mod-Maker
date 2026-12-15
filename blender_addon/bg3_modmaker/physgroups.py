"""Eye bones and swaying parts chosen by bone, for an imported avatar.

An avatar made for VRChat already says what should sway: its hair strands, ribbons and strings hang
from bones of their own (often under one dummy bone such as "HairPhysbones"). BG3 has no such bones,
so a conversion folds them into the head or chest and the information is gone. Here the user names
those bones before converting:

* a "physics group" is a bone; everything weighted to it or to a bone under it sways;
* at Convert, before the bones are folded away, every vertex gets two numbers kept on the mesh
  (attributes, so they survive the conversion): how much of it belongs to a group, and how far along
  its strand it sits (0 at the root, 1 at the tip);
* after Convert, each mesh with such vertices gets a physics mesh made from just those vertices
  (see physics.py): held at the roots, free towards the tips, and the drawn mesh follows it.

The same dialog picks which bones are the eyes, for avatars with more than one candidate.
"""

import bpy
from bpy.props import BoolProperty, CollectionProperty, EnumProperty, FloatProperty, IntProperty, StringProperty

from . import avatar, physics

ATTR_FOLLOW = "bg3mm_phys_follow"   # 0..1: how much of the vertex belongs to a physics group
ATTR_ALONG = "bg3mm_phys_along"     # 0..1: how far along its strand it sits
ATTR_GROUP = "bg3mm_phys_group"     # which group (position in the scene's list)
THRESHOLD = 0.05
RAMP = 0.15                         # the share of a strand, after the held part, over which it becomes free
SLOTS = 6


BIND_ITEMS = (
    ("WEIGHTS", "What is weighted to the bones", "The vertices already weighted to this bone or a bone under it"),
    ("SELECTION", "The selected vertices", "The vertices selected in Edit Mode right now"),
    ("MATERIAL", "Everything with a material", "Every face that uses the chosen material"),
    ("MESH", "A whole mesh", "Every vertex of the chosen mesh"),
)
SWAY_ITEMS = (
    ("600", "Barely moves", ""), ("400", "A little", ""), ("250", "Normal (as the game's clothes)", ""),
    ("120", "Loose", ""), ("50", "Very loose", ""), ("10", "Hangs free", ""),
)
SETTLE_ITEMS = (("150", "Quickly", ""), ("50", "Normal", ""), ("20", "Slowly", ""), ("5", "Keeps swinging", ""))
STIFF_ITEMS = (("150", "Stiff", ""), ("100", "Normal", ""), ("60", "Soft", ""), ("30", "Very soft", ""))
BEND_ITEMS = (("100", "Fully", ""), ("60", "Mostly", ""), ("30", "Bends easily", ""), ("5", "Floppy", ""))
SELECTION_PREFIX = "Sway_"


def _settings_props():
    """The properties a swaying part and the dialog that makes one have in common."""
    return dict(
        bind=EnumProperty(name="Bound to", items=BIND_ITEMS, default="WEIGHTS",
                          description="Which part of the model moves with this bone"),
        material=StringProperty(name="Material", description="With “Everything with a material”: which one"),
        mesh=StringProperty(name="Mesh", description="With “A whole mesh”: which one"),
        hold=FloatProperty(name="Held", min=0.0, max=0.9, default=0.3, subtype="FACTOR",
                           description="How much of the part, from where the bone starts, stays fixed to the body"),
        sway=EnumProperty(name="Sway", items=SWAY_ITEMS, default="120", description="How far it swings away from its place"),
        settle=EnumProperty(name="Settles", items=SETTLE_ITEMS, default="50", description="How soon the swinging stops"),
        stiffness=EnumProperty(name="Stiffness", items=STIFF_ITEMS, default="100", description="How much it resists being pulled out of shape"),
        bend=EnumProperty(name="Keeps its shape", items=BEND_ITEMS, default="60", description="How much it resists bending"),
        stretch=FloatProperty(name="Stretch", min=1.0, max=2.0, default=1.2,
                              description="How far it may stretch: 1 = not at all, 1.2 = a fifth longer (as the game's clothes)"),
        wind=BoolProperty(name="Moved by the wind", default=True),
    )


class BG3MM_PhysGroup(bpy.types.PropertyGroup):
    bone: StringProperty(name="Bone", description="The bone the part hangs from; bones under it belong to it too")


BG3MM_PhysGroup.__annotations__.update(_settings_props())


def avatar_armature(context):
    obj = context.view_layer.objects.active
    if obj is not None and obj.type == "ARMATURE" and obj.get(avatar.AVATAR_PROP):
        return obj
    for o in context.scene.objects:
        if o.type == "ARMATURE" and o.get(avatar.AVATAR_PROP):
            return o
    return None


def guess_eyes(arm):
    """The bones the add-on would take for the eyes on its own: (left, right) names, '' when none."""
    left = right = ""
    try:
        mapping = avatar.map_bones(arm)
        for name, target in sorted(avatar.find_eyes(arm, mapping, chosen=False).items()):
            if target == "eye_l" and not left:
                left = name
            elif target == "eye_r" and not right:
                right = name
    except RuntimeError:
        pass
    return left, right


def _under(arm, bone_name):
    root = arm.data.bones.get(bone_name)
    if root is None:
        return []
    out = [root]
    for b in root.children_recursive:
        out.append(b)
    return out


def clear(meshes):
    for obj in meshes:
        for name in (ATTR_FOLLOW, ATTR_ALONG, ATTR_GROUP):
            attr = obj.data.attributes.get(name)
            if attr is not None:
                obj.data.attributes.remove(attr)


def _explicit(group, obj):
    """With a part bound by hand: the vertices of this mesh that belong to it (None when bound by weights)."""
    if group.bind == "SELECTION":
        vg = obj.vertex_groups.get(SELECTION_PREFIX + group.bone)
        if vg is None:
            return set()
        return {v.index for v in obj.data.vertices if any(ge.group == vg.index and ge.weight > 0.0 for ge in v.groups)}
    if group.bind == "MATERIAL":
        slots = {i for i, slot in enumerate(obj.material_slots) if slot.material is not None and slot.material.name == group.material}
        return {vi for poly in obj.data.polygons if poly.material_index in slots for vi in poly.vertices}
    if group.bind == "MESH":
        return set(range(len(obj.data.vertices))) if obj.name == group.mesh else set()
    return None


def capture(scene, arm, meshes):
    """Before the avatar's bones are folded away: mark the vertices of each physics group. Returns {bone: vertices}."""
    clear(meshes)
    groups = [(i, g) for i, g in enumerate(scene.bg3mm_phys_groups) if g.bone and g.bone in arm.data.bones]
    counts = {}
    if not groups:
        return counts
    to_arm = arm.matrix_world.inverted()
    # which bones carry weights at all (decides where a strand starts)
    weighted = set()
    for obj in meshes:
        names = {vg.index: vg.name for vg in obj.vertex_groups}
        for v in obj.data.vertices:
            for ge in v.groups:
                if ge.weight > 0.0:
                    weighted.add(names.get(ge.group))
    plans = []
    for index, group in groups:
        bones = _under(arm, group.bone)
        root = bones[0]
        # A group bone that carries weights itself, or one whose part is bound by hand, is the first link
        # of one strand (String_L > String_L_001 …); an empty one bound by weights (HairPhysbones) only
        # gathers strands, each of which starts at one of its children.
        own = root.name in weighted or group.bind != "WEIGHTS" or not root.children
        start = {}    # bone name -> distance from its strand's root to the bone's head
        total = {}    # bone name -> length of its strand
        def walk(bone, at, strand):
            start[bone.name] = at
            end = at + bone.length
            strand["length"] = max(strand["length"], end)
            strand["bones"].append(bone.name)
            for c in bone.children:
                walk(c, end, strand)
        strands = []
        for first in ([root] if own else list(root.children)):
            strand = {"length": 0.0, "bones": []}
            walk(first, 0.0, strand)
            strands.append(strand)
        for strand in strands:
            for name in strand["bones"]:
                total[name] = max(strand["length"], 1e-6)
        plans.append((index, group, {b.name: b for b in bones if b.name in start}, start, total))

    def along_bone(bone, p, start, total):
        axis = bone.tail_local - bone.head_local
        length = axis.length
        t = max(0.0, min(length, (p - bone.head_local).dot(axis) / length)) if length > 1e-9 else 0.0
        return (start[bone.name] + t) / total[bone.name], (bone.head_local + axis * (t / length if length > 1e-9 else 0.0) - p).length

    for obj in meshes:
        n = len(obj.data.vertices)
        follow = [0.0] * n
        along = [0.0] * n
        which = [-1] * n
        names = {vg.index: vg.name for vg in obj.vertex_groups}
        to_local = to_arm @ obj.matrix_world
        for index, group, bones, start, total in plans:
            hit = 0
            chosen = _explicit(group, obj)
            for v in obj.data.vertices:
                if chosen is not None:
                    # bound by hand: the whole vertex belongs to the part; its place is where the nearest bone has it
                    if v.index not in chosen or follow[v.index] >= 1.0:
                        continue
                    p = to_local @ v.co
                    best = min((along_bone(b, p, start, total) for b in bones.values()), key=lambda r: r[1])
                    follow[v.index] = 1.0
                    along[v.index] = max(0.0, min(1.0, best[0]))
                    which[v.index] = index
                    hit += 1
                    continue
                share = 0.0
                place = 0.0
                for ge in v.groups:
                    bone = bones.get(names.get(ge.group))
                    if bone is None or ge.weight <= 0.0:
                        continue
                    place += ge.weight * along_bone(bone, to_local @ v.co, start, total)[0]
                    share += ge.weight
                if share <= THRESHOLD or share <= follow[v.index]:
                    continue
                follow[v.index] = min(1.0, share)
                along[v.index] = max(0.0, min(1.0, place / share))
                which[v.index] = index
                hit += 1
            if hit:
                counts[group.bone] = counts.get(group.bone, 0) + hit
        if not any(f > THRESHOLD for f in follow):
            continue
        obj.data.attributes.new(ATTR_FOLLOW, "FLOAT", "POINT").data.foreach_set("value", follow)
        obj.data.attributes.new(ATTR_ALONG, "FLOAT", "POINT").data.foreach_set("value", along)
        obj.data.attributes.new(ATTR_GROUP, "INT", "POINT").data.foreach_set("value", which)
    return counts


def _values(obj, name, default):
    attr = obj.data.attributes.get(name)
    if attr is None or len(attr.data) != len(obj.data.vertices):
        return None
    out = [default] * len(attr.data)
    attr.data.foreach_get("value", out)
    return out


def marked(meshes):
    return [o for o in meshes if not physics.is_physics_mesh(o) and _values(o, ATTR_FOLLOW, 0.0) is not None]


SWAY_PREFIX = "Head_"
SWAY_SUFFIX = "_Sway"


def _is_hair(name):
    return name.lstrip("_ ").lower().startswith("hair")


def _split_to_head(obj):
    """The strands of a hair mesh that sway, as a mesh of their own named "Head_…".

    The game runs cloth physics on clothes, cloaks, bodies and heads, but on no hair part: of the
    game's own parts with cloth not one is in the Hair slot, and hair given it did not move
    (2026-11-18). A mesh named "head…" becomes part of the race's head, which can carry it. Only
    the faces that touch a marked vertex are moved; the rest stays hair, so helmets still hide it. Returns the new mesh, or None when nothing was split off.
    """
    import bmesh
    follow = _values(obj, ATTR_FOLLOW, 0.0)
    if follow is None:
        return None
    # The faces that touch a marked vertex go; the rest stays hair. Where the two meet, the moved
    # piece's edge vertices are unmarked, so they are held and the cut stays closed.
    bm = bmesh.new()
    bm.from_mesh(obj.data)
    bm.faces.ensure_lookup_table()
    moving = {f.index for f in bm.faces if any(follow[v.index] > THRESHOLD for v in f.verts)}
    # The moved piece also takes a copy of the ring of faces around it, which the hair keeps too. Two
    # meshes that merely share an edge show hairline cracks along it (each is placed by its own bones,
    # and the last decimals differ); with the ring in both, each mesh's edge lies under the other's surface.
    edge = {v.index for f in bm.faces if f.index in moving for v in f.verts}
    ring = {f.index for f in bm.faces if f.index not in moving and any(v.index in edge for v in f.verts)}
    bm.free()
    if not moving:
        return None
    name = SWAY_PREFIX + obj.name + SWAY_SUFFIX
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
    for target, keep in ((copy, True), (obj, False)):
        bm = bmesh.new()
        bm.from_mesh(target.data)
        bm.faces.ensure_lookup_table()
        gone = [f for f in bm.faces if (f.index not in moving and f.index not in ring)] if keep else [f for f in bm.faces if f.index in moving]
        bmesh.ops.delete(bm, geom=gone, context="FACES")
        loose = [v for v in bm.verts if not v.link_faces]
        if loose:
            bmesh.ops.delete(bm, geom=loose, context="VERTS")
        bm.to_mesh(target.data)
        bm.free()
        target.data.update()
    clear([obj])
    # what is left of the hair no longer sways: no Physics group, and no physics mesh of its own
    stale = physics.group_of(obj)
    if stale is not None:
        obj.vertex_groups.remove(stale)
    leftover = bpy.data.objects.get(physics.PREFIX + obj.name)
    if leftover is not None:
        data = leftover.data
        bpy.data.objects.remove(leftover, do_unlink=True)
        if data is not None and data.users == 0:
            bpy.data.meshes.remove(data)
    # a head mesh may only hang from bones the head has: hair bones of a borrowed rig fold into the head
    head = copy.vertex_groups.get("Head_M") or copy.vertex_groups.new(name="Head_M")
    for group in [g for g in copy.vertex_groups if g.name.startswith("Hair_") or g.name.startswith("Socket_Hair_")]:
        for v in copy.data.vertices:
            for ge in v.groups:
                if ge.group == group.index and ge.weight > 0.0:
                    head.add([v.index], ge.weight, "ADD")
        copy.vertex_groups.remove(group)
    # The game's cloth meshes all carry bone weights. A piece hanging from the head alone would be
    # stored as a one-bone mesh without any, so it gets a trace of the neck.
    neck = copy.vertex_groups.get("Neck_M") or copy.vertex_groups.new(name="Neck_M")
    neck.add(range(len(copy.data.vertices)), 0.02, "ADD")
    # … and the weights of every vertex add up to 1 again
    skip = {g.index for g in copy.vertex_groups if g.name.lower() == physics.GROUP.lower()}
    for v in copy.data.vertices:
        total = sum(ge.weight for ge in v.groups if ge.group not in skip)
        if total > 1e-6 and abs(total - 1.0) > 1e-4:
            for ge in v.groups:
                if ge.group not in skip:
                    ge.weight = ge.weight / total
    if len(obj.data.vertices) == 0:
        bpy.data.objects.remove(obj, do_unlink=True)
    return copy


def build(context, meshes, bind, ratio):
    """After Convert: a physics mesh for every drawn mesh with marked vertices. Returns the physics meshes made."""
    import bmesh
    scene = context.scene
    made = []
    for obj in marked(meshes):
        if _is_hair(obj.name):
            obj = _split_to_head(obj)
            if obj is None:
                continue
        follow = _values(obj, ATTR_FOLLOW, 0.0)
        along = _values(obj, ATTR_ALONG, 0.0)
        which = _values(obj, ATTR_GROUP, -1) or [-1] * len(follow)
        moving = [i for i, f in enumerate(follow) if f > THRESHOLD]
        if len(moving) < 12:
            continue
        holds = [g.hold for g in scene.bg3mm_phys_groups]
        free = [0.0] * len(follow)
        for i in moving:
            hold = holds[which[i]] if 0 <= which[i] < len(holds) else 0.15
            # As on the game's own cloth: a held stretch at the root, a short ramp, then fully free.
            # (A slow ramp over the whole strand left nearly all of it close to held, and it did not
            # visibly move in game: on a stock robe four fifths of the physics points are fully free.)
            free[i] = max(0.0, min(1.0, (along[i] - hold) / RAMP))
        if min(free[i] for i in moving) > 0.01:
            # nothing would hold it: the first sixth of every strand stays put
            order = sorted(moving, key=lambda i: along[i])
            for i in order[:max(1, len(order) // 6)]:
                free[i] = 0.0

        # the drawn mesh follows the simulation where it belongs to a group
        group = physics.group_of(obj)
        if group is not None:
            obj.vertex_groups.remove(group)
        group = obj.vertex_groups.new(name=physics.GROUP)
        for i in moving:
            # the game's drawn cloth is all or nothing; a vertex shared with a fixed bone still gets its share
            group.add([i], 1.0 if follow[i] >= 0.5 else follow[i] * 2.0, "REPLACE")

        name = physics.PREFIX + obj.name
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
        # on the physics mesh the Physics weight is how free the point is: 0 at the roots
        pin = physics.group_of(copy)
        if pin is not None:
            copy.vertex_groups.remove(pin)
        pin = copy.vertex_groups.new(name=physics.GROUP)
        for i in moving:
            pin.add([i], free[i], "REPLACE")
        bm = bmesh.new()
        bm.from_mesh(copy.data)
        bm.verts.ensure_lookup_table()
        keep = set(moving)
        bmesh.ops.delete(bm, geom=[v for v in bm.verts if v.index not in keep], context="VERTS")
        bmesh.ops.remove_doubles(bm, verts=bm.verts, dist=0.0001)
        loose = [v for v in bm.verts if not v.link_faces]
        if loose:
            bmesh.ops.delete(bm, geom=loose, context="VERTS")
        bm.to_mesh(copy.data)
        bm.free()
        copy.data.update()
        for attr_name in (ATTR_FOLLOW, ATTR_ALONG, ATTR_GROUP):
            attr = copy.data.attributes.get(attr_name)
            if attr is not None:
                copy.data.attributes.remove(attr)
        if len(copy.data.polygons) == 0:
            bpy.data.objects.remove(copy, do_unlink=True)
            continue
        if ratio < 0.999 and len(copy.data.vertices) > 200:
            mod = copy.modifiers.new("Simplify", "DECIMATE")
            mod.ratio = ratio
            mod.use_collapse_triangulate = True
            with context.temp_override(object=copy, active_object=copy, selected_objects=[copy]):
                bpy.ops.object.modifier_apply(modifier=mod.name)
        for arm in armatures[:1]:
            bind(copy, arm)
            from . import checks
            checks.limit_and_normalize(context, copy, arm)
        copy.display_type = "WIRE"
        copy.show_in_front = True
        copy.hide_render = True
        # which swaying part this physics mesh mostly is: its settings travel to the app with it
        tally = {}
        for i in moving:
            tally[which[i]] = tally.get(which[i], 0) + 1
        copy[GROUP_PROP] = max(tally, key=tally.get) if tally else -1
        made.append(copy)
    return made


GROUP_PROP = "bg3mm_phys_group"


def settings(scene, meshes):
    """For the app: how each physics mesh moves, from the swaying part it was made of."""
    out = {}
    groups = scene.bg3mm_phys_groups
    for obj in meshes:
        if not physics.is_physics_mesh(obj):
            continue
        index = obj.get(GROUP_PROP, -1)
        if not (0 <= index < len(groups)):
            continue
        g = groups[index]
        out[obj.name] = {
            "pullBack": float(g.sway), "settle": float(g.settle), "stiffness": int(g.stiffness),
            "bend": int(g.bend), "stretch": round(float(g.stretch), 3), "wind": bool(g.wind),
        }
    return out


class BG3MM_OT_avatar_setup(bpy.types.Operator):
    bl_idname = "bg3mm.avatar_setup"
    bl_label = "Eyes and Physics"
    bl_description = (
        "Choose which of the avatar's bones are its eyes, and say whether parts of it should sway "
        "(hair strands, ribbons, strings). Do this before Convert")
    bl_options = {"REGISTER", "UNDO"}

    eye_l: StringProperty(name="Left eye", description="The bone that turns the left eye (empty = no moving eye)")
    eye_r: StringProperty(name="Right eye", description="The bone that turns the right eye (empty = no moving eye)")
    physics: BoolProperty(
        name="Parts of this avatar should sway", default=False,
        description="Ask next which bones mark the parts that move on their own in game")

    def invoke(self, context, event):
        arm = avatar_armature(context)
        if arm is None:
            self.report({"ERROR"}, "Import an avatar first.")
            return {"CANCELLED"}
        scene = context.scene
        if scene.bg3mm_eyes_chosen:
            self.eye_l, self.eye_r = scene.bg3mm_eye_l, scene.bg3mm_eye_r
        else:
            self.eye_l, self.eye_r = guess_eyes(arm)
        self.physics = len(scene.bg3mm_phys_groups) > 0
        return context.window_manager.invoke_props_dialog(self, width=440)

    def draw(self, context):
        arm = avatar_armature(context)
        layout = self.layout
        if arm is None:
            layout.label(text="No avatar.")
            return
        col = layout.column()
        col.label(text="Eyes: the bones the game should turn when the character looks around.")
        col.prop_search(self, "eye_l", arm.data, "bones", text="Left eye")
        col.prop_search(self, "eye_r", arm.data, "bones", text="Right eye")
        col.separator()
        col.prop(self, "physics")
        col.label(text="Ticked: the next window asks for the bone of each swaying part.")

    def execute(self, context):
        scene = context.scene
        scene.bg3mm_eye_l = self.eye_l
        scene.bg3mm_eye_r = self.eye_r
        scene.bg3mm_eyes_chosen = True
        self.report({"INFO"}, "Eyes: %s / %s." % (self.eye_l or "none", self.eye_r or "none"))
        if self.physics and not bpy.app.background:
            bpy.ops.bg3mm.add_sway("INVOKE_DEFAULT")
        return {"FINISHED"}


def _take_selection(context, arm, bone):
    """Remember the vertices selected in Edit Mode as the part bound to a bone. Returns how many."""
    count = 0
    was = context.mode
    if was == "EDIT_MESH":
        bpy.ops.object.mode_set(mode="OBJECT")
    for obj in avatar.avatar_meshes(context.scene, arm):
        picked = [v.index for v in obj.data.vertices if v.select]
        old = obj.vertex_groups.get(SELECTION_PREFIX + bone)
        if old is not None:
            obj.vertex_groups.remove(old)
        if not picked:
            continue
        obj.vertex_groups.new(name=SELECTION_PREFIX + bone).add(picked, 1.0, "REPLACE")
        count += len(picked)
    if was == "EDIT_MESH":
        bpy.ops.object.mode_set(mode="EDIT")
    return count


class BG3MM_OT_add_sway(bpy.types.Operator):
    bl_idname = "bg3mm.add_sway"
    bl_label = "Add a Swaying Part"
    bl_description = (
        "Name the bone a part hangs from, say which part of the model moves with it, and how it moves. "
        "The part sways on its own in game. Do this before Convert")
    bl_options = {"REGISTER", "UNDO"}

    bone: StringProperty(name="Bone", description="The bone the part hangs from; bones under it belong to it too")
    another: BoolProperty(name="Add another after this one", default=False)

    def invoke(self, context, event):
        if avatar_armature(context) is None:
            self.report({"ERROR"}, "Import an avatar first (swaying parts are chosen before Convert).")
            return {"CANCELLED"}
        return context.window_manager.invoke_props_dialog(self, width=460)

    def draw(self, context):
        arm = avatar_armature(context)
        layout = self.layout
        if arm is None:
            layout.label(text="No avatar.")
            return
        col = layout.column()
        col.label(text="1. The bone the part hangs from (the bones under it come along).")
        col.prop_search(self, "bone", arm.data, "bones", text="Bone")
        col.separator()
        col.label(text="2. Which part of the model moves with it.")
        col.prop(self, "bind", text="")
        if self.bind == "MATERIAL":
            col.prop_search(self, "material", bpy.data, "materials", text="Material")
        elif self.bind == "MESH":
            col.prop_search(self, "mesh", context.scene, "objects", text="Mesh")
        elif self.bind == "SELECTION":
            col.label(text="Select the vertices in Edit Mode first, then press OK.", icon="INFO")
        col.separator()
        col.label(text="3. How it moves (can be changed later, here or in the Mod Maker).")
        col.prop(self, "hold")
        col.prop(self, "sway")
        col.prop(self, "settle")
        col.prop(self, "stiffness")
        col.prop(self, "bend")
        col.prop(self, "stretch")
        col.prop(self, "wind")
        col.separator()
        col.prop(self, "another")

    def execute(self, context):
        scene = context.scene
        arm = avatar_armature(context)
        bone = self.bone.strip()
        if arm is None or bone not in arm.data.bones:
            self.report({"ERROR"}, "Choose one of the avatar's bones.")
            return {"CANCELLED"}
        if self.bind == "MATERIAL" and self.material not in bpy.data.materials:
            self.report({"ERROR"}, "Choose the material of the part.")
            return {"CANCELLED"}
        if self.bind == "MESH" and self.mesh not in scene.objects:
            self.report({"ERROR"}, "Choose the mesh of the part.")
            return {"CANCELLED"}
        picked = None
        if self.bind == "SELECTION":
            picked = _take_selection(context, arm, bone)
            if picked == 0:
                self.report({"ERROR"}, "No vertices are selected. Select the part in Edit Mode, then add it again.")
                return {"CANCELLED"}
        item = next((g for g in scene.bg3mm_phys_groups if g.bone == bone), None) or scene.bg3mm_phys_groups.add()
        item.name = bone
        item.bone = bone
        for key in ("bind", "material", "mesh", "hold", "sway", "settle", "stiffness", "bend", "stretch", "wind"):
            setattr(item, key, getattr(self, key))
        self.report({"INFO"}, "%s sways%s. Press Convert when all parts are added." % (
            bone, "" if picked is None else " (%d vertices)" % picked))
        if self.another and not bpy.app.background:
            bpy.ops.bg3mm.add_sway("INVOKE_DEFAULT")
        return {"FINISHED"}


BG3MM_OT_add_sway.__annotations__.update(_settings_props())


class BG3MM_OT_remove_sway(bpy.types.Operator):
    bl_idname = "bg3mm.remove_sway"
    bl_label = "Remove Swaying Part"
    bl_description = "Take this part off the list of parts that sway"
    bl_options = {"REGISTER", "UNDO"}

    index: IntProperty(default=-1)

    def execute(self, context):
        groups = context.scene.bg3mm_phys_groups
        if 0 <= self.index < len(groups):
            groups.remove(self.index)
        return {"FINISHED"}


class BG3MM_OT_physics_from_bones(bpy.types.Operator):
    bl_idname = "bg3mm.physics_from_bones"
    bl_label = "Rebuild Physics From Bones"
    bl_description = "Make the physics meshes again from the parts marked at Convert (after changing how much is held)"
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        from . import checks, outfit_meshes
        scene = context.scene
        made = build(context, outfit_meshes(scene), checks.bind_to_armature, scene.bg3mm_physics_detail)
        if not made:
            self.report({"WARNING"}, "No mesh has parts marked to sway. Choose the bones before Convert.")
            return {"CANCELLED"}
        self.report({"INFO"}, "Made %s." % ", ".join(o.name for o in made))
        return {"FINISHED"}


def draw(layout, context):
    """The swaying parts, for the side panel."""
    scene = context.scene
    arm = avatar_armature(context)
    if arm is not None:
        row = layout.row(align=True)
        row.operator("bg3mm.avatar_setup", text="Eyes…", icon="HIDE_OFF")
        row.operator("bg3mm.add_sway", text="Add Swaying Part…", icon="ADD")
    for index, group in enumerate(scene.bg3mm_phys_groups):
        box = layout.box()
        row = box.row(align=True)
        how = dict((i[0], i[1]) for i in BIND_ITEMS).get(group.bind, "")
        row.label(text="%s  (%s)" % (group.bone, how.lower()), icon="FORCE_WIND")
        row.operator("bg3mm.remove_sway", text="", icon="X").index = index
        col = box.column(align=True)
        col.prop(group, "hold")
        col.prop(group, "sway")
        col.prop(group, "settle")
        col.prop(group, "stiffness")
        col.prop(group, "bend")
        col.prop(group, "stretch")
        col.prop(group, "wind")
    from . import outfit_meshes
    if marked(outfit_meshes(scene)):
        layout.operator("bg3mm.physics_from_bones", icon="MOD_CLOTH")
        sub = layout.row()
        sub.scale_y = 0.7
        sub.label(text="“Held” needs a rebuild; the rest goes with Send.")


CLASSES = (BG3MM_PhysGroup, BG3MM_OT_avatar_setup, BG3MM_OT_add_sway, BG3MM_OT_remove_sway, BG3MM_OT_physics_from_bones)


def register():
    for cls in CLASSES:
        bpy.utils.register_class(cls)
    bpy.types.Scene.bg3mm_phys_groups = CollectionProperty(type=BG3MM_PhysGroup)
    bpy.types.Scene.bg3mm_eye_l = StringProperty(name="Left eye bone")
    bpy.types.Scene.bg3mm_eye_r = StringProperty(name="Right eye bone")
    bpy.types.Scene.bg3mm_eyes_chosen = BoolProperty(default=False)


def unregister():
    for name in ("bg3mm_phys_groups", "bg3mm_eye_l", "bg3mm_eye_r", "bg3mm_eyes_chosen"):
        if hasattr(bpy.types.Scene, name):
            delattr(bpy.types.Scene, name)
    for cls in reversed(CLASSES):
        bpy.utils.unregister_class(cls)
