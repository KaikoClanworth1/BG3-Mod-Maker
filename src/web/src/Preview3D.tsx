import { forwardRef, useEffect, useImperativeHandle, useRef, useState } from 'react'
import * as THREE from 'three'
import { OrbitControls } from 'three/examples/jsm/controls/OrbitControls.js'

// The viewer's camera, kept across a reload of the page (see reload.ts).
/**
 * Puts a thing of a cutscene at its place and turn. Both come in the game's axes; the viewer's models are the
 * game's mirrored left to right, so the sideways place and the turn are mirrored too.
 */
function placeThing(thing: THREE.Object3D, at: { position?: number[]; turn?: number[] }) {
  if (at.position && at.position.length >= 3) thing.position.set(-at.position[0], at.position[1], at.position[2])
  if (at.turn && at.turn.length >= 4) thing.quaternion.set(at.turn[0], -at.turn[1], -at.turn[2], at.turn[3])
}

const VIEW_KEY = 'bg3mm-view'
let viewRestored = false
function saveView(camera: THREE.PerspectiveCamera, controls: OrbitControls) {
  try {
    sessionStorage.setItem(VIEW_KEY, JSON.stringify({ p: camera.position.toArray(), t: controls.target.toArray() }))
  } catch {
    // no storage: the view just starts at its default after a reload
  }
}
function restoreView(camera: THREE.PerspectiveCamera, controls: OrbitControls) {
  if (viewRestored) return
  viewRestored = true
  try {
    const v = JSON.parse(sessionStorage.getItem(VIEW_KEY) ?? 'null') as { p: number[]; t: number[] } | null
    if (!v || v.p.length !== 3 || v.t.length !== 3 || ![...v.p, ...v.t].every(Number.isFinite)) return
    camera.position.fromArray(v.p)
    controls.target.fromArray(v.t)
    controls.update()
  } catch {
    // a broken note: the default view
  }
}
import { GLTFLoader } from 'three/examples/jsm/loaders/GLTFLoader.js'
import { api } from './api'
import type { PreviewTexture, ShapeKeyTest } from './api'

interface Props {
  bodyUrl?: string
  /** Stock head for the body; shown and hidden together with it. */
  headUrl?: string
  /** More stock pieces shown and hidden with the body (its default hair…). */
  extraUrls?: string[]
  /** The private-parts piece of the body; shown only while the viewer's own toggle is on. */
  privateUrls?: string[]
  /** A race body's private part on the game's swinging bones, and how it is set to swing. */
  swing?: { url: string; bones: string[]; settings?: { amount?: number | null; range?: number | null; stiffness?: number | null; damping?: number | null } | null } | null
  outfitUrl?: string
  animationUrl?: string
  /** What the Animations panel holds below its play controls (the list of animations and their corrections). */
  animationPanel?: React.ReactNode
  /** Called each time the playing animation reaches its end (it then starts over, unless another one is put on). */
  onAnimationEnd?: () => void
  /** The other characters of a cutscene clip, shown as plain grey figures playing their own clips. */
  /** Things pinned to a bone of the character (an item a cutscene has it hold): a model, or a plain marker. */
  held?: { bone?: string | null; url?: string | null; position?: number[]; turn?: number[] }[]
  partners?: { role: string; real?: boolean; modelUrls: string[]; animationUrl: string; position?: number[]; yaw?: number; rate?: number; offset?: number; held?: { bone?: string | null; url?: string | null; position?: number[]; turn?: number[] }[] }[]
  /** The game's splatter texture (red = blood, green = dirt) for the blood & dirt preview. */
  splatterUrl?: string
  /** Materials Blender exported for the outfit plus the options in effect, matched to meshes by name. */
  outfitTextures?: PreviewTexture[]
  /** Materials for the body when it is a mod race's own body (stock bodies carry their textures already). */
  bodyTextures?: PreviewTexture[]
  /** Body regions (marks 0-255 in the body's green vertex colour) the shown item hides in game. */
  hiddenRegions?: number[]
  hiddenRegionNames?: string[]
  /** Shown over the viewport when there is nothing to render yet. */
  emptyMessage?: string
}

export interface Preview3DHandle {
  /** Render the character's head and shoulders, square, on a plain backdrop, as a PNG data URL (null if nothing is shown). */
  capturePortrait: () => string | null
  /** Render the outfit alone on a transparent background and return it as a PNG data URL (null if no outfit). */
  captureIcon: () => string | null
}

interface Loaded {
  root: THREE.Object3D
  mixer: THREE.AnimationMixer
}

/** One bone of a swinging part: where its end would be at rest, and where the lagging end is now. */
interface SwingBone {
  bone: THREE.Object3D
  rest: THREE.Quaternion
  tip: THREE.Vector3
  pos?: THREE.Vector3
  vel: THREE.Vector3
}

/**
 * A stand-in for the game's spring bones, to judge settings by eye: the end of each swinging bone is a
 * weight on a spring that lags behind the body, and the bone turns to point at it. The game's own physics
 * decides the real movement; this shows the direction a setting takes it.
 */
function stepSwing(bones: SwingBone[], dt: number, setting: { amount?: number | null; range?: number | null; stiffness?: number | null; damping?: number | null } | null | undefined) {
  const amount = Math.min(1, Math.max(0, (setting?.amount ?? 100) / 100))
  const k = 160 * ((setting?.stiffness ?? 100) / 100)
  const c = 5 * ((setting?.damping ?? 100) / 100)
  const limit = THREE.MathUtils.degToRad(5 * 3) * ((setting?.range ?? 100) / 100)
  const h = Math.min(dt, 1 / 30)
  const pivot = new THREE.Vector3()
  const restTip = new THREE.Vector3()
  const a = new THREE.Vector3()
  const b = new THREE.Vector3()
  const turn = new THREE.Quaternion()
  const parentWorld = new THREE.Quaternion()
  const none = new THREE.Quaternion()
  for (const s of bones) {
    s.bone.quaternion.copy(s.rest)
    s.bone.updateWorldMatrix(true, false)
    s.bone.getWorldPosition(pivot)
    restTip.copy(s.tip).applyMatrix4(s.bone.matrixWorld)
    if (!s.pos) s.pos = restTip.clone()
    // spring towards where the end belongs, damped
    a.copy(restTip).sub(s.pos).multiplyScalar(k).addScaledVector(s.vel, -c)
    s.vel.addScaledVector(a, h)
    s.pos.addScaledVector(s.vel, h)
    a.copy(restTip).sub(pivot)
    const length = a.length()
    if (length < 1e-6) continue
    a.divideScalar(length)
    b.copy(s.pos).sub(pivot).normalize()
    let angle = a.angleTo(b)
    if (!(angle >= 0)) angle = 0
    turn.setFromUnitVectors(a, b)
    if (angle > limit) {
      // as far as it may go: the end is put back on that edge and loses the speed that took it there
      turn.copy(none).slerp(new THREE.Quaternion().setFromUnitVectors(a, b), limit / angle)
      b.copy(a).applyQuaternion(turn)
      s.pos.copy(pivot).addScaledVector(b, length)
      s.vel.multiplyScalar(0.5)
    } else {
      s.pos.copy(pivot).addScaledVector(b, length)
    }
    if (amount < 1) turn.copy(none.identity()).slerp(new THREE.Quaternion().setFromUnitVectors(a, b), amount)
    // the turn is in world space; bring it into the bone's own
    if (s.bone.parent) s.bone.parent.getWorldQuaternion(parentWorld)
    else parentWorld.identity()
    s.bone.quaternion.copy(parentWorld).invert().multiply(turn).multiply(parentWorld).multiply(s.rest)
    s.bone.updateWorldMatrix(false, true)
  }
}

const BODY_COLOR = 0xc9a48c
const OUTFIT_COLOR = 0x4f6fb5

/**
 * Plain colour for meshes without textures. With keepStock, materials that arrive carrying the
 * game's own textures (skin, eyes, hair) are kept, and helper meshes the game never draws are hidden.
 */
function applyMaterial(root: THREE.Object3D, color: number, roughness: number, keepStock = false) {
  root.traverse((o) => {
    const mesh = o as THREE.Mesh
    if (!mesh.isMesh) return
    const stock = keepStock && !Array.isArray(mesh.material) ? (mesh.material as THREE.MeshStandardMaterial) : undefined
    if (stock && stock.transparent && stock.opacity === 0) {
      mesh.visible = false
      return
    }
    if (stock && (stock.map || stock.normalMap)) {
      stock.vertexColors = false // stock vertex colours are shader masks, not colour
      if (stock.normalMap && !mesh.geometry.attributes.tangent) stock.normalScale.set(1, 1)
    } else {
      mesh.material = new THREE.MeshStandardMaterial({ color, roughness, metalness: 0.0, side: THREE.DoubleSide })
    }
    mesh.castShadow = true
    mesh.receiveShadow = true
    mesh.frustumCulled = false // skinned bounds are unreliable
  })
}

/**
 * Shared by every outfit material, so the blood/dirt sliders change the look without rebuilding
 * materials. The game layers blood and dirt over clothing from one shared splatter texture when a
 * character is bloodied or dirty; the colours are the shader's own defaults.
 */
