"""Startup script passed to Blender by BG3 Mod Maker.

    blender.exe [file.blend] --python bootstrap.py -- --session <session.json>

Installs/updates the bridge add-on into the user's Blender add-ons folder, enables it,
then links the scene to the mod maker item described by the session file.
"""

import os
import shutil
import sys

import bpy
import addon_utils

ADDON = "bg3_modmaker"


def _args():
    argv = sys.argv
    argv = argv[argv.index("--") + 1:] if "--" in argv else []
    out = {}
    i = 0
    while i < len(argv):
        if argv[i].startswith("--") and i + 1 < len(argv):
            out[argv[i][2:]] = argv[i + 1]
            i += 2
        else:
            i += 1
    return out


def install_addon():
    src = os.path.join(os.path.dirname(os.path.abspath(__file__)), ADDON)
    dst_root = bpy.utils.user_resource("SCRIPTS", path="addons", create=True)
    dst = os.path.join(dst_root, ADDON)
    # Always refresh: the app and the add-on are versioned together. Blender has usually loaded the
    # previous copy already; unload it completely, or its sub-modules would stay at the old version.
    try:
        addon_utils.disable(ADDON, default_set=False)
    except Exception:
        pass
    for name in [m for m in sys.modules if m == ADDON or m.startswith(ADDON + ".")]:
        del sys.modules[name]
    if os.path.isdir(dst):
        shutil.rmtree(dst)
    shutil.copytree(src, dst, ignore=shutil.ignore_patterns("__pycache__"))
    if dst_root not in sys.path:
        sys.path.append(dst_root)
    addon_utils.modules_refresh()
    addon_utils.enable(ADDON, default_set=True, persistent=True)
    if not bpy.app.background:
        bpy.ops.wm.save_userpref()


def main():
    args = _args()
    install_addon()
    session = args.get("session")
    if session:
        import bg3_modmaker

        bg3_modmaker.load_session(bpy.context, session)


main()
