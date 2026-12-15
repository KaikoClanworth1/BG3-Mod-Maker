"""A model of your own for a weapon, a shield or an instrument.

The game's weapons are a model on a tiny skeleton whose bones say where the hand holds it
(Dummy_Attachment) and how it hangs when put away (Dummy_Sheath). The session brings in the game item
the new one is a copy of: its skeleton is kept, its model is only there to line the new one up with.
"""

import json
import os
import urllib.error
import urllib.request

import bpy
from bpy.props import BoolProperty, StringProperty
from bpy_extras.io_utils import ImportHelper

ROLE_PROP = "bg3mm_role"
REF = "propref"  # the game item's own model: a guide, never sent
ARM = "proparm"  # its skeleton: sent, unchanged
GROUP_HINT = "bg3mm_prop_bound"


def is_prop(session):
    return bool(session) and session.get("kind") == "prop"


def armature(scene):
    for obj in scene.objects:
        if obj.type == "ARMATURE" and obj.get(ROLE_PROP) == ARM:
            return obj
    return None


def reference_meshes(scene):
    return [o for o in scene.objects if o.type == "MESH" and o.get(ROLE_PROP) == REF]


def own_meshes(scene):
    """Every visible mesh that is not the game item's own."""
    result = []
    for o in scene.objects:
        if o.type != "MESH" or o.get(ROLE_PROP) in (REF, "ref"):
            continue
        try:
            if o.hide_get() or o.hide_viewport:
                continue
        except RuntimeError:
            continue
        result.append(o)
    return result


def root_bone(arm):
    """The bone everything hangs from: the model is carried by it, as one rigid piece."""
    roots = [b for b in arm.data.bones if b.parent is None]
    return roots[0] if roots else None


def load(context, session, import_glb):
    """Bring in the game item once; a saved file already has it."""
    scene = context.scene
    if armature(scene) is not None:
        return
    for obj in list(scene.objects):
        if obj.type in {"CAMERA", "LIGHT"} or obj.name == "Cube":
            bpy.data.objects.remove(obj, do_unlink=True)
    path = session.get("propGlb")
    if not path or not os.path.isfile(path):
        raise RuntimeError("The game item to line the model up with was not found: %s" % path)
    for obj in import_glb(path):
        if obj.type == "ARMATURE":
            obj[ROLE_PROP] = ARM
            obj.name = "Game item skeleton"
            obj.show_in_front = True
            obj.data.display_type = "STICK"
        elif obj.type == "MESH":
            obj[ROLE_PROP] = REF
            obj.display_type = "WIRE"
            obj.hide_select = True
            obj.show_in_front = False
        else:
            obj.hide_set(True)
    # A model made earlier for this item comes back in, to carry on with.
    seed = session.get("seedGlb")
    if seed and os.path.isfile(seed):
        arm = armature(scene)
        for obj in import_glb(seed):
            if obj.type == "MESH":
                for mod in list(obj.modifiers):
                    if mod.type == "ARMATURE":
                        obj.modifiers.remove(mod)
                world = obj.matrix_world.copy()
                obj.parent = None
                obj.matrix_world = world
                obj.vertex_groups.clear()
            else:
                bpy.data.objects.remove(obj, do_unlink=True)
        if arm is not None:
            context.view_layer.objects.active = arm


def bind(context, meshes, arm):
    """Hang every mesh on the skeleton's root bone, whole: transforms applied, one group, weight 1."""
    bone = root_bone(arm)
    if bone is None:
        raise RuntimeError("The game item's skeleton has no bones.")
    for obj in meshes:
        world = obj.matrix_world.copy()
        obj.parent = None
        obj.matrix_world = world
        if obj.data.users > 1:
            obj.data = obj.data.copy()
        mirrored = obj.matrix_world.determinant() < 0
        obj.data.transform(obj.matrix_world)
        obj.matrix_world.identity()
        if mirrored:
            obj.data.flip_normals()
        for mod in list(obj.modifiers):
            if mod.type == "ARMATURE":
                obj.modifiers.remove(mod)
        obj.vertex_groups.clear()
        group = obj.vertex_groups.new(name=bone.name)
        group.add(range(len(obj.data.vertices)), 1.0, "REPLACE")
        mod = obj.modifiers.new("Armature", "ARMATURE")
        mod.object = arm
        obj.parent = arm
        obj[GROUP_HINT] = 1


