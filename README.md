# BG3 Mod Maker

**Make Baldur's Gate 3 mods without hand-editing game files.** By Kaiko.

Fit your own clothing and armour to the game's real bodies in Blender, make a race with its own body, add hair,
spells, feats and dyes, then press one button to build the mod, install it and start the game.

![The app's first screen](docs/screenshots/01-welcome.png)

> **Windows 10 or 11 (64-bit) · Baldur's Gate 3, Patch 8 · free**
>
> A fan-made tool. Not made, endorsed or supported by Larian Studios or Wizards of the Coast.

**Also on Nexus Mods:** https://www.nexusmods.com/baldursgate3/mods/28533

---

## Install

1. Go to the [**Releases**](../../releases/latest) page and download **`BG3ModMakerSetup-1.0.0.exe`**.
2. Run it. Windows may show a blue *"Windows protected your PC"* box, because the setup file is not signed.
   Click **More info**, then **Run anyway**.
3. Press **Install**. It takes under a minute and needs no administrator rights.
4. Start **BG3 Mod Maker** from the Start menu or the desktop shortcut.

That is all. The first time it starts, the app looks for your game by itself. If it cannot find it, it asks you
to point at the game's folder.

**What the installer does**

- Puts the app in your own user folder (`%LOCALAPPDATA%\Programs\BG3 Mod Maker`).
- Downloads one small file (about 6 MB) from [LSLib's official release page](https://github.com/Norbyte/lslib/releases):
  the reader for the game's model files. If you are offline, the app offers to fetch it later.
- Adds a Start menu shortcut and, if you leave the box ticked, a desktop shortcut.
- Lists the app under *Settings → Apps → Installed apps*, where you can uninstall it.

It does **not** change your game files.

### What you need

| | |
|---|---|
| **Baldur's Gate 3** | Patch 8, installed on the same PC (Steam or GOG) |
| **Blender 4.2 or newer** | Only for things with a 3D model (clothes, armour, hair, bodies). Free from [blender.org](https://www.blender.org/download/). The mod maker installs its own Blender add-on for you. |
| **BG3 Script Extender** | Optional. Needed only for a few extras (voices, blinking, the debug log). |
| **Microsoft Edge WebView2** | Already part of Windows 11 and up-to-date Windows 10. |

---

## How a mod gets made

The steps run down the left side of the app, in order. Steps that do not apply to what you are making are greyed out.

### 1. Create a mod, then choose what to make

![Choosing what to make](docs/screenshots/03-choose.png)

Things with a 3D model go through Blender. Rules such as **spells, feats, classes, dyes and traits** are made right
in the app and need no Blender at all.

### 2. Choose who wears it

<img src="docs/screenshots/04-race.png" width="420" alt="Choosing a body">

Pick the body you will fit the mesh to. Bodies of a similar shape can share one fit.

### 3. Name it

<img src="docs/screenshots/05-details.png" width="420" alt="Item details">

The name, description, icon, rarity and numbers players see in game, and which parts of the body the item covers.

### 4. Fit it in Blender

<img src="docs/screenshots/06-blender.png" width="420" alt="Blender step">

**Launch Blender** opens Blender with the game's real body and skeleton already loaded. Shape your mesh on it, run
the built-in checks, and press **Send back to Mod Maker** in the *BG3 Mod Maker* tab of Blender's side panel.

### 5. Decide how players get it

<img src="docs/screenshots/07-spawn.png" width="420" alt="Item spawn">

A chest at the start of the game, a trader's stock, or a debug spell that hands the item over while you test.

### 6. Build, install, play

<img src="docs/screenshots/08-test.png" width="420" alt="Test in game">

**Launch Test Game** builds the mod file, puts it in the game's Mods folder, switches it on and starts the game.

---

## What it can make

- **Outfits, armour, helmets, gloves, boots, cloaks, underwear** fitted to any playable body
- **Hair** for character creation
- **Races** with their own body, head and skeleton, racial traits and portraits
- **A version of an in-game item** for your own race's body
- **Spells, feats, classes, gods, dyes and stat items**, with no 3D work
- A live **3D preview** in the game's lighting, playing the game's own animations

### Experimental parts

Anything marked <kbd>EXPERIMENTAL</kbd> in the app is still being tried out. It may not work in every case and may
change. Today that is:

- **Voices** — recording your own lines over a voice
- **Face** — letting the game's face animations drive a model's own shape keys
- **Live fitting** — swapping models into the running game
- **Fitting a whole armour set** in one Blender file
- **Animation corrections** and showing a cutscene's other characters in the preview
- **"From a save"** — picking the item a character is wearing in a saved game
- **Opening other people's installed mods** as if you had made them

Keep a copy of anything you care about before leaning on these.

---

## Good to know

- **Your mods** live in `Documents\BG3 Mod Maker`. Each mod is a folder you can copy or back up.
- **Settings and the app's cache** live in `%APPDATA%\BG3ModMaker`. The cache can grow to a few gigabytes; it is safe
  to delete and is rebuilt when needed.
- **Uninstalling** removes the app and its shortcuts. Your mods, settings and anything you installed into the game
  stay where they are.
- **The preview shows the game's stock bodies as they are in the game files**, which is unclothed until you put
  something on them.
- The app talks only to your own computer. It goes online for two things: the model reader during install, and a
  voice-line player if you ask for it on the Voices step.

## Something not working?

- **The app says the game was not found** — open **Settings** (bottom left) and choose the folder that contains
  the game's `bin` and `Data` folders.
- **"One more piece is needed before models can be opened"** — the model reader was not downloaded during install.
  Press **Get it**, then close and reopen the app.
- **Blender does not open** — open **Settings** and choose your `blender.exe`.
- **The mod does not show up in game** — check that it is switched on in the game's own mod manager, and that no
  other mod manager has rewritten the load order since.

Please report problems on the [Issues](../../issues) page. Say what you were making, which step you were on, and
what the app said.

---

## Build it yourself

You need the **.NET 8 SDK** (or newer), **Node.js 20+** and the **Visual Studio C++ build tools**.

```powershell
.\get-dependencies.ps1     # downloads LSLib from its release page, once
.\build-release.ps1        # builds everything; the installer lands in .\out
```

To run from source while you work on it:

```powershell
.\run.ps1
```

| Folder | What is in it |
|---|---|
| `src/ModMaker.Server` | The engine (C#, .NET 8): reads the game, converts models, builds mods |
| `src/web` | The screens (React, TypeScript, three.js) |
| `src/App` | The window the screens are shown in (C++, WebView2) |
| `blender_addon` | The add-on the engine hands to Blender |
| `installer` | The setup program (C++) |

The setup program also runs without questions, for scripting:
`BG3ModMakerSetup-1.0.0.exe /quiet [/dir=<folder>] [/portable] [/nofetch]`.

---

## Support the project

BG3 Mod Maker and every update are free and stay free. Supporting is optional and unlocks nothing: everyone gets the
same app.

If you'd like to help anyway:

- **Patreon:** https://www.patreon.com/c/KaikoClanworth
- **Ko-fi:** https://ko-fi.com/kaikoclanworth
- **PayPal:** https://www.paypal.com/donate/?hosted_button_id=MS4C2WC38N3W2

The app has the same links under **About** (bottom left).

---

## Credits

**BG3 Mod Maker is by Kaiko.**

It stands on other people's work:

- [**LSLib**](https://github.com/Norbyte/lslib) by Norbyte, which reads and writes the game's files, and the
  [**BG3 Script Extender**](https://github.com/Norbyte/bg3se)
- [**Blender**](https://www.blender.org/)
- [**three.js**](https://threejs.org/) and [**React**](https://react.dev/)
- [**vgmstream**](https://github.com/vgmstream/vgmstream), which plays the game's voice lines
- [**BCnEncoder.NET**](https://github.com/Nominom/BCnEncoder.NET)
- **Microsoft Edge WebView2**

See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for their licences.

BG3 Mod Maker's own code is under the [MIT licence](LICENSE).

Baldur's Gate 3 and everything in it belong to Larian Studios and Wizards of the Coast. This project ships none of
the game's files; it reads them from your own installed copy.
