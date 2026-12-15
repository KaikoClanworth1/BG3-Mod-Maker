"""Bring any rigged model of the game into the scene, found by plain words.

"female tiefling base", "gnome", "hag", "goblin", "halfling male hair"... The app looks the words
up in the game's files and hands the chosen model over with the skeleton it is bound to.
"""

import json
import os
import re
import urllib.error
import urllib.parse
import urllib.request

import bpy
from bpy_extras.io_utils import ImportHelper

ROLE_PROP = "bg3mm_role"
REFERENCE = "ref"            # brought in to look at or copy from: never sent
COLLECTION = "BG3 Game Models"

_FOUND = {"query": None, "models": [], "total": 0}
_enum = []  # keeps the enum strings alive for Blender


def _url(session, name, **query):
    base = session["submitUrl"].rsplit("/", 1)[0] + "/" + name
    query["token"] = session["token"]
    return base + "?" + urllib.parse.urlencode(query)


def _get(url):
    try:
        with urllib.request.urlopen(url, timeout=600) as resp:
            return json.loads(resp.read().decode("utf-8"))
    except urllib.error.HTTPError as exc:
        detail = exc.read().decode("utf-8", "replace")
        try:
            detail = json.loads(detail).get("error", detail)
        except ValueError:
            pass
        raise RuntimeError(detail)


_GUID = re.compile(r"[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}", re.IGNORECASE)
_GUID_BARE = re.compile(r"[0-9a-f]{32}", re.IGNORECASE)


def id_candidates(text):
    """The keys to try for what was pasted, best first.

    A GUID (0f361d27-cdf3-093b-f6dd-66b7cbfd17bc) is matched in any case, with or without braces or
    quotes, written without dashes, or inside a pasted line of a game file such as
    value="0f361d27-..." or a name ending in _0f361d27-...; it is sent in lower case.
    """
    key = (text or "").strip()
    bare = key.strip("\"'{}() \t")
    if _GUID.fullmatch(bare):
        return [bare.lower()]
    if _GUID_BARE.fullmatch(bare):
        b = bare.lower()
        return ["%s-%s-%s-%s-%s" % (b[:8], b[8:12], b[12:16], b[16:20], b[20:])]
    found = []
    for m in _GUID.finditer(key):
        g = m.group(0).lower()
        if g not in found:
            found.append(g)
    # the text as given may be an exact name that happens to hold a GUID: try it first
    return ([key] if key else []) + found


def bring_in_any(context, session, text, reference, import_glb):
    """bring_in with the first key from id_candidates the app knows; returns (meshes, armatures)."""
    keys = id_candidates(text)
    if not keys:
        raise RuntimeError("Nothing to look up")
    error = None
    tried = set()
    for key in keys:
        try:
            return bring_in(context, session, key, reference, import_glb)
        except RuntimeError as exc:  # the app said no; a dead connection is not retried
            error = exc
            tried.add(key)
    # The direct lookup did not know a GUID: look for it the way the search box does, and take the
    # model whose id holds it, or the only model found.
    for guid in [k for k in keys if _GUID.fullmatch(k)]:
        for query in (guid, guid.replace("-", "")):
            try:
                found = _get(_url(session, "models", q=query)).get("models", [])
            except RuntimeError:
                continue
            ids = [m.get("id") for m in found if m.get("id")]
            hit = [i for i in ids if guid in i.lower() or guid.replace("-", "") in i.lower()]
            pick = hit[0] if hit else (ids[0] if len(ids) == 1 else None)
            if pick and pick not in tried:
                tried.add(pick)
                try:
                    return bring_in(context, session, pick, reference, import_glb)
                except RuntimeError as exc:
                    error = exc
        error = RuntimeError("the app has no model for %s, by id or by search (%s)" % (guid, error))
    raise error


def search(session, query):
    data = _get(_url(session, "models", q=query))
    _FOUND["query"] = query
    _FOUND["models"] = data.get("models", [])
    _FOUND["total"] = data.get("total", 0)
    return _FOUND["models"]


def items(self, context):
    global _enum
    _enum = [(m["id"], m["label"], m.get("slot") or "", i) for i, m in enumerate(_FOUND["models"])]
    return _enum or [("", "Search first", "", 0)]


def reference_meshes(scene):
    return [o for o in scene.objects if o.type == "MESH" and o.get(ROLE_PROP) == REFERENCE]


def bring_in(context, session, model_id, reference, import_glb):
    """Import the model; returns (meshes, armatures)."""
    info = _get(_url(session, "model", id=model_id))
    # one model, or a whole character: every piece it is drawn from
    paths = info.get("glbs") or [info.get("glb")]
    if not paths or any(not p or not os.path.isfile(p) for p in paths):
        raise RuntimeError("The app could not prepare that model.")
    label = info.get("name") or "Game model"
    scene = context.scene
    collection = bpy.data.collections.get(COLLECTION)
    if collection is None:
        collection = bpy.data.collections.new(COLLECTION)
        scene.collection.children.link(collection)
    meshes, armatures = [], []
    imported = []
    for path in paths:
        imported.extend(import_glb(path))
    for obj in imported:
        if obj.type == "MESH":
            meshes.append(obj)
            if reference:
                obj[ROLE_PROP] = REFERENCE
        elif obj.type == "ARMATURE":
            armatures.append(obj)
            obj.name = label + " skeleton"
            obj.data.display_type = "STICK"
            if reference:
                obj[ROLE_PROP] = REFERENCE
        else:
            obj.hide_set(True)
        # a reference lives in its own collection, out of the way of the work
        if reference:
            for c in list(obj.users_collection):
                c.objects.unlink(obj)
            collection.objects.link(obj)
    return meshes, armatures