const overlay = {
  splatMap: { value: null as THREE.Texture | null },
  bloodAmount: { value: 0 },
  dirtAmount: { value: 0 },
  bloodColor: { value: new THREE.Color().setRGB(0.1294, 0.0078, 0.0039) },
  dirtColor: { value: new THREE.Color().setRGB(0.1176, 0.0667, 0.0471) },
}

/** Mix the game's blood and dirt splatter into a standard material's base colour and roughness. */
function addSplatterOverlay(material: THREE.MeshStandardMaterial) {
  material.onBeforeCompile = (shader) => {
    Object.assign(shader.uniforms, overlay)
    shader.vertexShader = shader.vertexShader
      .replace('#include <common>', '#include <common>\nvarying vec2 vSplatUv;')
      .replace('#include <begin_vertex>', '#include <begin_vertex>\nvSplatUv = uv;')
    shader.fragmentShader = shader.fragmentShader
      .replace(
        '#include <common>',
        '#include <common>\nvarying vec2 vSplatUv;\nuniform sampler2D splatMap;\nuniform float bloodAmount;\nuniform float dirtAmount;\nuniform vec3 bloodColor;\nuniform vec3 dirtColor;',
      )
      .replace(
        '#include <map_fragment>',
        [
          '#include <map_fragment>',
          'vec3 splat = texture2D(splatMap, vSplatUv).rgb;',
          // More of the pattern is revealed as the amount rises, the way grime builds up.
          'float dirtMask = smoothstep(1.0 - dirtAmount, 1.35 - dirtAmount, splat.g) * step(0.001, dirtAmount);',
          'float bloodMask = smoothstep(1.0 - bloodAmount, 1.25 - bloodAmount, splat.r) * step(0.001, bloodAmount);',
          'diffuseColor.rgb = mix(diffuseColor.rgb, dirtColor, dirtMask * 0.85);',
          'diffuseColor.rgb = mix(diffuseColor.rgb, bloodColor, bloodMask * 0.92);',
        ].join('\n'),
      )
      .replace(
        '#include <roughnessmap_fragment>',
        '#include <roughnessmap_fragment>\nroughnessFactor = mix(mix(roughnessFactor, 0.9, dirtMask * 0.6), 0.35, bloodMask * 0.8);',
      )
  }
  material.customProgramCacheKey = () => 'bg3-splatter'
}

const norm = (s: string) => s.toLowerCase().replace(/[^a-z0-9]/g, '')

/**
 * Do to the body what the game does under clothing: its vertices carry a region mark in the green
 * vertex colour, and the triangles of the regions an item covers are not drawn. In 'show' mode they
 * are drawn in red instead, to see what is being hidden. Returns how many triangles are affected.
 */
/** A mesh named "private…" (on itself or the node it hangs from) is the body's private-parts piece. */
function isPrivatePart(o: THREE.Object3D): boolean {
  for (let n: THREE.Object3D | null = o; n; n = n.parent) if (/^[_ ]*private/i.test(n.name)) return true
  return false
}

const PRIVATE_KEY = 'bg3mm.showPrivate'

/** A mesh named "Physics…" is the simple mesh the game simulates for cloth; it is never drawn. */
function isPhysicsMesh(o: THREE.Object3D): boolean {
  for (let n: THREE.Object3D | null = o; n; n = n.parent) if (/^[_ ]*physics/i.test(n.name)) return true
  return false
}

function applyHiddenRegions(root: THREE.Object3D, regions: number[], mode: 'hide' | 'show' | 'off'): number {
  let affected = 0
  const meshes: THREE.SkinnedMesh[] = []
  root.traverse((o) => {
    if ((o as THREE.Mesh).isMesh && !o.userData.regionOverlay) meshes.push(o as THREE.SkinnedMesh)
  })
  for (const mesh of meshes) {
    const old = mesh.userData.overlay as THREE.Mesh | undefined
    if (old) {
      old.parent?.remove(old)
      old.geometry.dispose()
      ;(old.material as THREE.Material).dispose()
      mesh.userData.overlay = undefined
    }
    const geometry = mesh.geometry
    const color = geometry.attributes.color
    const full = (mesh.userData.fullIndex ??= geometry.index) as THREE.BufferAttribute | null
    if (!color || !full) continue
    if (geometry.index !== full) geometry.setIndex(full)
    if (mode === 'off' || regions.length === 0) continue
    const marked = (i: number) => {
      const g = color.getY(i)
      const value = g <= 1.0001 ? Math.round(g * 255) : Math.round(g)
      return regions.some((r) => Math.abs(r - value) <= 1)
    }
    const kept: number[] = []
    const cut: number[] = []
    for (let i = 0; i + 2 < full.count; i += 3) {
      const a = full.getX(i)
      const b = full.getX(i + 1)
      const c = full.getX(i + 2)
      ;(marked(a) && marked(b) && marked(c) ? cut : kept).push(a, b, c)
    }
    if (cut.length === 0) continue
    affected += cut.length / 3
    if (mode === 'hide') {
      geometry.setIndex(kept)
      continue
    }
    const overlayGeometry = geometry.clone()
    overlayGeometry.setIndex(cut)
    const material = new THREE.MeshBasicMaterial({
      color: 0xff3030,
      transparent: true,
      opacity: 0.6,
      side: THREE.DoubleSide,
      // Drawn over the clothing, so what is hidden underneath can be seen.
      depthWrite: false,
      depthTest: false,
    })
    let overlayMesh: THREE.Mesh
    if (mesh.isSkinnedMesh) {
      const skinned = new THREE.SkinnedMesh(overlayGeometry, material)
      skinned.bind(mesh.skeleton, mesh.bindMatrix)
      overlayMesh = skinned
    } else {
      overlayMesh = new THREE.Mesh(overlayGeometry, material)
    }
    overlayMesh.position.copy(mesh.position)
    overlayMesh.quaternion.copy(mesh.quaternion)
    overlayMesh.scale.copy(mesh.scale)
    overlayMesh.frustumCulled = false
    overlayMesh.renderOrder = 2
    overlayMesh.userData.regionOverlay = true
    mesh.parent?.add(overlayMesh)
    mesh.userData.overlay = overlayMesh
  }
  return affected
}

/** One colour that stands for a material: the average of its colour texture (times its tint), or its plain colour. */
function averageColour(material: THREE.MeshStandardMaterial): THREE.Color {
  const base = material.color ? material.color.clone() : new THREE.Color(0xb9bfc9)
  const image = material.map?.image as CanvasImageSource | undefined
  if (!image) return base
  try {
    const canvas = document.createElement('canvas')
    canvas.width = canvas.height = 16
    const g = canvas.getContext('2d', { willReadFrequently: true })
    if (!g) return base
    g.drawImage(image, 0, 0, 16, 16)
    const d = g.getImageData(0, 0, 16, 16).data
    let r = 0
    let gr = 0
    let b = 0
    let n = 0
    for (let i = 0; i < d.length; i += 4) {
      if (d[i + 3] < 128) continue
      r += d[i]
      gr += d[i + 1]
      b += d[i + 2]
      n++
    }
    if (n === 0) return base
    return new THREE.Color().setRGB(r / n / 255, gr / n / 255, b / n / 255, THREE.SRGBColorSpace).multiply(base)
  } catch {
    return base
  }
}

const textureCache = new Map<string, Promise<THREE.Texture>>()
function loadTexture(url: string, srgb: boolean): Promise<THREE.Texture> {
  const key = url + (srgb ? '|srgb' : '|lin')
  let cached = textureCache.get(key)
  if (!cached) {
    cached = new THREE.TextureLoader().loadAsync(url).then((tex) => {
      tex.flipY = false // glTF UV convention
      tex.colorSpace = srgb ? THREE.SRGBColorSpace : THREE.NoColorSpace
      tex.wrapS = tex.wrapT = THREE.RepeatWrapping
      tex.anisotropy = 8
      return tex
    })
    textureCache.set(key, cached)
  }
  return cached
}

/**
 * Give each outfit mesh a material that mirrors what the mod build will produce from the Blender
 * material and the chosen options: which maps are used, tint, roughness/metalness, cutout, sidedness, glow.
 */
