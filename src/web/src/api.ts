// Typed client for the mod maker backend.

/** 'body' is the custom body of one of the mod's own races; it is not offered as an item. */
export type ItemKind = 'outfit' | 'armor' | 'helmet' | 'gloves' | 'boots' | 'cloak' | 'underwear' | 'hair' | 'body' | 'prop'

export interface Status {
  gamePath: string
  gameOk: boolean
  blenderPath: string
  blenderOk: boolean
  projectsDir: string
  scriptExtender: boolean
  modsDir: string
  /** The name of the computer the mod maker runs on. */
  machine?: string
  /** 'browser': the game is read from the computer the page is open on, through the page. */
  gameSource?: 'local' | 'browser'
  /** What the setting says: '' (automatic), 'local' or 'browser'. */
  gameSourceSetting?: string
  gameConnected?: boolean
  /** The library that opens the game's model files is there (false: the app offers to fetch it). */
  modelReader?: boolean
}

export interface Detected {
  machine: string
  games: { path: string; source: string; scriptExtender: boolean }[]
  blenders: { path: string; name: string }[]
  modsDir: string
  modsDirExists: boolean
  installedMods: number
}

export interface BrowseResult {
  path: string
  parent?: string | null
  isGame: boolean
  error?: string | null
  entries: { name: string; path: string; kind: 'drive' | 'folder' | 'file' | 'place'; isGame: boolean }[]
}

export interface ValidationResult {
  check: string
  label: string
  status: 'ok' | 'warning' | 'error'
  message?: string
}

export interface MeshState {
  bodyKey?: string
  bodyLabel?: string
  glbPath?: string
  receivedAt?: string
  meshNames: string[]
  validation: ValidationResult[]
}

export interface SpawnOptions {
  tutorialChest: boolean
  vendors: string[]
  debugSpell: boolean
}

export interface ModItem {
  id: string
  kind: ItemKind
  displayName: string
  description: string
  statName: string
  rarity: string
  /** for hair: ids of the races that can pick it in character creation */
  hairRaces: string[]
  /** for hair: a stock hairstyle whose mesh Blender starts from */
  hairTemplate?: { visualId: string; name: string }
  /** For a body: the mod race it belongs to. */
  raceId?: string
  /** One of this mod's races (with its own body) the item is fitted for, instead of stock bodies. */
  forRaceId?: string
  /** The in-game item this entry gives a mesh to; nothing new is added to the game for it. */
  stockItem?: { stat: string; templateId: string; name: string }
  /** For an in-game item: the stock body whose version is loaded as the starting mesh (default: the race's base). */
  seedBody?: string
  /** Body areas this item hides when worn; null/absent = its default (the game's list for an in-game item). */
  hiddenAreas?: string[] | null
  /** Worth in gold; absent = what its rarity gives it. */
  price?: number | null
  /** Headwear: hair stays visible under it; null/absent = the default. */
  keepHair?: boolean | null
  /** For a body, experimental: the head as a separate head on the game's face rig (for eye bones). */
  faceRigHead?: boolean
  /** With the head on the face rig: percent of the game's eye movement the eyes take (absent = 100). */
  eyeMovement?: number | null
  /** How each physics mesh moves in game, by the physics mesh's name. */
  physics?: Record<string, PhysicsSetting> | null
  /** A race body's private part on the game's spring bones: how it swings (percent of the game's own). */
  privateSwing?: SwingSetting | null
  /** With the head on the face rig: show the game's lopsided face poses evenly on both sides. */
  evenExpressions?: boolean
  /** With the head on the face rig: the eyelids follow the game's eyelid bones (eyes close asleep, blinking). */
  eyelidBones?: boolean
  /** Strength in percent of the game-driven eye, brow and mouth shapes (absent = 100). */
  eyeExpression?: number | null
  browExpression?: number | null
  mouthExpression?: number | null
  /** For a body, experimental: the hair on a stock hairstyle's physics rig. */
  hairPhysics?: boolean
  /** default = icon of the stock item this one is based on; stock = stockIcon; custom = uploaded/captured image */
  iconMode: 'default' | 'stock' | 'custom'
  stockIcon?: string
  iconVersion: number
  fitBody?: string
  bodies: string[]
  /** The fit for the body currently selected (empty when that body shape has none yet). */
  mesh: MeshState
  /** Fitted meshes keyed by body shape (asset prefix such as HUM_F). */
  fits: Record<string, MeshState>
  /** Per-material choices keyed by Blender material name. */
  materialOptions: Record<string, MaterialOptions>
  spawn: SpawnOptions
  /** Powers while worn: effects in the game's notation (";" between them) and passives. */
  boosts?: string
  passives?: string[]
  /** Armour class of its own (armour only). */
  armorClass?: number | null
}