class BG3MM_OT_model_search(bpy.types.Operator):
    bl_idname = "bg3mm.model_search"
    bl_label = "Search"
    bl_description = "Find models of the game by plain words: female, male, strong, tiefling, gnome, hag, goblin, base, head, hair, armour…"

    def execute(self, context):
        from . import read_session
        session = read_session(context.scene)
        if session is None:
            self.report({"ERROR"}, "This file is not linked to BG3 Mod Maker. Launch Blender from the app.")
            return {"CANCELLED"}
        try:
            found = search(session, context.scene.bg3mm_model_query or "")
        except (RuntimeError, urllib.error.URLError, OSError, ValueError) as exc:
            self.report({"ERROR"}, "Could not search the game's models (is the app still open?): %s" % exc)
            return {"CANCELLED"}
        if found:
            try:
                context.scene.bg3mm_model = found[0]["id"]
            except TypeError:
                pass
        self.report({"INFO"}, "%d model(s) found" % len(found))
        return {"FINISHED"}


class BG3MM_OT_model_import(bpy.types.Operator):
    bl_idname = "bg3mm.model_import"
    bl_label = "Import the Model"
    bl_description = "Bring the chosen game model into the scene, with the skeleton it is rigged to"

    def execute(self, context):
        from . import _import_glb, read_session
        scene = context.scene
        session = read_session(scene)
        if session is None:
            self.report({"ERROR"}, "This file is not linked to BG3 Mod Maker. Launch Blender from the app.")
            return {"CANCELLED"}
        model_id = scene.bg3mm_model
        if not model_id:
            self.report({"ERROR"}, "Search and pick a model first")
            return {"CANCELLED"}
        if context.mode != "OBJECT":
            bpy.ops.object.mode_set(mode="OBJECT")
        try:
            meshes, armatures = bring_in(context, session, model_id, scene.bg3mm_model_reference, _import_glb)
        except (RuntimeError, urllib.error.URLError, OSError, ValueError) as exc:
            self.report({"ERROR"}, "Could not import the model: %s" % exc)
            return {"CANCELLED"}
        for o in context.view_layer.objects:
            o.select_set(False)
        for o in meshes:
            try:
                o.select_set(True)
            except RuntimeError:
                pass
        if meshes:
            context.view_layer.objects.active = meshes[0]
        bones = sum(len(a.data.bones) for a in armatures)
        self.report({"INFO"}, "%d mesh(es) on a skeleton of %d bones%s" % (len(meshes), bones, " (reference: not sent)" if scene.bg3mm_model_reference else ""))
        return {"FINISHED"}


class BG3MM_OT_model_import_id(bpy.types.Operator):
    bl_idname = "bg3mm.model_import_id"
    bl_label = "Import by ID"
    bl_description = "Bring in the game model with this id or exact name, or a whole character by its character-visual id (head, hair and clothing together), each with the skeleton it is rigged to"

    def execute(self, context):
        from . import _import_glb, read_session
        scene = context.scene
        session = read_session(scene)
        if session is None:
            self.report({"ERROR"}, "This file is not linked to BG3 Mod Maker. Launch Blender from the app.")
            return {"CANCELLED"}
        key = (scene.bg3mm_model_id or "").strip()
        if not key:
            self.report({"ERROR"}, "Paste a model's id or its exact name first")
            return {"CANCELLED"}
        if context.mode != "OBJECT":
            bpy.ops.object.mode_set(mode="OBJECT")
        try:
            meshes, armatures = bring_in_any(context, session, key, scene.bg3mm_model_reference, _import_glb)
        except (RuntimeError, urllib.error.URLError, OSError, ValueError) as exc:
            self.report({"ERROR"}, "Could not import the model: %s" % exc)
            return {"CANCELLED"}
        for o in context.view_layer.objects:
            o.select_set(False)
        for o in meshes:
            try:
                o.select_set(True)
            except RuntimeError:
                pass
        if meshes:
            context.view_layer.objects.active = meshes[0]
        self.report({"INFO"}, "%d mesh(es) on a skeleton of %d bones" % (len(meshes), sum(len(a.data.bones) for a in armatures)))
        return {"FINISHED"}