def check(scene, meshes):
    results = []

    def add(check_id, label, status, message=None):
        results.append({"check": check_id, "label": label, "status": status, "message": message})

    if not meshes:
        add("meshes", "A model to send", "error", "There is no model yet. Import one or make one; the game item's own model is only a guide.")
        return results
    add("meshes", "A model to send", "ok", "%d mesh(es)" % len(meshes))
    no_uv = [o.name for o in meshes if not o.data.uv_layers]
    add("uv", "UV maps", "warning" if no_uv else "ok", ("No UV map on: %s. They will show a flat colour." % ", ".join(no_uv)) if no_uv else None)
    tris = 0
    for o in meshes:
        o.data.calc_loop_triangles()
        tris += len(o.data.loop_triangles)
    add("size", "Detail", "warning" if tris > 60000 else "ok",
        "%d triangles%s" % (tris, ". The game's own weapons are 2,000 to 15,000; this may slow the game down." if tris > 60000 else ""))
    refs = reference_meshes(scene)
    if refs:
        def extent(objs):
            pts = [o.matrix_world @ v.co for o in objs for v in o.data.vertices]
            if not pts:
                return 0.0
            return max(max(p[i] for p in pts) - min(p[i] for p in pts) for i in range(3))
        game, own = extent(refs), extent(meshes)
        if game > 0 and own > 0 and (own > game * 4 or own < game / 4):
            add("scale", "Size", "warning", "The model is %.2f m long and the game item %.2f m. Scale it to match unless that is meant." % (own, game))
        else:
            add("scale", "Size", "ok", "%.2f m (the game item: %.2f m)" % (own, game))
    return results


class BG3MM_OT_prop_import(bpy.types.Operator, ImportHelper):
    bl_idname = "bg3mm.prop_import"
    bl_label = "Import a Model"
    bl_description = "Bring in a model file (FBX, OBJ, GLB) to use as this item. Then move, turn and scale it until it lies over the game item"

    filter_glob: StringProperty(default="*.fbx;*.obj;*.glb;*.gltf", options={"HIDDEN"})

    def execute(self, context):
        ext = os.path.splitext(self.filepath)[1].lower()
        before = set(bpy.data.objects)
        try:
            if ext == ".fbx":
                bpy.ops.import_scene.fbx(filepath=self.filepath)
            elif ext == ".obj":
                bpy.ops.wm.obj_import(filepath=self.filepath)
            elif ext in {".glb", ".gltf"}:
                bpy.ops.import_scene.gltf(filepath=self.filepath)
            else:
                self.report({"ERROR"}, "Unsupported file type: %s" % ext)
                return {"CANCELLED"}
        except Exception as exc:
            self.report({"ERROR"}, "Could not import the file: %s" % exc)
            return {"CANCELLED"}
        new = [o for o in bpy.data.objects if o not in before]
        meshes = [o for o in new if o.type == "MESH"]
        # Only the meshes are of use; a rig the file came with would fight the game item's skeleton.
        for obj in meshes:
            world = obj.matrix_world.copy()
            for mod in list(obj.modifiers):
                if mod.type == "ARMATURE":
                    obj.modifiers.remove(mod)
            obj.parent = None
            obj.matrix_world = world
        for obj in new:
            if obj.type != "MESH":
                bpy.data.objects.remove(obj, do_unlink=True)
        for o in context.view_layer.objects:
            o.select_set(False)
        for obj in meshes:
            obj.select_set(True)
        if meshes:
            context.view_layer.objects.active = meshes[0]
        self.report({"INFO"}, "%d mesh(es) imported. Line them up with the game item (wireframe)" % len(meshes))
        return {"FINISHED"}


class BG3MM_OT_prop_guide(bpy.types.Operator):
    bl_idname = "bg3mm.prop_guide"
    bl_label = "Show / Hide the Game Item"
    bl_description = "Show or hide the game item's own model, the guide for where the hand holds the item and how big it is"

    def execute(self, context):
        refs = reference_meshes(context.scene)
        hide = any(not o.hide_get() for o in refs)
        for o in refs:
            o.hide_set(hide)
        return {"FINISHED"}