/** An item that looks like one of the game's own, with its own name and powers. */
export interface ModGear {
  /** Set when it came with an installed mod: it is the mod's own item, changed in the mod's files. */
  imported?: { stat: string } | null
  id: string
  kind: string
  displayName: string
  description: string
  statName?: string
  rarity: string
  price: number | null
  baseStat: string
  baseName: string
  baseIcon?: string | null
  keepBasePowers: boolean
  boosts: string
  passives: string[]
  damage: string
  damageType: string
  enchantment: number
  armorClass: number | null
  /** Item of kind 'prop' holding a model of its own (weapons, shields, instruments), when it has one. */
  modelItemId?: string | null
  spawn: SpawnOptions
}

export interface ModFeat {
  id: string
  displayName: string
  description: string
  statName?: string
  boosts: string
  passives: string[]
  repeatable: boolean
}

/** A spell made from one of the game's. */
export interface ModSpell {
  /** Set when it came with an installed mod. */
  imported?: { stat: string } | null
  id: string
  displayName: string
  description: string
  statName?: string
  baseSpell: string
  baseName: string
  baseIcon?: string | null
  cooldown: string
  cost: string
  noSpellSlot: boolean
  damage: string
  damageType: string
  range: number | null
}

/** What one level of a class or subclass gives. */
export interface ClassLevel {
  level: number
  passives: string[]
  boosts: string
  /** Choices and spell grants in the game's notation. */
  selectors: string
  passivesRemoved: string
}

/** A class or subclass, made as a copy of one of the game's. */
export interface ModClass {
  id: string
  subclass: boolean
  displayName: string
  description: string
  internalName: string
  baseId: string
  baseName: string
  parentId: string
  parentName: string
  baseHp?: number | null
  hpPerLevel?: number | null
  levels: ClassLevel[]
}

export interface GameClass {
  id: string
  name: string
  internalName: string
  parentId?: string | null
  parentName: string
  description: string
  baseHp?: number | null
  hpPerLevel?: number | null
}

/** A dye: fifteen colours by the game's name for each, as linear red, green, blue (0 to 1). */
export interface ModDye {
  id: string
  displayName: string
  description: string
  statName?: string
  rarity: string
  baseStat: string
  baseName: string
  baseIcon?: string | null
  colors: Record<string, number[]>
  spawn: SpawnOptions
}

export interface GameDye {
  stat: string
  name: string
  icon?: string | null
  rarity: string
  colors: Record<string, number[]>
}

/** A mod in the game's Mods folder. */
export interface InstalledMod {
  pak: string
  name: string
  author: string
  folder: string
  description: string
  size: number
  modified: string
  fileCount: number
  ownProject: boolean
  unpacked: boolean
  /** The project made from this mod, when it was opened in the mod maker. */
  projectId?: string | null
  edited: number
  error?: string | null
}

export interface WorkspaceFile {
  path: string
  size: number
  /** text | resource | loca | image | model | other */
  kind: string
  edited: boolean
}

export interface FileView {
  path: string
  kind: string
  editable: boolean
  text?: string | null
  note?: string | null
  edited: boolean
}

export interface ContentCategory {
  id: string
  label: string
  count: number
}

/** One thing a mod holds: a stats entry or a record of a definition file. */
export interface ContentEntry {
  id: string
  category: string
  name: string
  detail: string
  file: string
}

export interface ContentField {
  key: string
  label: string
  type: string
  value: string
  readOnly: boolean
  /** For a field that names one of the mod's texts: that text. */
  text?: string | null
  textEditable: boolean
  hint?: string | null
}

export interface ContentView {
  id: string
  category: string
  title: string
  file: string
  kind: string
  type?: string | null
  using?: string | null
  fields: ContentField[]
  nested: string[]
  canAddFields: boolean
}

export interface GearBase {
  stat: string
  name: string
  rarity: string
  icon?: string | null
  damage: string
  damageType: string
  armorClass: string
  powers: string
}

export interface SpellBase {
  stat: string
  name: string
  description: string
  type: string
  level: string
  icon?: string | null
  damage: string
  cooldown: string
  cost: string
  range: string
  container: boolean
}

/** A new playable race, made as a copy of a stock race under its own name. */
/** A corrected copy of one game animation for one race: how far each group of bones goes, in percent. */
export interface AnimationFix {
  id: string
  animation: string
  label: string
  amounts: Record<string, number>
}
export interface ModRace {
  animationFixes?: AnimationFix[]
  /** For a race that came with an installed mod: its id there. Its looks and bodies are the mod's own. */
  importedId?: string | null
  /** Item of kind 'body' holding this race's own body mesh, when it has one. */
  bodyItemId?: string
  id: string
  displayName: string
  description: string
  baseRaceId: string
  baseRaceName: string
  internalName: string
  /** How big the race's characters are in game; 1 = as modelled. */
  scale?: number
  /** Which of the base race's bodies the race is shown with and started from in Blender. */
  startBody?: string
  /** Whether characters of the race have private parts (the body's "privatepart" mesh in the game's slot). */
  allowPrivateParts?: boolean
  /** The story tag for them: by the body's type, or set. */
  privateKind?: 'auto' | 'penis' | 'vulva'
  /** Non-zero when the race has a portrait icon of its own; changes with each new image. */
  portraitVersion?: number
  /** Whether the race has level-1 traits of its own (traits) rather than its base race's. */
  customTraits?: boolean
  traits?: RaceTraits | null
}