async function applyOutfitMaterials(root: THREE.Object3D, textures: PreviewTexture[]) {
  const meshes: THREE.Mesh[] = []
  root.traverse((o) => {
    if ((o as THREE.Mesh).isMesh) meshes.push(o as THREE.Mesh)
  })
  for (const mesh of meshes) {
    const names = [norm(mesh.name), norm(mesh.parent?.name ?? '')]
    const info =
      textures.find((t) => names.includes(norm(t.mesh))) ??
      textures.find((t) => names.some((n) => n.length > 0 && (n.startsWith(norm(t.mesh)) || norm(t.mesh).startsWith(n)))) ??
      (textures.length === 1 ? textures[0] : undefined)
    if (!info) continue
    const o = info.options
    const material = new THREE.MeshStandardMaterial({
      color: new THREE.Color().setRGB(
        info.baseColorFactor[0] * o.tint[0],
        info.baseColorFactor[1] * o.tint[1],
        info.baseColorFactor[2] * o.tint[2],
      ),
      roughness: o.roughness ?? info.roughness,
      metalness: o.metallic ?? info.metallic,
      // The game culls back faces unless the two-sided shader is chosen; show the same.
      side: o.doubleSided && !o.glow ? THREE.DoubleSide : THREE.FrontSide,
    })
    if (o.useBaseColorTexture && info.baseColorUrl) material.map = await loadTexture(info.baseColorUrl, true)
    if (o.useNormalMap && info.normalUrl && o.normalStrength > 0.001) {
      material.normalMap = await loadTexture(info.normalUrl, false)
      material.normalScale.set(o.normalStrength, o.invertNormalGreen ? -o.normalStrength : o.normalStrength)
    }
    if (info.metalRoughUrl) {
      const tex = await loadTexture(info.metalRoughUrl, false)
      if (o.useRoughnessTexture) material.roughnessMap = tex // green channel
      if (o.useMetallicTexture) material.metalnessMap = tex // blue channel
    }
    if (o.useOcclusion && info.occlusionUrl) material.aoMap = await loadTexture(info.occlusionUrl, false)
    if (o.transparency === 'cutout' && !o.glow && material.map) material.alphaTest = 0.5
    if (o.glow) {
      const f = info.emissiveFactor.some((v) => v > 0.001) ? info.emissiveFactor : [1, 1, 1]
      material.emissive.setRGB(f[0], f[1], f[2])
      if (info.emissiveUrl) material.emissiveMap = await loadTexture(info.emissiveUrl, true)
      material.emissiveIntensity = o.glowStrength
    } else if ((o.flat ?? 0) > 0.001) {
      // Flat look: that share of the colour is self-lit, the rest is lit normally.
      const share = Math.min(1, o.flat ?? 0)
      material.emissive.copy(material.color).multiplyScalar(share)
      material.emissiveMap = material.map
      material.emissiveIntensity = o.flatBrightness ?? 1
      material.color.multiplyScalar(1 - share)
    }
    addSplatterOverlay(material)
    const old = mesh.material
    mesh.material = material
    ;(Array.isArray(old) ? old : [old]).forEach((m) => m.dispose())
  }
}

/** A small sky dome rendered into an environment map, so materials reflect a daytime sky and ground. */
function makeDaylightEnvironment(renderer: THREE.WebGLRenderer): THREE.Texture {
  const sky = new THREE.Scene()
  const geo = new THREE.SphereGeometry(10, 32, 16)
  const colors: number[] = []
  const zenith = new THREE.Color(0x5b95d6)
  const horizon = new THREE.Color(0xdfe9f2)
  const ground = new THREE.Color(0x6b5d48)
  const pos = geo.attributes.position
  const c = new THREE.Color()
  for (let i = 0; i < pos.count; i++) {
    const h = pos.getY(i) / 10
    if (h >= 0) c.copy(horizon).lerp(zenith, Math.pow(h, 0.6))
    else c.copy(horizon).lerp(ground, Math.min(1, -h * 4))
    colors.push(c.r, c.g, c.b)
  }
  geo.setAttribute('color', new THREE.Float32BufferAttribute(colors, 3))
  sky.add(new THREE.Mesh(geo, new THREE.MeshBasicMaterial({ vertexColors: true, side: THREE.BackSide })))
  // A bright disc where the sun is gives metals and smooth surfaces a highlight to catch.
  const sun = new THREE.Mesh(new THREE.SphereGeometry(0.9, 16, 8), new THREE.MeshBasicMaterial({ color: 0xfff4e0 }))
  sun.material.color.multiplyScalar(12)
  sun.position.set(-4.5, 7, -5.5)
  sky.add(sun)
  const pmrem = new THREE.PMREMGenerator(renderer)
  const env = pmrem.fromScene(sky, 0.02).texture
  pmrem.dispose()
  geo.dispose()
  return env
}