class BG3MM_OT_model_import_gr2(bpy.types.Operator, ImportHelper):
    bl_idname = "bg3mm.model_import_gr2"
    bl_label = "Import a GR2 File"
    bl_description = "Pick a .GR2 model file (unpacked from the game, or any other) and bring it in with its skeleton. The app converts it"

    filename_ext = ".gr2"
    filter_glob: bpy.props.StringProperty(default="*.gr2;*.GR2", options={"HIDDEN"})

    def execute(self, context):
        from . import _import_glb, read_session
        scene = context.scene
        session = read_session(scene)
        if session is None:
            self.report({"ERROR"}, "This file is not linked to BG3 Mod Maker. Launch Blender from the app.")
            return {"CANCELLED"}
        if context.mode != "OBJECT":
            bpy.ops.object.mode_set(mode="OBJECT")
        try:
            meshes, armatures = bring_in(context, session, self.filepath, scene.bg3mm_model_reference, _import_glb)
        except (RuntimeError, urllib.error.URLError, OSError, ValueError) as exc:
            self.report({"ERROR"}, "Could not import the file: %s" % exc)
            return {"CANCELLED"}
        for o in context.view_layer.objects:
            o.select_set(False)
        for o in meshes:
            try:
                o.select_set(True)
            except RuntimeError:
                pass
        if meshes:
            context.view_layer.objects.active = meshes[0]
        self.report({"INFO"}, "%d mesh(es) on a skeleton of %d bones" % (len(meshes), sum(len(a.data.bones) for a in armatures)))
        return {"FINISHED"}


class BG3MM_OT_model_clear(bpy.types.Operator):
    bl_idname = "bg3mm.model_clear"
    bl_label = "Remove References"
    bl_description = "Remove every game model that was brought in as a reference"

    def execute(self, context):
        gone = [o for o in context.scene.objects if o.get(ROLE_PROP) == REFERENCE]
        for obj in gone:
            bpy.data.objects.remove(obj, do_unlink=True)
        self.report({"INFO"}, "%d object(s) removed" % len(gone))
        return {"FINISHED"}


def draw(layout, scene):
    box = layout.box()
    box.label(text="Game models", icon="OUTLINER_OB_ARMATURE")
    row = box.row(align=True)
    row.prop(scene, "bg3mm_model_query", text="", icon="VIEWZOOM")
    row.operator(BG3MM_OT_model_search.bl_idname, text="", icon="PLAY")
    if _FOUND["query"] is None:
        hint = box.column(align=True)
        hint.scale_y = 0.7
        hint.label(text="e.g. female tiefling base, gnome,")
        hint.label(text="hag, goblin, halfling male hair")
    elif not _FOUND["models"]:
        box.label(text="Nothing found. Try fewer words.")
    else:
        box.prop(scene, "bg3mm_model", text="")
        sub = box.row()
        sub.scale_y = 0.7
        sub.label(text="%d found%s" % (len(_FOUND["models"]), " (first 200; add a word)" if len(_FOUND["models"]) >= 200 else ""))
        box.prop(scene, "bg3mm_model_reference")
        box.operator(BG3MM_OT_model_import.bl_idname, icon="IMPORT")
    row = box.row(align=True)
    row.prop(scene, "bg3mm_model_id", text="", icon="COPY_ID")
    row.operator(BG3MM_OT_model_import_id.bl_idname, text="", icon="IMPORT")
    box.operator(BG3MM_OT_model_import_gr2.bl_idname, icon="FILE_FOLDER")
    if _FOUND["query"] is None or not _FOUND["models"]:
        box.prop(scene, "bg3mm_model_reference")
    if any(o.get(ROLE_PROP) == REFERENCE for o in scene.objects):
        box.operator(BG3MM_OT_model_clear.bl_idname, icon="TRASH")


def register_props():
    bpy.types.Scene.bg3mm_model_query = bpy.props.StringProperty(
        name="Find", description="Words to look for: female, male, strong, tiefling, gnome, hag, goblin, base, head, hair, armour… or part of a file name",
        default="")
    bpy.types.Scene.bg3mm_model_id = bpy.props.StringProperty(
        name="ID", description="A game model's id or exact name (e.g. HUM_F_NKD_Body_A), a GUID such as 0f361d27-cdf3-093b-f6dd-66b7cbfd17bc (braces, quotes, any case or a pasted line from a game file are fine), or a character's id (its character-visual id) to bring in everything that character is drawn from",
        default="")
    bpy.types.Scene.bg3mm_model = bpy.props.EnumProperty(
        name="Model", description="The game model to bring in", items=items)
    bpy.types.Scene.bg3mm_model_reference = bpy.props.BoolProperty(
        name="Reference only",
        description=("On: the model is only there to look at, measure against or copy from, and is never sent to the app. "
                     "Off: its meshes become part of what you are making and are sent with it"),
        default=True)


def unregister_props():
    del bpy.types.Scene.bg3mm_model_query
    del bpy.types.Scene.bg3mm_model_id
    del bpy.types.Scene.bg3mm_model
    del bpy.types.Scene.bg3mm_model_reference


CLASSES = (BG3MM_OT_model_search, BG3MM_OT_model_import, BG3MM_OT_model_import_id, BG3MM_OT_model_import_gr2, BG3MM_OT_model_clear)