/** A racial trait made in this mod (a passive of its own). */
export interface ModTrait {
  /** Set when it came with an installed mod. */
  imported?: { stat: string } | null
  id: string
  displayName: string
  description: string
  /** The passive's name in the game's stats; set by the server when the trait is first saved. */
  statName?: string
  icon: string
  /** Effects in the game's notation, separated by ";". */
  boosts: string
}

/** A deity added by the mod. */
export interface ModGod {
  id: string
  displayName: string
  description: string
}

export interface RaceTraits {
  passives: string[]
  /** The game's boost list, e.g. "ActionResource(Movement,9,0);Ability(Strength,1)". */
  boosts: string
  /** Choices offered in character creation. */
  selectors: string
  excludedGods: string[]
}

export interface PassiveInfo {
  name: string
  displayName: string
  description: string
}

export interface BaseRaceTraits {
  traits: RaceTraits
  passives: PassiveInfo[]
  gods: { id: string; name: string }[]
}

export interface ModProject {
  id: string
  name: string
  folder: string
  author: string
  description: string
  version: number[]
  createdAt: string
  updatedAt: string
  items: ModItem[]
  races: ModRace[]
  /** Gods this mod adds. */
  gods?: ModGod[]
  gear?: ModGear[]
  feats?: ModFeat[]
  spells?: ModSpell[]
  classes?: ModClass[]
  dyes?: ModDye[]
  voices?: ModVoice[]
  /** Set when the project is an installed mod opened in the mod maker. */
  adopted?: { pak: string; modName: string } | null
  /** Racial traits this mod adds. */
  traits?: ModTrait[]
  lastBuiltPak?: string
  lastBuiltAt?: string
}

export interface BodyVariant {
  key: string
  label: string
  raceId: string
  raceName: string
  bodyType: string
  /** Body shape id (e.g. HUM_F); bodies with the same one share a fitted mesh. */
  assetPrefix?: string
  /** false when the base mesh for this variant could not be located in the game files */
  available: boolean
  custom: boolean
}

export interface RaceInfo {
  id: string
  name: string
  custom: boolean
  source: string
  bodies: BodyVariant[]
}

export interface VendorInfo {
  table: string
  label: string
  act: string
}

/** One body option of a playable race and the equipment body it wears. */
export interface PlayableBody {
  bodyType: string
  /** key of the equipment body; absent when it could not be resolved */
  equipmentRace?: string
  equipmentLabel?: string
  available: boolean
  subRaces: string[]
}

/** A race selectable in character creation (stock or added by an installed mod). */
export interface PlayableRace {
  id: string
  name: string
  custom: boolean
  source: string
  bodies: PlayableBody[]
}

export interface Catalog {
  playableRaces: PlayableRace[]
  races: RaceInfo[]
  vendors: VendorInfo[]
}

export interface GameItem {
  stat: string
  name: string
  slot: string
  rarity: string
  source: string
  templateId: string
  icon?: string
}

/** A saved game, and what its party carries. */
export interface SaveInfo {
  id: string
  name: string
  leader: string
  saved: string
  level: string
  image: boolean
}
export interface SaveItem extends GameItem {
  kind: ItemKind
  /** The character is wearing it in that save. */
  worn: boolean
}
export interface SaveCharacter {
  name: string
  leader: boolean
  items: SaveItem[]
  /** What the character wears could be read from the save; when false nothing is marked. */
  wornKnown: boolean
}

/** How one Blender material becomes a game material. */
export interface MaterialOptions {
  useBaseColorTexture: boolean
  /** linear RGB multiplier */
  tint: number[]
  useNormalMap: boolean
  normalStrength: number
  invertNormalGreen: boolean
  /** Soft shading 0-1: evens out how the meshes with this material are lit (no facets or creases). */
  softShading?: number
  /** With no normal map in use: make one from the colour texture (brighter = raised). */
  autoNormal?: boolean
  /** Depth of the made-up relief (1 = moderate). */
  autoNormalStrength?: number
  useRoughnessTexture: boolean
  /** absent = the value from Blender */
  roughness?: number
  useMetallicTexture: boolean
  metallic?: number
  useOcclusion: boolean
  transparency: 'opaque' | 'cutout'
  /** The dye area this material is ('' = dyes leave it alone), e.g. Cloth_Primary. */
  dye?: string
  doubleSided: boolean
  glow: boolean
  glowStrength: number
  /** Flat "anime" look: share (0-1) of the colour shown self-lit, whatever the light. */
  flat?: number
  /** How bright that self-lit share is. */
  flatBrightness?: number
  /** The flat share in the texture's own colours (the mesh is drawn three times). */
  flatFullColour?: boolean
  quality: 'auto' | 'standard' | 'high'
  maxSize: number
}