class BG3MM_OT_prop_send(bpy.types.Operator):
    bl_idname = "bg3mm.prop_send"
    bl_label = "Send Back to Mod Maker"
    bl_description = "Check the model, export it on the game item's skeleton and hand it to BG3 Mod Maker"

    def execute(self, context):
        from . import checks, read_session
        scene = context.scene
        session = read_session(scene)
        if not is_prop(session):
            self.report({"ERROR"}, "This file is not linked to a BG3 Mod Maker item model. Launch Blender from the app.")
            return {"CANCELLED"}
        arm = armature(scene)
        if arm is None:
            self.report({"ERROR"}, "The game item's skeleton is missing from this file. Launch Blender from the app again.")
            return {"CANCELLED"}
        if context.mode != "OBJECT":
            bpy.ops.object.mode_set(mode="OBJECT")
        meshes = own_meshes(scene)
        results = check(scene, meshes)
        scene["bg3mm_results"] = json.dumps(results)
        if any(r["status"] == "error" for r in results):
            self.report({"ERROR"}, "Fix the failed checks first (see the BG3 Mod Maker panel)")
            return {"CANCELLED"}
        try:
            bind(context, meshes, arm)
            out_path = session["outGlb"]
            os.makedirs(os.path.dirname(out_path), exist_ok=True)
            checks.export_glb(context, meshes, arm, out_path)
        except Exception as exc:
            self.report({"ERROR"}, "Export failed: %s" % exc)
            return {"CANCELLED"}
        if bpy.data.filepath:
            bpy.ops.wm.save_mainfile()
        payload = {"token": session["token"], "glbPath": out_path, "meshNames": [m.name for m in meshes], "validation": results}
        try:
            req = urllib.request.Request(session["submitUrl"], data=json.dumps(payload).encode("utf-8"),
                                         headers={"Content-Type": "application/json"}, method="POST")
            with urllib.request.urlopen(req, timeout=120) as resp:
                body = json.loads(resp.read().decode("utf-8") or "{}")
        except urllib.error.HTTPError as exc:
            detail = exc.read().decode("utf-8", "replace")
            try:
                detail = json.loads(detail).get("error", detail)
            except ValueError:
                pass
            self.report({"ERROR"}, "Mod Maker rejected the model: %s" % detail)
            return {"CANCELLED"}
        except (urllib.error.URLError, OSError) as exc:
            self.report({"ERROR"}, "Could not reach BG3 Mod Maker (is the app still open?): %s" % exc)
            return {"CANCELLED"}
        scene["bg3mm_last_sent"] = body.get("message", "Sent")
        self.report({"INFO"}, "Sent to BG3 Mod Maker")
        return {"FINISHED"}


def draw(layout, scene, session, icons, wrap):
    box = layout.box()
    box.label(text=session.get("itemName", "Item"), icon="MOD_BUILD")
    box.label(text="Mod: %s" % session.get("projectName", ""))
    box.label(text="Copy of: %s" % session.get("bodyLabel", ""))

    col = layout.column(align=True)
    col.operator("bg3mm.prop_import", icon="IMPORT")
    col.operator("bg3mm.prop_guide", icon="HIDE_OFF")
    tips = layout.box()
    for line in wrap(
            "The wireframe is the game item. Put your model over it: same place, same direction, about the same size. "
            "Where the game item's grip is, the hand will hold yours. Everything visible except the wireframe is sent.", 44):
        tips.label(text=line)

    raw = scene.get("bg3mm_results")
    if raw:
        try:
            results = json.loads(raw)
        except ValueError:
            results = []
        checks_box = layout.box()
        for r in results:
            checks_box.label(text=r["label"], icon=icons.get(r["status"], "DOT"))
            if r.get("message"):
                for line in wrap(r["message"], 44):
                    checks_box.label(text="    " + line)
    layout.operator("bg3mm.prop_send", icon="EXPORT")
    if scene.get("bg3mm_last_sent"):
        layout.label(text=scene["bg3mm_last_sent"], icon="CHECKMARK")


CLASSES = (BG3MM_OT_prop_import, BG3MM_OT_prop_guide, BG3MM_OT_prop_send)
