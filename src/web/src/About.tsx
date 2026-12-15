// The app's name, version and makers; the mark for parts that are still being tried out; and the plain words shown
// at the top of each step.

export const VERSION = '1.0.0'

/** A small amber mark on anything that has not been proven in the game yet. */
export function Experimental(props: { note?: string }) {
  return (
    <span className="exp" title={props.note ?? 'Still being tried out: it may not work in every case, or may change. Keep a copy of anything you care about.'}>
      Experimental
    </span>
  )
}

/** What each step is for, in a sentence or two, and whether the whole step is experimental. */
export const STEP_HELP: { text: string; experimental?: boolean }[] = [
  { text: 'A mod is a folder of everything you make here. Start a new one, or open one you made before. Nothing touches the game until you press Install at the very end.' },
  { text: 'What the mod maker found in your game: the races, and the mods you already have installed. You do not have to do anything here; it is a check that the game was found.' },
  { text: 'Pick the kind of thing to add. Things with a 3D model (clothes, armour, hair, a race with its own body) go through Blender; rules such as spells, feats and dyes are made right here.' },
  { text: 'Choose who can wear the item. A model is fitted to one body in Blender; other bodies of a similar shape can share it.' },
  { text: 'The name, description, icon and numbers players see in game.' },
  { text: 'Abilities and bonuses that belong to this mod as a whole.' },
  { text: 'What members of your race get: ability bonuses, proficiencies, spells and passives.' },
  { text: 'Send the item to Blender, shape it on the real game body there, and press “Send Back to Mod Maker” in Blender’s side panel. Blender has to be installed; the add-on is set up for you.' },
  { text: 'Parts that should swing or drape (capes, skirts, tails, long hair). Leave this alone for stiff items.' },
  { text: 'Lets the game’s face animations move your model’s own shape keys (blinking, talking, expressions).', experimental: true },
  { text: 'The pictures wrapped around the model. They come from your Blender materials; replace or adjust them here.' },
  { text: 'How each surface reacts to light: cloth, leather, metal, skin, see-through parts.' },
  { text: 'How players get the item: a chest at the start of the game, a trader’s stock, or a debug spell that hands it over for testing.' },
  { text: 'Record or import your own lines to replace a voice’s spoken lines, and add a spell that switches a character to that voice.', experimental: true },
  { text: 'Look at the result on the body, in the game’s lighting, with the game’s animations.' },
  { text: 'Build the mod file, install it into the game’s Mods folder and start the game.' },
]

export function AboutDialog(props: { onClose: () => void }) {
  return (
    <div className="modal-back" onClick={props.onClose}>
      <div className="modal about" onClick={(e) => e.stopPropagation()}>
        <h1>
          BG3 Mod Maker <small className="muted">version {VERSION}</small>
        </h1>
        <p className="about-by">
          By <strong>Kaiko</strong>
        </p>
        <p>
          A tool for making Baldur’s Gate 3 mods without hand-editing game files: clothing and armour fitted in Blender, races
          with their own body, hair, spells, feats, dyes and more, built into a mod file and installed for you.
        </p>
        <h2>Thanks to</h2>
        <ul className="plain-list">
          <li>
            <strong>Norbyte</strong> for LSLib, which reads and writes the game’s files, and for the BG3 Script Extender
          </li>
          <li>
            <strong>Blender</strong>, where the fitting happens
          </li>
          <li>
            <strong>three.js</strong> and <strong>React</strong>, which draw the preview and the screens
          </li>
          <li>
            <strong>vgmstream</strong>, which plays the game’s voice lines (only fetched if you ask for it)
          </li>
          <li>
            <strong>BCnEncoder.NET</strong>, which writes the game’s texture format
          </li>
          <li>
            <strong>Microsoft WebView2</strong>, which shows the app window
          </li>
        </ul>
        <h2>Support the project</h2>
        <p className="muted">
          BG3 Mod Maker and every update are free and stay free. Supporting is optional and unlocks nothing: everyone gets the
          same app.
        </p>
        <p className="support-links">
          <a className="btn" href="https://www.patreon.com/c/KaikoClanworth" target="_blank" rel="noreferrer">
            Patreon
          </a>
          <a className="btn" href="https://ko-fi.com/kaikoclanworth" target="_blank" rel="noreferrer">
            Ko-fi
          </a>
          <a className="btn" href="https://www.paypal.com/donate/?hosted_button_id=MS4C2WC38N3W2" target="_blank" rel="noreferrer">
            PayPal
          </a>
        </p>
        <h2>Good to know</h2>
        <p className="muted">
          Parts marked <Experimental /> are still being tried out and may not work in every game. This is a fan-made tool. It is
          not made, endorsed or supported by Larian Studios or Wizards of the Coast. Baldur’s Gate 3 and its content belong to
          their owners; the mod maker ships none of the game’s files and reads them from your own installed copy.
        </p>
        <div className="row end">
          <button className="btn primary" onClick={props.onClose}>
            Close
          </button>
        </div>
      </div>
    </div>
  )
}

/** The first things a newcomer needs, folded away once read. */
export function GettingStarted() {
  let seen = false
  try {
    seen = localStorage.getItem('bg3mm-started') === '1'
  } catch {
    /* no storage: just show it */
  }
  return (
    <details
      className="getting-started"
      open={!seen}
      onToggle={(e) => {
        try {
          if (!(e.target as HTMLDetailsElement).open) localStorage.setItem('bg3mm-started', '1')
        } catch {
          /* nothing to remember it in */
        }
      }}
    >
      <summary>New here? How a mod gets made</summary>
      <ol>
        <li>
          <strong>Create a mod</strong> below and give it a name.
        </li>
        <li>
          <strong>Choose what to make</strong>: an outfit, armour, hair, a race, or rules such as spells and dyes.
        </li>
        <li>
          For anything with a model, <strong>fit it in Blender</strong>: the mod maker opens Blender with the game’s real body, you
          shape your mesh on it and send it back.
        </li>
        <li>
          <strong>Preview</strong> it here, then decide how players get it.
        </li>
        <li>
          <strong>Build and install</strong> on the last step and start the game.
        </li>
      </ol>
      <p className="muted">
        The steps on the left go in order; ones that do not apply to what you are making are greyed out. Your game files are only
        read, never changed. The one exception is Live fitting, which you switch on yourself.
      </p>
    </details>
  )
}