export interface PreviewTexture {
  mesh: string
  /** Blender material name: the key for material options */
  name: string
  baseColorUrl?: string
  normalUrl?: string
  metalRoughUrl?: string
  occlusionUrl?: string
  emissiveUrl?: string
  baseColorFactor: number[]
  emissiveFactor: number[]
  metallic: number
  roughness: number
  /** the options in effect: saved ones, or the defaults for this material */
  options: MaterialOptions
}

export interface StockIcon {
  icon: string
  name: string
}

/** A stock hairstyle that can be used as the starting mesh for a new one. */
export interface StockHair {
  visualId: string
  name: string
  /** race and body combinations that offer it */
  usedBy: string[]
}

/** For the shape-key tester: what each game driver is made of on this model, and the game's face poses. */
export interface ShapeKeyTest {
  drivers: { driver: string; sources: { name: string; weight: number }[] }[]
  expressions: { name: string; weights: Record<string, number> }[]
}

export interface PreviewInfo {
  outfitTextures?: PreviewTexture[]
  /** Materials of the body when it is one of the mod's own races. */
  bodyTextures?: PreviewTexture[]
  /** More stock pieces shown with the body (its default hair…). */
  extraUrls?: string[]
  /** The body's private-parts piece; the viewer shows it only when asked. */
  privateUrls?: string[]
  /** A race body's private part on the game's swinging bones, shown moving in the viewer. */
  swing?: { url: string; bones: string[]; settings?: SwingSetting | null } | null
  /** Region marks (0-255, the body's green vertex colour) the shown item hides in game, and their names. */
  hiddenRegions?: number[]
  hiddenRegionNames?: string[]
  bodyUrl?: string
  headUrl?: string
  /** the game's blood (red channel) / dirt (green channel) splatter texture */
  splatterUrl?: string
  outfitUrl?: string
  animationUrl?: string
  /** The body whose animations fit this preview. */
  animationBody?: string
  message?: string
}
/** Another character of a cutscene clip: a plain body of its build and its own clip of the same shot. */
export interface ScenePartner {
  role: string
  rig: string
  /** The game's own character at the place the cutscene puts it; false = a plain grey stand-in found by name. */
  real?: boolean
  /** The models it is drawn with (body, head, hair, clothes), all on the same bones. */
  modelUrls: string[]
  animationUrl: string
  /** Where it stands as seen from the player's clip, and how far it is turned (radians). */
  position?: number[]
  yaw?: number
  /** How its clip runs against the player's: speed, and where it is when the player's clip starts (seconds). */
  rate?: number
  offset?: number
  /** The things of the scene this character holds. */
  held?: HeldThing[]
}
/** A thing shown with a character: on one of its bones, or (no bone) standing free near the player. */
export interface HeldThing {
  bone?: string | null
  url?: string | null
  /** Its place and turn (a quaternion) inside the bone, or as seen from the player's clip; in the game's own axes. */
  position?: number[]
  turn?: number[]
}
/** A thing a cutscene brings along, as the game's timeline has it. */
export interface SceneProp extends HeldThing {
  name: string
  /** Who holds it when it is on a bone: null = the player, else the name of another character of the shot. */
  holder?: string | null
}
/** One thing the game logged (a mod built with Debug spawn on keeps the last five minutes). */
export interface GameLogEntry {
  secondsAgo: number
  /** dialog, step (an animation step of a cutscene), spell, mark, level or note. */
  kind: string
  text: string
  /** The animations of the previewed body it names. */
  clips: { id: string; label: string }[]
  mark?: boolean
  /** What the characters of a conversation had in the hands when it started (who: player or other). */
  items?: { who: string; whose: string; slot: string; name: string; url?: string | null }[]
}
export interface GameAnimation {
  id: string
  label: string
  featured: boolean
  /** talk, idle, move, combat, spells, scenes or other. */
  kind?: string
  /** The body it is borrowed from (HUM_M, GNO_M…), when it is not this body's own. */
  rig?: string
  /** For a cutscene's animation: the scene it belongs to. */
  scene?: string
}

export interface BuildResult {
  pakPath: string
  files: string[]
  warnings: string[]
}

export interface InstallResult {
  installedPak: string
  modSettingsUpdated: boolean
  notes: string[]
}