export const Preview3D = forwardRef<Preview3DHandle, Props>(function Preview3D(
  { bodyUrl, headUrl, extraUrls, privateUrls, swing, outfitUrl, animationUrl, animationPanel, onAnimationEnd, partners, held, splatterUrl, outfitTextures, bodyTextures, hiddenRegions, hiddenRegionNames, emptyMessage }: Props,
  ref,
) {
  const mountRef = useRef<HTMLDivElement>(null)
  const stateRef = useRef<{
    scene: THREE.Scene
    camera: THREE.PerspectiveCamera
    controls: OrbitControls
    renderer: THREE.WebGLRenderer
    body?: Loaded
    head?: Loaded
    extras?: Loaded[]
    privates?: Loaded[]
    outfit?: Loaded
    swing?: Loaded
    swingBones?: SwingBone[]
    clip?: THREE.AnimationClip
    /** The animation file the clip came from, to tell when another one was asked for meanwhile. */
    clipUrl?: string
    /** Stand-in figures for the other characters of a cutscene clip. */
    partners?: Loaded[]
    partnerGroups?: THREE.Group[]
    /** For each partner model: how its clip runs against the player's. */
    partnerTimes?: { rate: number; offset: number }[]
    /** The animation was just put somewhere else by hand: that jump back is not its end. */
    skipEnd?: boolean
    playing: boolean
    hemi: THREE.HemisphereLight
    key: THREE.DirectionalLight
    rim: THREE.DirectionalLight
    floor: THREE.Mesh<THREE.CircleGeometry, THREE.MeshStandardMaterial>
    grid: THREE.Object3D
    daylightEnv?: THREE.Texture
    resize: () => void
  } | null>(null)

  const [playing, setPlaying] = useState(true)
  // the outfit in plain colours, without its textures
  const [plain, setPlain] = useState(false)
  const plainRef = useRef(false)
  plainRef.current = plain
  // the Animations panel: open or not, and where the animation is
  const [animOpen, setAnimOpen] = useState(false)
  const animOpenRef = useRef(false)
  animOpenRef.current = animOpen
  const [clipTime, setClipTime] = useState(0)
  // the panel's size, dragged by its left or bottom edge and remembered
  const [animSize, setAnimSize] = useState<{ w: number; h: number | null }>(() => {
    try {
      const saved = JSON.parse(localStorage.getItem('bg3mm-anim-size') ?? 'null')
      if (saved && typeof saved.w === 'number') return { w: saved.w, h: typeof saved.h === 'number' ? saved.h : null }
    } catch {
      /* no saved size */
    }
    return { w: 340, h: null }
  })
  const animPanelRef = useRef<HTMLDivElement>(null)
  const dragAnimPanel = (e: React.PointerEvent, wide: boolean, tall: boolean) => {
    const panel = animPanelRef.current
    const room = panel?.parentElement
    if (!panel || !room) return
    e.preventDefault()
    const from = { x: e.clientX, y: e.clientY, w: panel.offsetWidth, h: panel.offsetHeight }
    let size = animSize
    const move = (ev: PointerEvent) => {
      size = {
        w: wide ? Math.max(260, Math.min(room.clientWidth - 24, from.w + (from.x - ev.clientX))) : size.w,
        h: tall ? Math.max(260, Math.min(room.clientHeight - 60, from.h + (ev.clientY - from.y))) : size.h,
      }
      setAnimSize(size)
    }
    const up = () => {
      window.removeEventListener('pointermove', move)
      window.removeEventListener('pointerup', up)
      try {
        localStorage.setItem('bg3mm-anim-size', JSON.stringify(size))
      } catch {
        /* the size is then simply not remembered */
      }
    }
    window.addEventListener('pointermove', move)
    window.addEventListener('pointerup', up)
  }
  const [clipLength, setClipLength] = useState(0)
  const [loadedTick, setLoadedTick] = useState(0)
  const animEndRef = useRef(onAnimationEnd)
  animEndRef.current = onAnimationEnd
  const animUrlRef = useRef(animationUrl)
  animUrlRef.current = animationUrl
  const [showBody, setShowBody] = useState(true)
  const [bright, setBright] = useState(false)
  // Private parts stay out of view until asked for; the choice is remembered.
  const [showPrivate, setShowPrivate] = useState(() => {
    try {
      return localStorage.getItem(PRIVATE_KEY) === '1'
    } catch {
      return false
    }
  })
  const [hasPrivate, setHasPrivate] = useState(false)
  const [hasSwing, setHasSwing] = useState(false)
  // the swing follows the settings as they are changed, without reloading the model
  const swingSettingRef = useRef(swing?.settings)
  swingSettingRef.current = swing?.settings
  const [daylight, setDaylight] = useState(true)
  const [showWear, setShowWear] = useState(false)
  // Body parts the item covers: cut away like in game, or shown in red to see what is cut.
  const [regionMode, setRegionMode] = useState<'hide' | 'show' | 'off'>('hide')
  const [regionTriangles, setRegionTriangles] = useState(0)
  const [blood, setBlood] = useState(0.6)
  const [dirt, setDirt] = useState(0.4)
  const [error, setError] = useState<string | null>(null)
  const [loading, setLoading] = useState(false)
  // Bumped whenever a new outfit model is in the scene, so its materials get applied.
  const [loadedVersion, setLoadedVersion] = useState(0)
  // Shape keys of the models in view, for trying them out here (nothing is saved).
  const [shapeNames, setShapeNames] = useState<string[]>([])
  const [shapeOpen, setShapeOpen] = useState(false)
  const [shapeValues, setShapeValues] = useState<Record<string, number>>({})
  const [shapeTest, setShapeTest] = useState<ShapeKeyTest | null>(null)
  const [shapeFilter, setShapeFilter] = useState('')
  const [facePose, setFacePose] = useState('')
  const [blinking, setBlinking] = useState(false)
  const shapeRef = useRef<{ values: Record<string, number>; blink: number; blinkSources: { name: string; weight: number }[] }>({
    values: {},
    blink: 0,
    blinkSources: [],
  })

  // Whether the camera has been put in front of a model yet.
  const framedRef = useRef(false)
  // One-time renderer setup.
  useEffect(() => {
    const mount = mountRef.current!
    const scene = new THREE.Scene()
    ;(window as unknown as { __bg3scene?: THREE.Scene }).__bg3scene = scene // for looking at the scene from the browser console
    const camera = new THREE.PerspectiveCamera(35, 1, 0.05, 100)
    camera.position.set(0, 1.25, -4.2)

    // alpha lets the icon snapshot render on a transparent background
    const renderer = new THREE.WebGLRenderer({ antialias: true, alpha: true })
    renderer.setPixelRatio(Math.min(window.devicePixelRatio, 2))
    renderer.shadowMap.enabled = true
    renderer.shadowMap.type = THREE.PCFSoftShadowMap
    renderer.outputColorSpace = THREE.SRGBColorSpace
    mount.appendChild(renderer.domElement)

    const controls = new OrbitControls(camera, renderer.domElement)
    controls.target.set(0, 0.95, 0)
    controls.enableDamping = true
    controls.minDistance = 0.3
    controls.maxDistance = 12
    // where the user turned the view to is kept, so a page that reloads itself shows the model the same way
    const keepView = () => saveView(camera, controls)
    controls.addEventListener('end', keepView)
    window.addEventListener('pagehide', keepView)

    const hemi = new THREE.HemisphereLight(0xbfd4ff, 0x1a2233, 1.1)
    scene.add(hemi)
    const key = new THREE.DirectionalLight(0xffffff, 2.2)
    key.position.set(-2.5, 4, -3)
    key.castShadow = true
    key.shadow.mapSize.set(2048, 2048)
    key.shadow.bias = -0.0005
    key.shadow.normalBias = 0.03
    key.shadow.camera.left = -2
    key.shadow.camera.right = 2
    key.shadow.camera.top = 3
    key.shadow.camera.bottom = -1
    scene.add(key)
    const rim = new THREE.DirectionalLight(0x6ea8ff, 1.4)
    rim.position.set(3, 2.5, 3)
    scene.add(rim)

    const floor = new THREE.Mesh(
      new THREE.CircleGeometry(8, 64),
      new THREE.MeshStandardMaterial({ color: 0x0f1a2e, roughness: 0.95 }),
    )
    floor.rotation.x = -Math.PI / 2
    floor.receiveShadow = true
    scene.add(floor)
    const grid = new THREE.GridHelper(16, 32, 0x2b4a80, 0x16263f)
    grid.position.y = 0.001
    scene.add(grid)

    const resize = () => {
      const w = mount.clientWidth
      const h = mount.clientHeight
      if (w === 0 || h === 0) return
      renderer.setSize(w, h, false)
      camera.aspect = w / h
      camera.updateProjectionMatrix()
    }
    const st = { scene, camera, controls, renderer, playing: true, hemi, key, rim, floor, grid, resize }
    stateRef.current = st
    const ro = new ResizeObserver(resize)
    ro.observe(mount)
    resize()

    const clock = new THREE.Clock()
    let raf = 0
    let sinceTime = 0
    let lastClipTime = 0
    let stillFor = 0
    const tick = () => {
      raf = requestAnimationFrame(tick)
      const dt = clock.getDelta()
      const s = stateRef.current
      if (s) {
        if (s.playing) {
          s.body?.mixer.update(dt)
          s.head?.mixer.update(dt)
          s.extras?.forEach((l) => l.mixer.update(dt))
          s.privates?.forEach((l) => l.mixer.update(dt))
          s.outfit?.mixer.update(dt)
          s.swing?.mixer.update(dt)
          // the others follow the player's clip: each at the moment the timeline has it at
          if (s.partners && s.partnerTimes) {
            const lead = (s.body ?? s.outfit)?.mixer
            const span = s.clip?.duration ?? 0
            const at = lead && span > 0 ? lead.time % span : 0
            s.partners.forEach((l, i) => l.mixer.setTime(Math.max(0, at * s.partnerTimes![i].rate + s.partnerTimes![i].offset)))
          }
          if (s.swing && s.swingBones?.length) stepSwing(s.swingBones, dt, swingSettingRef.current)
        }
        // the end of the animation: told once each time it comes round
        {
          const mixer = (s.body ?? s.outfit)?.mixer
          const length = s.clip?.duration ?? 0
          if (s.playing && mixer && length > 0.05) {
            const now = mixer.time % length
            if (s.skipEnd) s.skipEnd = false
            else if (now < lastClipTime - 0.001) animEndRef.current?.()
            lastClipTime = now
            stillFor = 0
          } else if (s.playing && s.clip && length <= 0.05) {
            // a still pose has no end of its own: it counts as over after a moment
            stillFor += dt
            if (stillFor > 1.5) {
              stillFor = 0
              animEndRef.current?.()
            }
          }
        }
        // where the animation is, for the panel's time bar (a few times a second is enough)
        sinceTime += dt
        if (animOpenRef.current && sinceTime > 0.1) {
          sinceTime = 0
          const mixer = (s.body ?? s.outfit)?.mixer
          const length = s.clip?.duration ?? 0
          if (mixer && length > 0) setClipTime(mixer.time % length)
        }
        s.controls.update()
        s.renderer.render(s.scene, s.camera)
      }
    }
    tick()

    return () => {
      cancelAnimationFrame(raf)
      ro.disconnect()
      window.removeEventListener('pagehide', keepView)
      controls.dispose()
      stateRef.current?.daylightEnv?.dispose()
      renderer.dispose()
      mount.removeChild(renderer.domElement)
      stateRef.current = null
    }
  }, [])

  // Lighting look: "Daylight" approximates the game outdoors at midday; "Studio" is neutral and dark.
  useEffect(() => {
    const st = stateRef.current
    if (!st) return
    const boost = bright ? 1.5 : 1
    if (daylight) {
      st.daylightEnv ??= makeDaylightEnvironment(st.renderer)
      st.scene.environment = st.daylightEnv
      st.scene.environmentIntensity = 0.85
      st.scene.background = new THREE.Color(0xb9cfe3)
      st.scene.fog = new THREE.Fog(0xb9cfe3, 10, 30)
      st.renderer.toneMapping = THREE.ACESFilmicToneMapping
      st.renderer.toneMappingExposure = 0.95
      // Sky light comes from the environment map; the sun is warm and strong, as at midday.
      st.hemi.intensity = 0.25
      st.hemi.color.set(0xcfe2ff)
      st.hemi.groundColor.set(0x8a7a60)
      st.key.color.set(0xfff0d8)
      st.key.intensity = 3.4 * boost
      st.rim.intensity = 0.25
      st.floor.material.color.set(0x8c7c62)
      st.grid.visible = false
    } else {
      st.scene.environment = null
      st.scene.background = new THREE.Color(0x0b1220)
      st.scene.fog = new THREE.Fog(0x0b1220, 8, 22)
      st.renderer.toneMapping = THREE.NoToneMapping
      st.hemi.intensity = 1.1
      st.hemi.color.set(0xbfd4ff)
      st.hemi.groundColor.set(0x1a2233)
      st.key.color.set(0xffffff)
      st.key.intensity = 2.2 * boost
      st.rim.intensity = 1.4
      st.floor.material.color.set(0x0f1a2e)
      st.grid.visible = true
    }
  }, [daylight, bright])

  // (Re)load models whenever the URLs change.
  useEffect(() => {
    const st = stateRef.current
    if (!st) return
    let cancelled = false
    const loader = new GLTFLoader()

    const remove = (l?: Loaded) => {
      if (!l) return
      l.mixer.stopAllAction()
      st.scene.remove(l.root)
      l.root.traverse((o) => {
        const m = o as THREE.Mesh
        if (m.isMesh) {
          m.geometry.dispose()
          const mats = Array.isArray(m.material) ? m.material : [m.material]
          mats.forEach((x) => x.dispose())
        }
      })
    }
    remove(st.body)
    remove(st.head)
    st.extras?.forEach(remove)
    st.extras = undefined
    st.privates?.forEach(remove)
    st.privates = undefined
    remove(st.swing)
    st.swing = undefined
    st.swingBones = undefined
    setHasPrivate(false)
    setHasSwing(false)
    remove(st.outfit)
    st.head = undefined
    st.body = undefined
    st.outfit = undefined
    st.clip = undefined
    setError(null)

    if (!bodyUrl && !outfitUrl) return

    setLoading(true)
    const load = async (url: string, color: number, roughness: number, keepStock = false): Promise<Loaded> => {
      const gltf = await loader.loadAsync(url)
      applyMaterial(gltf.scene, color, roughness, keepStock)
      return { root: gltf.scene, mixer: new THREE.AnimationMixer(gltf.scene) }
    }

    const startUrl = animUrlRef.current
    ;(async () => {
      try {
        const [body, head, outfit, anim, extras, privates, swingPiece] = await Promise.all([
          bodyUrl ? load(bodyUrl, BODY_COLOR, 0.6, true) : Promise.resolve(undefined),
          // A head that fails to load must not take the whole preview down with it.
          headUrl ? load(headUrl, BODY_COLOR, 0.6, true).catch(() => undefined) : Promise.resolve(undefined),
          outfitUrl ? load(outfitUrl, OUTFIT_COLOR, 0.6) : Promise.resolve(undefined),
          startUrl ? loader.loadAsync(startUrl) : Promise.resolve(undefined),
          Promise.all((extraUrls ?? []).map((u) => load(u, BODY_COLOR, 0.6, true).catch(() => undefined))),
          Promise.all((privateUrls ?? []).map((u) => load(u, BODY_COLOR, 0.6, true).catch(() => undefined))),
          swing?.url ? load(swing.url, OUTFIT_COLOR, 0.6).catch(() => undefined) : Promise.resolve(undefined),
        ])
        if (cancelled || !stateRef.current) return
        st.body = body
        st.head = head
        st.extras = extras.filter((l): l is Loaded => !!l)
        st.privates = privates.filter((l): l is Loaded => !!l)
        st.outfit = outfit
        st.swing = swingPiece
        outfit?.root.traverse((o) => {
          if ((o as THREE.Mesh).isMesh && isPhysicsMesh(o)) o.visible = false
        })
        st.clip = anim?.animations[0]
        st.clipUrl = startUrl
        setClipLength(st.clip?.duration ?? 0)
        setLoadedTick((n) => n + 1)
        // The game's curves are sparse spline knots and arrive marked as stepped, which makes bones
        // hold a pose and then snap. Blend between the keys instead.
        st.clip?.tracks.forEach((track) => track.setInterpolation(THREE.InterpolateLinear))
        for (const l of [body, head, outfit, swingPiece, ...st.extras, ...st.privates]) {
          if (!l) continue
          st.scene.add(l.root)
          // Tracks are bound by bone name, so one clip drives both skeletons in sync.
          if (st.clip) l.mixer.clipAction(st.clip).play()
        }
        if (body) body.root.visible = showBody
        if (head) head.root.visible = showBody
        st.extras.forEach((l) => (l.root.visible = showBody))
        st.privates.forEach((l) => (l.root.visible = showBody && showPrivate))
        // A race's own body carries its private-parts mesh inside the body model.
        let own = false
        body?.root.traverse((o) => {
          if ((o as THREE.Mesh).isMesh && isPrivatePart(o)) {
            own = true
            o.visible = showPrivate
          }
        })
        // The private part on its swinging bones stands in for the still copy inside the body model.
        if (swingPiece) {
          const wanted = new Set((swing?.bones ?? []).map((n) => n.toLowerCase().replace(/[^a-z0-9]/g, '')))
          const list: SwingBone[] = []
          swingPiece.root.traverse((o) => {
            if ((o as THREE.Mesh).isMesh && isPhysicsMesh(o)) o.visible = false
            if (!wanted.has(o.name.toLowerCase().replace(/[^a-z0-9]/g, ''))) return
            const child = o.children.find((c) => (c as THREE.Bone).isBone)
            const tip = child ? child.position.clone() : new THREE.Vector3(0.04, 0, 0)
            if (tip.length() < 0.005) tip.set(0.04, 0, 0)
            list.push({ bone: o, rest: o.quaternion.clone(), tip, vel: new THREE.Vector3() })
          })
          st.swingBones = list // traversal goes parents first, which is the order they are stepped in
          swingPiece.root.visible = showPrivate
          for (const l of [outfit, body])
            l?.root.traverse((o) => {
              if ((o as THREE.Mesh).isMesh && isPrivatePart(o)) {
                o.userData.swingStandIn = true
                o.visible = false
              }
            })
          if (outfitTextures && outfitTextures.length > 0) applyOutfitMaterials(swingPiece.root, outfitTextures).catch(() => undefined)
          own = true
        }
        setHasSwing(!!swingPiece && (st.swingBones?.length ?? 0) > 0)
        setHasPrivate(own || st.privates.length > 0)

        // Frame whatever was loaded.
        const box = new THREE.Box3()
        for (const l of [body, head, outfit]) if (l) box.expandByObject(l.root)
        // Only the first one: after that the view stays as the user has it, also when another entry is picked.
        if (!box.isEmpty() && !framedRef.current) {
          framedRef.current = true
          const size = box.getSize(new THREE.Vector3())
          const center = box.getCenter(new THREE.Vector3())
          const height = Math.max(size.y, 0.5)
          st.controls.target.set(center.x, center.y, center.z)
          // a creature can be longer or wider than it is tall (a mod's car, a beast): all of it has to fit
          const reach = Math.max(height, size.x * 0.75, size.z * 0.75)
          const dist = (reach * 0.62) / Math.tan((st.camera.fov * Math.PI) / 360)
          if (body || head) {
            // BG3 characters face -Z, so the camera sits on that side.
            st.camera.position.set(center.x - dist * 0.25, center.y + height * 0.08, center.z - dist)
          } else {
            // A weapon or shield on its own lies along Z: look at it from the side, far enough to see all of it.
            const span = Math.max(size.x, size.y, size.z, 0.3)
            const away = (span * 1.2) / Math.tan((st.camera.fov * Math.PI) / 360)
            st.camera.position.set(center.x + away * 0.85, center.y + away * 0.35, center.z - away * 0.4)
          }
          // the first model after a reload is shown the way the user had it turned
          restoreView(st.camera, st.controls)
        }
        // Shape keys start at rest. A file read back from the game's format stores each move as a fraction
        // of one length and gives that length as the starting weight: it becomes the scale of the slider.
        const names: string[] = []
        for (const l of [body, head, outfit, ...st.extras]) {
          l?.root.traverse((o) => {
            const m = o as THREE.Mesh
            if (!m.isMesh || !m.morphTargetDictionary || !m.morphTargetInfluences) return
            m.userData.shapeScale = m.morphTargetInfluences.map((w) => (w > 0 ? w : 1))
            m.morphTargetInfluences.fill(0)
            for (const n of Object.keys(m.morphTargetDictionary)) if (!names.includes(n)) names.push(n)
          })
        }
        setShapeNames(names)
        setShapeValues({})
        setFacePose('')
        setLoadedVersion((v) => v + 1)
      } catch (e) {
        if (!cancelled) setError(e instanceof Error ? e.message : String(e))
      } finally {
        if (!cancelled) setLoading(false)
      }
    })()

    return () => {
      cancelled = true
    }
    // showBody is applied by its own effect below
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [bodyUrl, headUrl, outfitUrl, (extraUrls ?? []).join('|'), (privateUrls ?? []).join('|'), swing?.url, (swing?.bones ?? []).join('|')])

  // Another animation: only the clip changes, the models stay as they are (no reload, no flicker).
  useEffect(() => {
    const st = stateRef.current
    if (!st || (!st.body && !st.outfit) || st.clipUrl === animationUrl) return
    let gone = false
    ;(async () => {
      try {
        const clip = animationUrl ? (await new GLTFLoader().loadAsync(animationUrl)).animations[0] : undefined
        const s = stateRef.current
        if (gone || !s) return
        clip?.tracks.forEach((track) => track.setInterpolation(THREE.InterpolateLinear))
        // The same animation with another correction (its file is "<name>__<amounts>.glb") stays at the moment
        // it was at, playing or paused, so a slider shows its effect on the very frame being looked at.
        const nameOf = (url?: string) => (url ?? '').split('?')[0].split('/').pop()!.replace(/\.glb$/i, '').split('__')[0]
        const before = (s.body ?? s.outfit)?.mixer
        const same = !!clip && !!s.clip && nameOf(s.clipUrl) === nameOf(animationUrl)
        const at = same && before && s.clip!.duration > 0 ? Math.min(before.time % s.clip!.duration, clip!.duration) : 0
        for (const l of [s.body, s.head, s.outfit, s.swing, ...(s.extras ?? []), ...(s.privates ?? [])]) {
          if (!l) continue
          l.mixer.stopAllAction()
          if (s.clip) l.mixer.uncacheClip(s.clip)
          if (clip) l.mixer.clipAction(clip).play()
          l.mixer.setTime(at)
        }
        s.clip = clip
        s.clipUrl = animationUrl
        s.skipEnd = true
        setClipLength(clip?.duration ?? 0)
        setClipTime(at)
      } catch (e) {
        if (!gone) setError('That animation could not be shown: ' + (e instanceof Error ? e.message : String(e)))
      }
    })()
    return () => {
      gone = true
    }
  }, [animationUrl, loadedTick])

  // What a cutscene has the character hold: pinned to the bone the scene names, so it moves with the hand. A model
  // of the game when one is picked, else a small marker of about the size of a jar.
  const heldKey = JSON.stringify(held ?? [])
  useEffect(() => {
    const st = stateRef.current
    const root = st?.body?.root ?? st?.outfit?.root
    if (!st || !root || !held || held.length === 0) return
    let gone = false
    const added: THREE.Object3D[] = []
    ;(async () => {
      for (const h of held) {
        // on a bone, or (no bone named) standing in the scene
        const bone = h.bone ? root.getObjectByName(h.bone) : st.scene
        if (!bone) continue
        let thing: THREE.Object3D
        if (h.url) {
          try {
            thing = (await new GLTFLoader().loadAsync(h.url)).scene
            thing.traverse((o) => {
              const mesh = o as THREE.Mesh
              if (mesh.isMesh && /_LOD[0-9]+$/.test(mesh.name)) mesh.visible = false
              if (mesh.isMesh) mesh.frustumCulled = false
            })
          } catch {
            continue
          }
        } else {
          thing = new THREE.Mesh(
            new THREE.CylinderGeometry(0.035, 0.035, 0.11, 16),
            new THREE.MeshStandardMaterial({ color: 0xe0a030, roughness: 0.5, transparent: true, opacity: 0.85 }),
          )
        }
        if (gone) return
        placeThing(thing, h)
        bone.add(thing)
        added.push(thing)
      }
    })()
    return () => {
      gone = true
      for (const t of added) t.removeFromParent()
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [heldKey, loadedTick])

  // The other characters of a cutscene clip. From the game's timeline: its real models, at the place and facing the
  // timeline gives, each playing its own clip in step with the player's. Found by name only: a plain grey figure in
  // the game's camp clothes, a step in front of the character and facing it.
  const partnersKey = JSON.stringify(partners ?? [])
  useEffect(() => {
    const st = stateRef.current
    if (!st) return
    const drop = () => {
      const s = stateRef.current
      for (const l of s?.partners ?? []) {
        l.mixer.stopAllAction()
        l.root.removeFromParent()
      }
      for (const g of s?.partnerGroups ?? []) s!.scene.remove(g)
      if (s) {
        s.partners = undefined
        s.partnerGroups = undefined
        s.partnerTimes = undefined
      }
    }
    drop()
    if (!partners || partners.length === 0) return
    let gone = false
    ;(async () => {
      const loader = new GLTFLoader()
      const made: Loaded[] = []
      const times: { rate: number; offset: number }[] = []
      const groups: THREE.Group[] = []
      let standIns = 0
      for (const p of partners) {
        // never shown bare: a figure comes with what it wears
        if (!p.modelUrls || p.modelUrls.length < 2) continue
        try {
          const [anim, ...models] = await Promise.all([loader.loadAsync(p.animationUrl), ...p.modelUrls.map((u) => loader.loadAsync(u))])
          const clip = anim.animations[0]
          clip?.tracks.forEach((track) => track.setInterpolation(THREE.InterpolateLinear))
          const group = new THREE.Group()
          models.forEach((model, index) => {
            if (p.real) applyMaterial(model.scene, BODY_COLOR, 0.6, true)
            const grey = new THREE.MeshStandardMaterial({ color: index === 0 ? 0x8d97a8 : 0x5d6675, roughness: 0.9, metalness: 0 })
            model.scene.traverse((o) => {
              const mesh = o as THREE.Mesh
              if (!mesh.isMesh) return
              // the lower-detail copies, the cloth-simulation mesh and any private-part piece are not drawn
              if (/_LOD[0-9]+$/.test(mesh.name) || isPhysicsMesh(mesh) || isPrivatePart(mesh)) mesh.visible = false
              if (!p.real) mesh.material = grey
              mesh.frustumCulled = false
            })
            const mixer = new THREE.AnimationMixer(model.scene)
            if (clip) mixer.clipAction(clip).play()
            group.add(model.scene)
            // what the scene puts in this character's hands
            if (index === 0)
              for (const h of p.held ?? []) {
                const bone = h.bone ? model.scene.getObjectByName(h.bone) : null
                if (!bone || !h.url) continue
                loader
                  .loadAsync(h.url)
                  .then((item) => {
                    item.scene.traverse((o) => {
                      const mesh = o as THREE.Mesh
                      if (mesh.isMesh && /_LOD[0-9]+$/.test(mesh.name)) mesh.visible = false
                      if (mesh.isMesh) mesh.frustumCulled = false
                    })
                    placeThing(item.scene, h)
                    bone.add(item.scene)
                  })
                  .catch(() => undefined)
              }
            made.push({ root: model.scene, mixer })
            times.push({ rate: p.real ? (p.rate ?? 1) : 1, offset: p.real ? (p.offset ?? 0) : 0 })
          })
          if (p.position && p.position.length >= 3) {
            // the timeline's own place and facing, seen from the player's clip (the game's sideways axis runs the
            // other way round from the viewer's)
            group.position.set(-p.position[0], p.position[1], p.position[2])
            group.rotation.y = -(p.yaw ?? 0)
          } else {
            group.position.set(standIns * 0.75, 0, 0.9)
            group.rotation.y = Math.PI
            standIns = standIns <= 0 ? -standIns + 1 : -standIns
          }
          groups.push(group)
        } catch {
          /* a figure that cannot be loaded is simply not there */
        }
      }
      const s = stateRef.current
      if (gone || !s) return
      for (const g of groups) s.scene.add(g)
      s.partners = made
      s.partnerGroups = groups
      s.partnerTimes = times
      const main = (s.body ?? s.outfit)?.mixer
      const length = s.clip?.duration ?? 0
      const now = main && length > 0 ? main.time % length : 0
      made.forEach((l, i) => l.mixer.setTime(Math.max(0, now * times[i].rate + times[i].offset)))
    })()
    return () => {
      gone = true
      drop()
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [partnersKey, loadedTick])

  /** Puts the animation at a moment and holds it there. */
  const seek = (time: number) => {
    const s = stateRef.current
    if (!s) return
    setPlaying(false)
    s.skipEnd = true
    for (const l of [s.body, s.head, s.outfit, s.swing, ...(s.extras ?? []), ...(s.privates ?? [])]) l?.mixer.setTime(time)
    s.partners?.forEach((l, i) => l.mixer.setTime(Math.max(0, time * (s.partnerTimes?.[i].rate ?? 1) + (s.partnerTimes?.[i].offset ?? 0))))
    setClipTime(time)
  }

  // What the game's drivers are made of on this model, and the game's own face poses.
  const shapeKey = shapeNames.join('|')
  useEffect(() => {
    if (shapeNames.length === 0) {
      setShapeTest(null)
      return
    }
    let off = false
    api
      .shapeKeyTest(shapeNames)
      .then((t) => {
        if (!off) setShapeTest(t)
      })
      .catch(() => {
        if (!off) setShapeTest(null)
      })
    return () => {
      off = true
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [shapeKey])

  const applyShapes = () => {
    const st = stateRef.current
    if (!st) return
    const { values, blink, blinkSources } = shapeRef.current
    for (const l of [st.body, st.head, st.outfit, ...(st.extras ?? [])]) {
      l?.root.traverse((o) => {
        const m = o as THREE.Mesh
        if (!m.isMesh || !m.morphTargetDictionary || !m.morphTargetInfluences) return
        const scale: number[] = m.userData.shapeScale ?? []
        for (const [name, index] of Object.entries(m.morphTargetDictionary)) {
          let w = values[name] ?? 0
          if (blink > 0) for (const s of blinkSources) if (s.name === name) w += blink * s.weight
          m.morphTargetInfluences[index] = w * (scale[index] ?? 1)
        }
      })
    }
  }
  useEffect(() => {
    shapeRef.current.values = shapeValues
    shapeRef.current.blinkSources = shapeTest?.drivers.find((d) => d.driver === 'blink')?.sources ?? []
    applyShapes()
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [shapeValues, shapeTest, loadedVersion])
  // Opening the tester brings the camera to the part that has the shape keys (the face).
  useEffect(() => {
    const st = stateRef.current
    if (!st || !shapeOpen) return
    const box = new THREE.Box3()
    for (const l of [st.body, st.head, st.outfit, ...(st.extras ?? [])]) {
      l?.root.traverse((o) => {
        const m = o as THREE.Mesh
        if (!m.isMesh || !m.morphTargetDictionary || Object.keys(m.morphTargetDictionary).length === 0) return
        // where the mesh is drawn (a skinned mesh sits where its bones put it, not where its file has it)
        const skinned = m as unknown as THREE.SkinnedMesh
        if (skinned.isSkinnedMesh) {
          skinned.computeBoundingBox()
          if (skinned.boundingBox) box.union(skinned.boundingBox.clone().applyMatrix4(m.matrixWorld))
        } else box.expandByObject(m)
      })
    }
    if (box.isEmpty()) return
    const size = box.getSize(new THREE.Vector3())
    const center = box.getCenter(new THREE.Vector3())
    const reach = Math.max(size.x, size.y, 0.12)
    const dist = (reach * 0.75) / Math.tan((st.camera.fov * Math.PI) / 360)
    st.controls.target.copy(center)
    // BG3 characters face -Z, so the camera sits on that side.
    st.camera.position.set(center.x - dist * 0.2, center.y + reach * 0.05, center.z - dist)
    st.controls.update()
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [shapeOpen, loadedVersion])
  // Blinking as the mod's script does it in game: closed for a moment every few seconds.
  useEffect(() => {
    if (!blinking) {
      shapeRef.current.blink = 0
      applyShapes()
      return
    }
    const timer = window.setInterval(() => {
      const t = (performance.now() / 1000) % 3.4
      shapeRef.current.blink = t < 0.09 ? t / 0.09 : t < 0.2 ? 1 - (t - 0.09) / 0.11 : 0
      applyShapes()
    }, 30)
    return () => window.clearInterval(timer)
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [blinking])
  const showFacePose = (name: string) => {
    setFacePose(name)
    const pose = shapeTest?.expressions.find((e) => e.name === name)
    const values: Record<string, number> = {}
    if (pose && shapeTest)
      for (const [driver, w] of Object.entries(pose.weights))
        for (const s of shapeTest.drivers.find((d) => d.driver === driver)?.sources ?? [])
          values[s.name] = Math.min(1.5, (values[s.name] ?? 0) + w * s.weight)
    setShapeValues(values)
  }

  // Flat colours: every part of the outfit in one plain colour (the average of its texture), to judge the shape
  // and the fit without the texture's detail. Cut-out parts keep their texture, or they would turn into cards.
  const applyPlain = () => {
    const st = stateRef.current
    if (!st) return
    for (const root of [st.outfit?.root, st.swing?.root]) {
      root?.traverse((o) => {
        const mesh = o as THREE.Mesh
        if (!mesh.isMesh || mesh.userData.regionOverlay || Array.isArray(mesh.material)) return
        const current = mesh.material as THREE.MeshStandardMaterial
        if (plainRef.current) {
          if (current.userData?.plain || current.alphaTest > 0 || current.transparent) return
          const flat = new THREE.MeshStandardMaterial({ color: averageColour(current), roughness: 0.85, metalness: 0, side: current.side })
          flat.userData.plain = true
          mesh.userData.textured = current
          mesh.material = flat
        } else if (current.userData?.plain && mesh.userData.textured) {
          mesh.material = mesh.userData.textured
          mesh.userData.textured = undefined
        }
      })
    }
  }
  useEffect(() => {
    applyPlain()
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [plain, loadedVersion])

  // Materials follow the options live, without reloading the model or moving the camera.
  const materialsKey = JSON.stringify(outfitTextures ?? [])
  useEffect(() => {
    const st = stateRef.current
    if (!st?.outfit || !outfitTextures || outfitTextures.length === 0) return
    let cancelled = false
    const root = st.outfit.root
    applyOutfitMaterials(root, outfitTextures)
      .then(() => applyPlain())
      .catch((e) => {
        if (!cancelled) setError(e instanceof Error ? e.message : String(e))
      })
    if (st.swing)
      applyOutfitMaterials(st.swing.root, outfitTextures)
        .then(() => applyPlain())
        .catch(() => undefined)
    return () => {
      cancelled = true
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [materialsKey, loadedVersion])

  // A mod race's own body is drawn with its own materials, like on its own preview.
  const bodyMaterialsKey = JSON.stringify(bodyTextures ?? [])
  useEffect(() => {
    const st = stateRef.current
    if (!st?.body || !bodyTextures || bodyTextures.length === 0) return
    let cancelled = false
    applyOutfitMaterials(st.body.root, bodyTextures).catch((e) => {
      if (!cancelled) setError(e instanceof Error ? e.message : String(e))
    })
    return () => {
      cancelled = true
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [bodyMaterialsKey, loadedVersion])

  useEffect(() => {
    if (stateRef.current) stateRef.current.playing = playing
  }, [playing])

  // Hide (or highlight) the body regions the shown item covers, as the game does.
  const regionsKey = (hiddenRegions ?? []).join(',')
  useEffect(() => {
    const st = stateRef.current
    if (!st?.body) {
      setRegionTriangles(0)
      return
    }
    // With no item in view there is nothing covering the body.
    const regions = st.outfit ? (hiddenRegions ?? []) : []
    setRegionTriangles(applyHiddenRegions(st.body.root, regions, regionMode))
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [regionsKey, regionMode, loadedVersion])

  // Blood & dirt preview: the splatter texture is loaded once; the sliders only change uniforms.
  useEffect(() => {
    if (!splatterUrl) return
    let cancelled = false
    loadTexture(splatterUrl, false).then((tex) => {
      if (!cancelled) overlay.splatMap.value = tex
    })
    return () => {
      cancelled = true
    }
  }, [splatterUrl])

  useEffect(() => {
    overlay.bloodAmount.value = showWear ? blood : 0
    overlay.dirtAmount.value = showWear ? dirt : 0
  }, [showWear, blood, dirt])

  useEffect(() => {
    const st = stateRef.current
    if (st?.body) st.body.root.visible = showBody
    if (st?.head) st.head.root.visible = showBody
    st?.extras?.forEach((l) => (l.root.visible = showBody))
    st?.privates?.forEach((l) => (l.root.visible = showBody && showPrivate))
    st?.body?.root.traverse((o) => {
      if ((o as THREE.Mesh).isMesh && !o.userData.regionOverlay && isPrivatePart(o)) o.visible = showPrivate && !o.userData.swingStandIn
    })
    if (st?.swing) st.swing.root.visible = showPrivate
    try {
      localStorage.setItem(PRIVATE_KEY, showPrivate ? '1' : '0')
    } catch {
      // the choice just is not remembered
    }
  }, [showBody, showPrivate])

  const capturePortrait = (): string | null => {
    const st = stateRef.current
    const subject = st?.body ?? st?.outfit
    if (!st || !subject) return null
    const { scene, camera, renderer } = st
    const saved = {
      background: scene.background,
      fog: scene.fog,
      position: camera.position.clone(),
      quaternion: camera.quaternion.clone(),
      aspect: camera.aspect,
      visible: [st.floor, st.grid].map((o) => o.visible),
    }
    try {
      st.floor.visible = false
      st.grid.visible = false
      scene.background = new THREE.Color(0x181c26)
      scene.fog = null
      renderer.setSize(456, 456, false)
      // Head and shoulders: the top fifth of the character, seen a little from the side as in game.
      const box = new THREE.Box3()
      for (const l of [st.body, st.head, st.outfit]) if (l) box.expandByObject(l.root)
      const size = box.getSize(new THREE.Vector3())
      const center = box.getCenter(new THREE.Vector3())
      const radius = size.y * 0.15
      const target = new THREE.Vector3(center.x, box.max.y - size.y * 0.115, center.z)
      const dist = radius / Math.tan((camera.fov * Math.PI) / 360)
      camera.aspect = 1
      camera.position.set(target.x - dist * 0.28, target.y + radius * 0.1, target.z - dist)
      camera.lookAt(target)
      camera.updateProjectionMatrix()
      renderer.render(scene, camera)
      return renderer.domElement.toDataURL('image/png')
    } finally {
      st.floor.visible = saved.visible[0]
      st.grid.visible = saved.visible[1]
      scene.background = saved.background
      scene.fog = saved.fog
      camera.position.copy(saved.position)
      camera.quaternion.copy(saved.quaternion)
      camera.aspect = saved.aspect
      st.resize()
    }
  }

  useImperativeHandle(ref, () => ({
    capturePortrait,
    captureIcon: () => {
      const st = stateRef.current
      if (!st?.outfit) return null
      const { scene, camera, renderer } = st
      const saved = {
        background: scene.background,
        fog: scene.fog,
        position: camera.position.clone(),
        quaternion: camera.quaternion.clone(),
        aspect: camera.aspect,
        visible: [st.floor, st.grid, st.body?.root, st.head?.root].map((o) => o?.visible),
      }
      const hidden = [st.floor, st.grid, st.body?.root, st.head?.root]
      try {
        hidden.forEach((o) => o && (o.visible = false))
        scene.background = null
        scene.fog = null
        renderer.setClearColor(0x000000, 0)
        renderer.setSize(512, 512, false)

        // Frame the item so it fills the square, seen slightly from the side like stock icons.
        const box = new THREE.Box3().expandByObject(st.outfit.root)
        const size = box.getSize(new THREE.Vector3())
        const center = box.getCenter(new THREE.Vector3())
        const radius = Math.max(size.x, size.y, size.z) * 0.62
        const dist = radius / Math.tan((camera.fov * Math.PI) / 360)
        camera.aspect = 1
        camera.position.set(center.x - dist * 0.3, center.y + radius * 0.15, center.z - dist)
        camera.lookAt(center)
        camera.updateProjectionMatrix()
        renderer.render(scene, camera)
        return renderer.domElement.toDataURL('image/png')
      } finally {
        hidden.forEach((o, i) => o && (o.visible = saved.visible[i] ?? true))
        scene.background = saved.background
        scene.fog = saved.fog
        camera.position.copy(saved.position)
        camera.quaternion.copy(saved.quaternion)
        camera.aspect = saved.aspect
        st.resize()
      }
    },
  }))

  const resetView = () => {
    const st = stateRef.current
    if (!st) return
    st.controls.target.set(0, 0.95, 0)
    st.camera.position.set(0, 1.25, -4.2)
    // in front of what is shown now, all of it in view (the view no longer moves by itself between entries)
    const box = new THREE.Box3()
    for (const l of [st.body, st.head, st.outfit]) if (l) box.expandByObject(l.root)
    if (!box.isEmpty()) {
      const size = box.getSize(new THREE.Vector3())
      const center = box.getCenter(new THREE.Vector3())
      const height = Math.max(size.y, 0.5)
      const half = Math.tan((st.camera.fov * Math.PI) / 360)
      st.controls.target.copy(center)
      if (st.body || st.head) {
        const dist = (Math.max(height, size.x * 0.75, size.z * 0.75) * 0.62) / half
        st.camera.position.set(center.x - dist * 0.25, center.y + height * 0.08, center.z - dist)
      } else {
        const away = (Math.max(size.x, size.y, size.z, 0.3) * 1.2) / half
        st.camera.position.set(center.x + away * 0.85, center.y + away * 0.35, center.z - away * 0.4)
      }
    }
    st.controls.update()
    saveView(st.camera, st.controls)
  }

  const empty = !bodyUrl && !outfitUrl

  return (
    <div className={daylight ? 'viewport daylight' : 'viewport'}>
      <div className="viewport-canvas" ref={mountRef} />
      <div className="viewport-toolbar">
        <span className="viewport-title">Character Preview</span>
        <button
          className={daylight ? 'tool on' : 'tool'}
          onClick={() => setDaylight((v) => !v)}
          title="Material view lit like the game outdoors at midday. Off: neutral studio lighting."
        >
          Daylight
        </button>
        {splatterUrl && (
          <button
            className={showWear ? 'tool on' : 'tool'}
            onClick={() => setShowWear((v) => !v)}
            title="Show the blood and dirt the game layers over clothing when a character is bloodied or dirty"
          >
            Blood &amp; dirt
          </button>
        )}
        <button className={showBody ? 'tool on' : 'tool'} onClick={() => setShowBody((v) => !v)} title="Show or hide the body">
          Body
        </button>
        {hasPrivate && (
          <button
            className={showPrivate ? 'tool on' : 'tool'}
            onClick={() => setShowPrivate((v) => !v)}
            title="Show or hide the body's private parts in this viewer only. It changes nothing in the mod."
          >
            Private parts
          </button>
        )}
        {hasSwing && showPrivate && (
          <button
            className="tool"
            onClick={() => {
              // a push, as a step or a turn of the body would give
              for (const s of stateRef.current?.swingBones ?? [])
                s.vel.add(new THREE.Vector3((Math.random() - 0.5) * 1.6, (Math.random() - 0.5) * 0.6, (Math.random() - 0.5) * 1.6))
            }}
            title="Give the swinging private part a push, to see how the swing settings behave. The game's own physics decides the real movement; this is an approximation."
          >
            Shake
          </button>
        )}
        {(hiddenRegions?.length ?? 0) > 0 && (
          <button
            className={regionMode === 'off' ? 'tool' : 'tool on'}
            onClick={() => setRegionMode((m) => (m === 'hide' ? 'show' : m === 'show' ? 'off' : 'hide'))}
            title={
              'Body parts this item hides in game: ' +
              (hiddenRegionNames ?? []).join(', ') +
              '. Click to switch between hidden (as in game), shown in red, and not hidden.'
            }
          >
            {regionMode === 'hide' ? 'Covered skin: hidden' : regionMode === 'show' ? 'Covered skin: red' : 'Covered skin: shown'}
          </button>
        )}
        {shapeNames.length > 0 && (
          <button
            className={shapeOpen ? 'tool on' : 'tool'}
            onClick={() => setShapeOpen((v) => !v)}
            title="Try this model's shape keys: by hand, with the game's own face poses, or blinking. Changes nothing in the mod."
          >
            Shape keys ({shapeNames.length})
          </button>
        )}
        <button
          className={plain ? 'tool on' : 'tool'}
          onClick={() => setPlain((v) => !v)}
          disabled={!outfitUrl}
          title="Show the outfit in plain colours, without its textures, to judge the shape and the fit"
        >
          Flat colours
        </button>
        <button className={bright ? 'tool on' : 'tool'} onClick={() => setBright((v) => !v)} title="Stronger sun / key light">
          Bright
        </button>
        <button className="tool" onClick={resetView} title="Reset the camera">
          Reset view
        </button>
        {animationPanel && (
          <button
            className={animOpen ? 'tool on' : 'tool'}
            onClick={() => {
              setAnimOpen((v) => !v)
              setShowWear(false)
              setShapeOpen(false)
            }}
            title="Play another of the game's animations, pause it, and correct it for this race"
          >
            Animations
          </button>
        )}
      </div>
      {animationPanel && (
        <div
          ref={animPanelRef}
          className="viewport-panel anim-panel"
          style={{ display: animOpen ? undefined : 'none', width: animSize.w, height: animSize.h ?? undefined }}
        >
          <div className="anim-grip left" title="Drag to make the panel wider" onPointerDown={(e) => dragAnimPanel(e, true, false)} />
          <div className="anim-grip bottom" title="Drag to make the panel taller" onPointerDown={(e) => dragAnimPanel(e, false, true)} />
          <div className="anim-grip corner" title="Drag to resize the panel" onPointerDown={(e) => dragAnimPanel(e, true, true)} />
          <div className="anim-transport">
            <button className="btn" onClick={() => setPlaying((v) => !v)} disabled={empty} title={playing ? 'Pause' : 'Play'}>
              {playing ? '❚❚ Pause' : '▶ Play'}
            </button>
            <input
              type="range"
              min={0}
              max={Math.max(clipLength, 0.01)}
              step={0.01}
              value={Math.min(clipTime, clipLength)}
              disabled={clipLength <= 0.05}
              onChange={(e) => seek(Number(e.target.value))}
              title="Drag to any moment of the animation"
            />
            <span className="muted">
              {clipLength > 0.05 ? `${clipTime.toFixed(1)} / ${clipLength.toFixed(1)} s` : 'a still pose'}
            </span>
          </div>
          {animationPanel}
        </div>
      )}
      {showWear && (
        <div className="viewport-panel">
          <label>
            Blood
            <input type="range" min={0} max={1} step={0.01} value={blood} onChange={(e) => setBlood(Number(e.target.value))} />
          </label>
          <label>
            Dirt
            <input type="range" min={0} max={1} step={0.01} value={dirt} onChange={(e) => setDirt(Number(e.target.value))} />
          </label>
          <small>Uses the game's own splatter texture. The exact blend is an approximation.</small>
        </div>
      )}
      {shapeOpen && shapeNames.length > 0 && (
        <div className="viewport-panel shape-panel">
          {(() => {
            const game = (shapeTest?.drivers ?? []).filter((d) => !d.driver.startsWith('blink'))
            const canBlink = (shapeTest?.drivers ?? []).some((d) => d.driver === 'blink')
            const shown = shapeNames.filter((n) => n.toLowerCase().includes(shapeFilter.trim().toLowerCase()))
            return (
              <>
                <div className="shape-row">
                  <select value={facePose} onChange={(e) => showFacePose(e.target.value)} title="A face pose from the game, shown through this model's shape keys the way the game would drive them">
                    <option value="">Game face pose…</option>
                    {(shapeTest?.expressions ?? []).map((e) => (
                      <option key={e.name} value={e.name}>
                        {e.name}
                      </option>
                    ))}
                  </select>
                  <button className={blinking ? 'tool on' : 'tool'} disabled={!canBlink} onClick={() => setBlinking((v) => !v)} title={canBlink ? 'Blink like the mod will in game' : 'This model has no eyes-closed shape key to blink with'}>
                    Blink
                  </button>
                  <button
                    className="tool"
                    onClick={() => {
                      setShapeValues({})
                      setFacePose('')
                    }}
                  >
                    Reset
                  </button>
                </div>
                <small>
                  {shapeTest
                    ? `${game.length} of the game's 39 face shapes can be made from this model's shape keys` + (canBlink ? ', and it can blink.' : '; it has nothing to blink with.')
                    : 'Reading the game\u2019s face poses…'}
                </small>
                <input type="search" placeholder="Find a shape key" value={shapeFilter} onChange={(e) => setShapeFilter(e.target.value)} />
                <div className="shape-list">
                  {shown.map((n) => (
                    <label key={n} title={n}>
                      <span>{n.startsWith('head_blendshape.') ? 'game: ' + n.slice(16).replace(/_bs$/, '') : n}</span>
                      <input
                        type="range"
                        min={0}
                        max={1}
                        step={0.01}
                        value={Math.min(1, shapeValues[n] ?? 0)}
                        onChange={(e) => setShapeValues((v) => ({ ...v, [n]: Number(e.target.value) }))}
                      />
                    </label>
                  ))}
                </div>
              </>
            )
          })()}
        </div>
      )}
      {(hiddenRegions?.length ?? 0) > 0 && regionMode !== 'off' && regionTriangles === 0 && (
        <div className="viewport-panel">
          <small>
            This item hides body parts in game, but the body in view carries no region marks. Re-convert the race body.
          </small>
        </div>
      )}
      <div className="viewport-transport">
        <button className="tool" onClick={() => setPlaying((v) => !v)} disabled={empty}>
          {playing ? 'Pause' : 'Play'}
        </button>
        <span className="viewport-hint">Drag to orbit · scroll to zoom · right-drag to pan</span>
      </div>
      {(empty || loading || error) && (
        <div className="viewport-overlay">
          {error ? <span className="err">Preview failed: {error}</span> : loading ? 'Loading preview…' : emptyMessage}
        </div>
      )}
    </div>
  )
})