/** Live fitting: changed models and textures put into the running game's folder. */
/** A set of armour: the mod's items that can share a Blender file, and game items that seem to belong with it. */
export interface SetInfo {
  inMod: { id: string; name: string; kind: string; fitted: boolean }[]
  inGame: { stat: string; name: string; kind: string; templateId: string }[]
}
export interface ModVoice {
  id: string
  displayName: string
  /** The game voice it starts from. */
  baseVoiceId: string
  speakerId?: string
  /** A spell that switches the character who casts it to this voice. */
  spell?: boolean
  /** Also put the recordings into the game voice it starts from. */
  replaceBase?: boolean
  /** The lines with a recording of their own, by the line's text handle. */
  lines?: Record<string, { seconds: number; updatedAt: string }>
}
export interface GameVoice {
  id: string
  name: string
  bodyType: number
}
export interface GameVoiceLine {
  handle: string
  text: string
  kind: string
  seconds: number
  /** Said while casting a spell. */
  spell?: boolean
  /** What the incantation means, in English. */
  meaning?: string | null
  /** The spells cast with this line, by name. */
  spells?: string | null
}

export interface LiveStatus {
  on: boolean
  busy: boolean
  gameRunning: boolean
  /** The game was running before the mod's files were put in its folder: it has to be started again once. */
  startGameAgain?: boolean
  dataDir: string
  lastPushAt?: string
  seconds: number
  copied: string[]
  waiting: string[]
  needsRestart: string[]
  inGame: string[]
  warnings: string[]
  error?: string
}

async function req<T>(method: string, url: string, body?: unknown): Promise<T> {
  const res = await fetch(url, {
    method,
    headers: body !== undefined ? { 'Content-Type': 'application/json' } : undefined,
    body: body !== undefined ? JSON.stringify(body) : undefined,
  })
  if (!res.ok) {
    let message = `${res.status} ${res.statusText}`
    try {
      const data = await res.json()
      if (data?.error) message = data.error
      else if (data?.detail) message = data.detail
    } catch {
      /* not json */
    }
    throw new Error(message)
  }
  if (res.status === 204) return undefined as T
  return (await res.json()) as T
}

export const api = {
  status: () => req<Status>('GET', '/api/status'),
  detect: () => req<Detected>('GET', '/api/setup/detect'),
  browse: (path: string, ext?: string) =>
    req<BrowseResult>('GET', `/api/setup/browse?path=${encodeURIComponent(path)}${ext ? `&ext=${ext}` : ''}`),
  saveSettings: (s: { gamePath: string; blenderPath: string; projectsDir: string; gameSource?: string }) =>
    req<Status>('PUT', '/api/settings', s),

  projects: () => req<ModProject[]>('GET', '/api/projects'),
  project: (id: string) => req<ModProject>('GET', `/api/projects/${id}`),
  createProject: (p: { name: string; author: string; description: string }) =>
    req<ModProject>('POST', '/api/projects', p),
  updateProject: (id: string, p: { name: string; author: string; description: string }) =>
    req<ModProject>('PUT', `/api/projects/${id}`, p),
  deleteProject: (id: string) => req<void>('DELETE', `/api/projects/${id}`),
  openProjectFolder: (id: string) => req<void>('POST', `/api/projects/${id}/open-folder`),

  catalog: () => req<Catalog>('GET', '/api/game/catalog'),
  racePreview: (projectId: string, raceId: string) => req<PreviewInfo>('GET', `/api/projects/${projectId}/races/${raceId}/preview`),
  setRacePortrait: (projectId: string, raceId: string, dataUrl: string) =>
    req<ModProject>('POST', `/api/projects/${projectId}/races/${raceId}/portrait`, { dataUrl }),
  clearRacePortrait: (projectId: string, raceId: string) =>
    req<ModProject>('DELETE', `/api/projects/${projectId}/races/${raceId}/portrait`),
  saveGods: (projectId: string, gods: ModGod[]) => req<ModProject>('PUT', '/api/projects/' + projectId + '/gods', gods),
  saveGear: (projectId: string, gear: ModGear[]) => req<ModProject>('PUT', '/api/projects/' + projectId + '/gear', gear),
  addGearModel: (projectId: string, gearId: string) => req<ModProject>('POST', '/api/projects/' + projectId + '/gear/' + gearId + '/model'),
  removeGearModel: (projectId: string, gearId: string) =>
    req<ModProject>('DELETE', '/api/projects/' + projectId + '/gear/' + gearId + '/model'),
  gameDyes: (q: string) => req<GameDye[]>('GET', '/api/game/dyes?q=' + encodeURIComponent(q)),
  saveDyes: (projectId: string, dyes: ModDye[]) => req<ModProject>('PUT', '/api/projects/' + projectId + '/dyes', dyes),
  itemSet: (projectId: string, itemId: string) => req<SetInfo>('GET', '/api/projects/' + projectId + '/items/' + itemId + '/set'),
  addSetPieces: (projectId: string, itemId: string, stats: string[]) =>
    req<ModProject>('POST', '/api/projects/' + projectId + '/items/' + itemId + '/set/add', { stats }),
  launchBlenderSet: (projectId: string, itemId: string, itemIds: string[]) =>
    req<{ sessionDir: string; seed?: string }>('POST', '/api/projects/' + projectId + '/items/' + itemId + '/blender-set', { itemIds }),
  /** race: "<project id>:<race id>" of the race being previewed (its settings decide which scenes are listed). */
  gameAnimations: (body: string, race?: string) =>
    req<GameAnimation[]>('GET', '/api/game/animations?body=' + encodeURIComponent(body) + (race ? '&race=' + encodeURIComponent(race) : '')),
  gameAnimation: (body: string, id: string, fix?: string, race?: string) =>
    req<{ url: string }>(
      'GET',
      '/api/game/animation?body=' + encodeURIComponent(body) + '&id=' + encodeURIComponent(id) + (fix ? '&fix=' + encodeURIComponent(fix) : '') + (race ? '&race=' + encodeURIComponent(race) : ''),
    ),
  gameModels: (q: string) => req<{ id: string; name: string; label: string }[]>('GET', '/api/game/models?q=' + encodeURIComponent(q)),
  gameModel: (id: string) => req<{ url: string; name: string }>('GET', '/api/game/model?id=' + encodeURIComponent(id)),
  scenePartners: (body: string, id: string, race?: string) =>
    req<{ partners: ScenePartner[]; heldAt: string[]; props?: SceneProp[] }>(
      'GET',
      '/api/game/scene-partners?body=' + encodeURIComponent(body) + '&id=' + encodeURIComponent(id) + (race ? '&race=' + encodeURIComponent(race) : ''),
    ),
  debugLog: (body: string, race?: string) =>
    req<GameLogEntry[]>('GET', '/api/game/debug-log?body=' + encodeURIComponent(body) + (race ? '&race=' + encodeURIComponent(race) : '')),
  cutsceneIndex: (start?: boolean) =>
    req<{ ready: boolean; running: boolean; done: number; total: number; error?: string | null }>('GET', '/api/game/cutscene-index' + (start ? '?start=true' : '')),
  animationGroups: () => req<{ key: string; label: string }[]>('GET', '/api/game/animation-groups'),
  saveAnimationFixes: (projectId: string, raceId: string, fixes: AnimationFix[]) =>
    req<ModProject>('PUT', '/api/projects/' + projectId + '/races/' + raceId + '/animation-fixes', fixes),
  gameVoices: () => req<GameVoice[]>('GET', '/api/game/voices'),
  getModelReader: () => req<{ installed: boolean; source: string }>('POST', '/api/tools/model-reader'),
  soundTool: () => req<{ installed: boolean; source: string }>('GET', '/api/tools/sound'),
  getSoundTool: () => req<{ installed: boolean; source: string }>('POST', '/api/tools/sound'),
  gameVoiceLines: (voiceId: string) => req<GameVoiceLine[]>('GET', '/api/game/voices/' + voiceId + '/lines'),
  saveVoices: (projectId: string, voices: Partial<ModVoice>[]) => req<ModProject>('PUT', '/api/projects/' + projectId + '/voices', voices),
  saveVoiceLine: async (projectId: string, voiceId: string, handle: string, wav: Blob) => {
    const res = await fetch('/api/projects/' + projectId + '/voices/' + voiceId + '/lines/' + handle, {
      method: 'PUT',
      headers: { 'Content-Type': 'application/octet-stream' },
      body: wav,
    })
    const data = await res.json().catch(() => null)
    if (!res.ok) throw new Error(data?.error ?? `${res.status} ${res.statusText}`)
    return data as ModProject
  },
  removeVoiceLine: (projectId: string, voiceId: string, handle: string) =>
    req<ModProject>('DELETE', '/api/projects/' + projectId + '/voices/' + voiceId + '/lines/' + handle),
  installedMods: () => req<InstalledMod[]>('GET', '/api/installed'),
  unpackInstalled: (pak: string, startOver: boolean) =>
    req<{ pak: string }>('POST', '/api/installed/' + encodeURIComponent(pak) + '/unpack' + (startOver ? '?startOver=true' : '')),
  installedFiles: (pak: string) => req<WorkspaceFile[]>('GET', '/api/installed/' + encodeURIComponent(pak) + '/files'),
  installedFile: (pak: string, path: string) =>
    req<FileView>('GET', '/api/installed/' + encodeURIComponent(pak) + '/file?path=' + encodeURIComponent(path)),
  saveInstalledFile: (pak: string, path: string, text: string) =>
    req<FileView>('PUT', '/api/installed/' + encodeURIComponent(pak) + '/file?path=' + encodeURIComponent(path), { text }),
  revertInstalledFile: (pak: string, path: string) =>
    req<FileView>('POST', '/api/installed/' + encodeURIComponent(pak) + '/revert?path=' + encodeURIComponent(path)),
  installedContents: (pak: string) =>
    req<{ categories: ContentCategory[]; entries: ContentEntry[]; texts: number }>('GET', '/api/installed/' + encodeURIComponent(pak) + '/contents'),
  installedEntry: (pak: string, id: string) =>
    req<ContentView>('GET', '/api/installed/' + encodeURIComponent(pak) + '/entry?id=' + encodeURIComponent(id)),
  saveInstalledEntry: (pak: string, id: string, fields: Record<string, string>, texts: Record<string, string>) =>
    req<ContentView>('PUT', '/api/installed/' + encodeURIComponent(pak) + '/entry?id=' + encodeURIComponent(id), { fields, texts }),
  duplicateInstalledEntry: (pak: string, id: string, name: string) =>
    req<ContentView>(
      'POST',
      '/api/installed/' + encodeURIComponent(pak) + '/entry/duplicate?id=' + encodeURIComponent(id) + (name ? '&name=' + encodeURIComponent(name) : ''),
    ),
  /** The model behind an entry of an installed mod (a model or a whole character), for the 3D preview. */
  shapeKeyTest: (names: string[]) => req<ShapeKeyTest>('POST', '/api/shapekeys/test', names),
  installedPreview: (pak: string, id: string) =>
    req<PreviewInfo>('GET', '/api/installed/' + encodeURIComponent(pak) + '/preview?id=' + encodeURIComponent(id)),
  adoptInstalled: (pak: string) => req<ModProject>('POST', '/api/installed/' + encodeURIComponent(pak) + '/adopt'),
  packInstalled: (pak: string, install: boolean) =>
    req<{ pak: string; size: number; installed: boolean; edited: number }>(
      'POST',
      '/api/installed/' + encodeURIComponent(pak) + '/pack' + (install ? '?install=true' : ''),
    ),
  restoreInstalled: (pak: string) => req<{ restored: boolean }>('POST', '/api/installed/' + encodeURIComponent(pak) + '/restore'),
  discardInstalled: (pak: string) => req<void>('DELETE', '/api/installed/' + encodeURIComponent(pak)),
  openInstalledFolder: (pak: string) => req<void>('POST', '/api/installed/' + encodeURIComponent(pak) + '/open-folder'),
  gameClasses: () => req<GameClass[]>('GET', '/api/game/classes'),
  addClass: (projectId: string, baseId: string, parentId?: string) =>
    req<ModProject>('POST', '/api/projects/' + projectId + '/classes', { baseId, parentId: parentId || null, withSubclasses: true }),
  saveClasses: (projectId: string, classes: ModClass[]) =>
    req<ModProject>('PUT', '/api/projects/' + projectId + '/classes', classes),
  saveFeats: (projectId: string, feats: ModFeat[]) => req<ModProject>('PUT', '/api/projects/' + projectId + '/feats', feats),
  saveSpells: (projectId: string, spells: ModSpell[]) => req<ModProject>('PUT', '/api/projects/' + projectId + '/spells', spells),
  findGear: (kind: string, q: string) =>
    req<GearBase[]>('GET', '/api/game/gear?kind=' + encodeURIComponent(kind) + '&q=' + encodeURIComponent(q)),
  findSpells: (q: string) => req<SpellBase[]>('GET', '/api/game/spells?q=' + encodeURIComponent(q)),
  saveTraits: (projectId: string, traits: ModTrait[]) =>
    req<ModProject>('PUT', '/api/projects/' + projectId + '/traits', traits),
  raceTraits: (baseRaceId: string) => req<BaseRaceTraits>('GET', '/api/game/race-traits?race=' + encodeURIComponent(baseRaceId)),
  findPassives: (q: string) => req<PassiveInfo[]>('GET', '/api/game/passives?q=' + encodeURIComponent(q)),
  describePassives: (names: string[]) =>
    req<PassiveInfo[]>('GET', '/api/game/passives?names=' + encodeURIComponent(names.join(','))),
  hiddenAreas: (projectId: string, itemId: string) =>
    req<{ all: string[]; defaults: string[]; current: string[]; custom: boolean; keepHairDefault: boolean }>(
      'GET',
      `/api/projects/${projectId}/items/${itemId}/hidden-areas`,
    ),
  itemBodies: (templateId: string) =>
    req<{ key: string; label: string }[]>('GET', '/api/game/item-bodies?template=' + encodeURIComponent(templateId)),
  gameItems: (kind: ItemKind, q: string) =>
    req<GameItem[]>('GET', `/api/game/items?kind=${kind}&q=${encodeURIComponent(q)}`),

  saves: () => req<SaveInfo[]>('GET', '/api/game/saves'),
  saveParty: (id: string) => req<SaveCharacter[]>('GET', '/api/game/saves/' + encodeURIComponent(id) + '/party'),

  stockIcons: (kind: ItemKind, q: string) =>
    req<StockIcon[]>('GET', '/api/game/icons?kind=' + kind + '&q=' + encodeURIComponent(q)),
  uploadIcon: (projectId: string, itemId: string, dataUrl: string) =>
    req<ModProject>('POST', '/api/projects/' + projectId + '/items/' + itemId + '/icon', { dataUrl }),

  addRace: (projectId: string, baseRaceId?: string) =>
    req<ModProject>('POST', '/api/projects/' + projectId + '/races', { baseRaceId }),
  stockHairs: (raceIds: string[]) => req<StockHair[]>('GET', '/api/game/hairs?races=' + raceIds.join(',')),
  updateRace: (projectId: string, race: ModRace) =>
    req<ModProject>('PUT', '/api/projects/' + projectId + '/races/' + race.id, race),
  createRaceBody: (projectId: string, raceId: string) =>
    req<ModProject>('POST', '/api/projects/' + projectId + '/races/' + raceId + '/body'),
  deleteRace: (projectId: string, raceId: string) =>
    req<ModProject>('DELETE', '/api/projects/' + projectId + '/races/' + raceId),

  addItem: (projectId: string, kind: ItemKind) =>
    req<ModProject>('POST', `/api/projects/${projectId}/items`, { kind }),
  updateItem: (projectId: string, item: ModItem) =>
    req<ModProject>('PUT', `/api/projects/${projectId}/items/${item.id}`, item),
  deleteItem: (projectId: string, itemId: string) =>
    req<ModProject>('DELETE', `/api/projects/${projectId}/items/${itemId}`),

  /** wear: for a race body, an outfit already fitted to that race to bring into Blender to look at. */
  launchBlender: (
    projectId: string,
    itemId: string,
    referenceBody?: string,
    restart?: boolean,
    fromStock?: boolean,
    wear?: string,
  ) => {
    const q = new URLSearchParams()
    if (referenceBody) {
      q.set('referenceBody', referenceBody)
      if (fromStock) q.set('fromStock', 'true')
    } else if (restart) q.set('restart', 'true')
    if (wear) q.set('wear', wear)
    const query = q.toString()
    return req<{ sessionDir: string }>(
      'POST',
      `/api/projects/${projectId}/items/${itemId}/blender` + (query ? '?' + query : ''),
    )
  },
  reconvert: (projectId: string, itemId: string) =>
    req<ModProject>('POST', '/api/projects/' + projectId + '/items/' + itemId + '/reconvert'),
  preview: (projectId: string, itemId: string) =>
    req<PreviewInfo>('GET', `/api/projects/${projectId}/items/${itemId}/preview`),

  build: (projectId: string) => req<BuildResult>('POST', `/api/projects/${projectId}/build`),
  install: (projectId: string) => req<InstallResult>('POST', `/api/projects/${projectId}/install`),
  live: (projectId: string) => req<LiveStatus>('GET', `/api/projects/${projectId}/live`),
  liveOn: (projectId: string) => req<LiveStatus>('POST', `/api/projects/${projectId}/live/on`),
  liveOff: (projectId: string) => req<LiveStatus>('POST', `/api/projects/${projectId}/live/off`),
  livePush: (projectId: string) => req<LiveStatus>('POST', `/api/projects/${projectId}/live/push`),
  launchGame: (projectId: string) => req<{ started: boolean }>('POST', `/api/projects/${projectId}/launch`),
  openModsFolder: () => req<void>('POST', '/api/open-mods-folder'),
}

/** Server-sent events: the backend pushes a message when Blender sends a mesh back. */
export function subscribeEvents(onEvent: (type: string, data: unknown) => void): () => void {
  const es = new EventSource('/api/events')
  es.onmessage = (e) => {
    try {
      const msg = JSON.parse(e.data)
      onEvent(msg.type, msg.data)
    } catch {
      /* ignore malformed */
    }
  }
  return () => es.close()
}

/** How a part on the game's spring bones swings; each in percent, absent = 100 = as the game's own. */
export interface SwingSetting {
  /** Share of the part that swings at all. */
  amount?: number | null
  /** How far it may turn before it is pulled back. */
  range?: number | null
  /** How hard it is pulled back. */
  stiffness?: number | null
  /** How quickly the movement dies down. */
  damping?: number | null
}

/** The cloth settings a user can change for one physics mesh; anything absent stays at the game's own value. */
export interface PhysicsSetting {
  /** Pull back to the animated place (game default 250; lower sways more). */
  pullBack?: number | null
  /** How quickly swaying settles (game default 50). */
  settle?: number | null
  /** Stiffness in percent (100 = as the game's clothes). */
  stiffness?: number | null
  /** How much it resists bending, in percent (100 = keeps its shape, as the game's clothes). */
  bend?: number | null
  /** How far it may stretch (1 = not at all; set in Blender). */
  stretch?: number | null
  /** Whether the game's wind moves it. */
  wind?: boolean | null
}
