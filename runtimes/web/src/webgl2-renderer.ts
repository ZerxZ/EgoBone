import { PendulumChainInstance } from "./physics.js";
import type {
  EgoAnimation,
  EgoKeyframe,
  EgoExpressionPreset,
  EgoSkin,
  ParsedEskinPackage,
  StickerOptions,
  EgoBoneNode,
  EgoDocument,
  EgoMeshAttachment,
  EgoSlot,
  ParsedEbonePackage,
} from "./types.js";

const VERTEX_SHADER_SRC = `#version 300 es
precision highp float;
layout(location = 0) in vec2 a_pos;
layout(location = 1) in vec2 a_uv;

uniform vec2 u_viewportSize;
uniform vec2 u_originOffset;
uniform float u_scale;
uniform vec2 u_rotation;

out vec2 v_uv;

void main() {
  vec2 world = (mat2(u_rotation, -u_rotation.y, u_rotation.x) * a_pos + u_originOffset) * u_scale;
  vec2 ndc = vec2(
    (world.x / (u_viewportSize.x * 0.5)),
    (world.y / (u_viewportSize.y * 0.5))
  );
  gl_Position = vec4(ndc, 0.0, 1.0);
  v_uv = a_uv;
}
`;

const FRAGMENT_SHADER_SRC = `#version 300 es
precision highp float;
in vec2 v_uv;
uniform sampler2D u_atlas;
uniform float u_alpha;
uniform vec4 u_multiplyColor;
uniform vec4 u_screenColor;
uniform float u_alphaCutoff;
out vec4 outColor;

void main() {
  // Texture uploaded with UNPACK_PREMULTIPLY_ALPHA_WEBGL = true on alpha-bled atlas
  vec4 tex = texture(u_atlas, v_uv);
  if (tex.a <= u_alphaCutoff) {
    discard;
  }
  vec3 straight = tex.a > 1e-4 ? tex.rgb / tex.a : vec3(0.0);
  vec3 col = straight * u_multiplyColor.rgb;
  col = col + u_screenColor.rgb - col * u_screenColor.rgb;
  float outA = tex.a * u_alpha * u_multiplyColor.a;
  outColor = vec4(col * outA, outA);
}
`;

const WIRE_VERTEX_SHADER_SRC = `#version 300 es
precision highp float;
layout(location = 0) in vec2 a_pos;

uniform vec2 u_viewportSize;
uniform vec2 u_originOffset;
uniform float u_scale;
uniform vec2 u_rotation;

void main() {
  vec2 world = (mat2(u_rotation, -u_rotation.y, u_rotation.x) * a_pos + u_originOffset) * u_scale;
  vec2 ndc = vec2(
    (world.x / (u_viewportSize.x * 0.5)),
    (world.y / (u_viewportSize.y * 0.5))
  );
  gl_Position = vec4(ndc, 0.0, 1.0);
}
`;

const WIRE_FRAGMENT_SHADER_SRC = `#version 300 es
precision highp float;
uniform vec4 u_color;
out vec4 outColor;

void main() {
  outColor = u_color;
}
`;

/** Row-vector 2D affine matrix matching .NET System.Numerics.Matrix3x2 (world = local * parentWorld). */
type Mat3x2 = [number, number, number, number, number, number];

interface MeshGpuHandle {
  skinTexture: WebGLTexture | null;
  slot: EgoSlot;
  mesh: EgoMeshAttachment;
  vao: WebGLVertexArrayObject;
  vbo: WebGLBuffer;
  ebo: WebGLBuffer;
  wireVao: WebGLVertexArrayObject;
  wireEbo: WebGLBuffer;
  vertexBufferData: Float32Array;
  indexCount: number;
  wireIndexCount: number;
  stencilRef: number;
}

interface SurfaceAnchors {
  headCx: number;
  headCy: number;
  headRx: number;
  headRy: number;
  torsoCx: number;
  torsoCy: number;
  torsoRx: number;
  torsoRy: number;
  isContinuousRig: boolean;
}

/**
 * Clean-room zero-dependency WebGL2 renderer combining:
 *  - Premultiplied alpha rendering over RGB-alpha-bled textures (zero dark outline fringes)
 *  - Neutral-relative 2D skeletal FK + Linear Blend Skinning (LBS) matching .NET Matrix3x2
 *  - Tangent-continuous 3D dome surface projection for organic 2.5D head/body yaw & pitch
 *  - Fixed-60Hz interpolated Live2D-style pendulum hair/tail inertia
 *  - Hardware Stencil Buffer masking & crisp gl.LINES wireframe overlay
 */
export class WebGL2EgoRenderer {
  private readonly gl: WebGL2RenderingContext;
  private readonly program: WebGLProgram;
  private readonly uViewportSize: WebGLUniformLocation;
  private readonly uOriginOffset: WebGLUniformLocation;
  private readonly uScale: WebGLUniformLocation;
  private readonly uAtlas: WebGLUniformLocation;
  private readonly uAlpha: WebGLUniformLocation;
  private readonly uAlphaCutoff: WebGLUniformLocation;

  private readonly wireProgram: WebGLProgram;
  private readonly uWireViewport: WebGLUniformLocation;
  private readonly uWireOrigin: WebGLUniformLocation;
  private readonly uWireScale: WebGLUniformLocation;
  private readonly uWireColor: WebGLUniformLocation;

  private texture: WebGLTexture | null = null;
  private doc: EgoDocument | null = null;
  private meshes: MeshGpuHandle[] = [];
  private pendulums: PendulumChainInstance[] = [];
  private bindWorlds: Mat3x2[] = [];
  private invBindWorlds: Mat3x2[] = [];
  private boneIndexById = new Map<string, number>();
  private anchors: SurfaceAnchors = {
    headCx: 0,
    headCy: 1400,
    headRx: 220,
    headRy: 260,
    torsoCx: 0,
    torsoCy: 950,
    torsoRx: 320,
    torsoRy: 420,
    isContinuousRig: false,
  };

  private parameters = new Map<string, number>();
  private elapsedSeconds = 0;
  private nextBlinkAt = 2.8;
  private blinkTimer = -1;
  private windStrength = 25;
  private userZoom = 1.0;
  private showWireframe = false;

  private panX = 0;
  private panY = 0;
  private rotation = 0;
  private solo: string | null = null;
  private hidden = new Set<string>();
  private skin: EgoSkin | null = null;
  private mounted: ParsedEskinPackage | null = null;
  private skinTexture: WebGLTexture | null = null;
  private expression: EgoExpressionPreset | null = null;
  private weights = new Map<EgoExpressionPreset, number>();
  private animation: EgoAnimation | null = null;
  private time = 0;
  private speed = 1;
  private loop = true;
  private fade = 1;
  private previous = new Map<string, number>();
  private pose = new Map<string, number>();
  private bust = false;
  private capturing = false;
  private readonly multiply: WebGLUniformLocation;
  private readonly screen: WebGLUniformLocation;
  private readonly rotationUniform: WebGLUniformLocation;
  private readonly wireRotation: WebGLUniformLocation;

  setPan(x: number, y: number) {
    this.panX = x;
    this.panY = y;
  }
  setCanvasRotation(deg: number) {
    this.rotation = deg;
  }
  setSoloSlot(id: string | null) {
    this.solo = id;
  }
  setSlotVisibility(id: string, visible: boolean) {
    if (visible) this.hidden.delete(id);
    else this.hidden.add(id);
  }

  getActiveState() {
    return {
      zoom: this.userZoom,
      panX: this.panX,
      panY: this.panY,
      rotation: this.rotation,
      angleX: this.parameters.get("ParamAngleX") ?? 0,
      angleY: this.parameters.get("ParamAngleY") ?? 0,
      expressionId: this.expression?.id ?? null,
      animationName: this.animation?.name ?? null,
      skinId: this.skin?.id ?? null,
      loop: this.loop,
      speed: this.speed,
      time: this.time,
      wind: this.windStrength,
      wireframe: this.showWireframe,
      solo: this.solo,
      hidden: [...this.hidden],
      parameters: Object.fromEntries(this.parameters),
      overlayBadge: this.expression?.overlayBadge ?? null,
    };
  }

  restoreState(s: ReturnType<WebGL2EgoRenderer["getActiveState"]>) {
    this.setZoom(s.zoom);
    this.setPan(s.panX, s.panY);
    this.setCanvasRotation(s.rotation);
    this.setWindStrength(s.wind);
    this.setShowWireframe(s.wireframe);
    this.hidden = new Set(s.hidden);
    this.solo = this.doc?.slots.some((slot) => slot.id === s.solo) ? s.solo : null;
    for (const [id, value] of Object.entries(s.parameters)) this.setParameter(id, value);
    this.setParameter("ParamAngleX", s.angleX);
    this.setParameter("ParamAngleY", s.angleY);
    this.setSkin(s.skinId);
    this.setExpression(s.expressionId, true);
    this.playAnimation(s.animationName, s.loop, true);
    this.time = s.time;
    this.speed = s.speed;
    this.advance(0);
  }

  setExpression(id: string | null, instant = false) {
    this.expression = this.doc?.expressions?.find((e) => e.id === id) ?? null;
    if (instant) this.weights.clear();
    if (this.expression && !this.weights.has(this.expression)) this.weights.set(this.expression, instant ? 1 : 0);
  }

  playAnimation(name: string | null, loop?: boolean, instant = false) {
    this.previous = this.pose;
    this.animation = this.doc?.animations?.find((a) => a.name === name) ?? null;
    this.loop = loop ?? this.animation?.loop ?? true;
    this.time = 0;
    this.fade = instant ? 1 : 0;
    this.advance(0);
  }

  stopAnimation(instant = false) {
    this.playAnimation(null, undefined, instant);
  }
  setAnimationSpeed(speed: number) {
    this.speed = Math.max(0, speed);
  }
  setAnimationLoop(loop: boolean) {
    this.loop = loop;
  }

  private advance(dt: number) {
    for (const [expr, w] of this.weights) {
      const target = expr === this.expression ? 1 : 0;
      const weight = target + (w - target) * Math.exp(-22 * dt);
      if (!target && weight < 0.0001) this.weights.delete(expr);
      else this.weights.set(expr, weight);
    }
    if (!this.animation && this.fade === 1 && !this.pose.size) return;
    this.time += dt * this.speed;
    this.fade = Math.min(1, this.fade + dt / 0.18);
    const next = new Map<string, number>();
    if (this.animation) {
      const { durationSeconds: duration, timelines } = this.animation;
      const t = this.loop && duration > 0 ? this.time % duration : Math.min(this.time, duration);
      for (const track of timelines) {
        if (!track.keyframes.length) continue;
        const [x, y] = sample(track.keyframes, t);
        const key = track.targetType + ":" + track.targetId;
        next.set(key, x);
        if (track.targetType === "Translate" || track.targetType === "Scale") next.set("Y" + key, y);
      }
    }
    if (this.fade < 1) {
      for (const key of new Set([...this.previous.keys(), ...next.keys()])) {
        const neutral = key.startsWith("Parameter:") ? this.base(key.slice(10)) : /^Y?Scale:/.test(key) ? 1 : 0;
        const a = this.previous.get(key) ?? neutral;
        next.set(key, a + ((next.get(key) ?? neutral) - a) * this.fade);
      }
    } else this.previous.clear();
    this.pose = next;
  }

  private base(id: string, fallback = /^ParamEye[LR]Open$/.test(id) ? 1 : 0) {
    return this.parameters.get(id) ?? fallback;
  }

  setSkin(id: string | null) {
    this.skin =
      this.mounted?.skin.id === id ? this.mounted.skin : (this.doc?.skins?.find((s) => s.id === id) ?? null);
  }

  async mountSkinPackage(pkg: ParsedEskinPackage) {
    const doc = this.doc;
    if (!doc || !pkg.checksumValid) throw new Error("Missing rig or invalid skin checksum");
    const bitmap = pkg.atlasBytes.length ? await decodeAtlas(pkg) : null;
    try {
      if (doc !== this.doc) throw new Error("Rig changed during skin import");
      if (!bitmap && pkg.meshes.length) throw new Error("Missing skin atlas");
      const texture = bitmap ? this.uploadAtlasTexture(bitmap) : null;
      const staged: MeshGpuHandle[] = [];
      try {
        this.buildGpuMeshes({ ...doc, meshes: pkg.meshes }, staged, texture);
        if (this.gl.getError() !== this.gl.NO_ERROR) throw new Error("Skin upload failed");
      } catch (error) {
        this.freeMeshes(staged);
        this.gl.deleteTexture(texture);
        throw error;
      }
      this.freeMeshes(this.meshes.filter((m) => m.skinTexture));
      this.meshes = this.meshes
        .filter((m) => !m.skinTexture)
        .concat(staged)
        .sort((a, b) => a.slot.zOrder - b.slot.zOrder);
      this.gl.deleteTexture(this.skinTexture);
      this.skinTexture = texture;
      this.mounted = pkg;
      this.skin = pkg.skin;
    } finally {
      bitmap?.close();
    }
  }

  private visibleMeshes() {
    const selected = new Map<string, MeshGpuHandle>();
    for (const m of this.meshes) {
      const id = m.slot.id;
      if (this.hidden.has(id) || (this.solo && this.solo !== id)) continue;
      const override = this.skin?.slotAttachments[id];
      if (override === '' && !this.solo) continue;
      if (m.skinTexture && (this.skin !== this.mounted?.skin || !override)) continue;
      const current = selected.get(id);
      if (
        !current ||
        m.mesh.name === (override ?? m.slot.attachmentName) ||
        (current.mesh.name !== override && m.mesh.name === m.slot.attachmentName)
      )
        selected.set(id, m);
    }
    return selected.values();
  }

  private bindColor(handle: MeshGpuHandle) {
    const { slot } = handle;
    const id = slot.id;
    const mul = [1, 1, 1, 1],
      screen = [0, 0, 0, 0];
    const hex = slot.colorHex;
    const baseOpacity = hex && hex.length === 8 ? parseInt(hex.slice(6, 8), 16) / 255 : 1;
    let opacity = Number.isFinite(baseOpacity) ? baseOpacity : 1;
    for (const [expr, weight] of this.weights) {
      opacity += ((expr.slotOpacityOverrides?.[id] ?? baseOpacity) - baseOpacity) * weight;
      for (let i = 0; i < 4; i++) {
        mul[i] += ((expr.slotMultiplyColors?.[id]?.[i] ?? 1) - 1) * weight;
        screen[i] += (expr.slotScreenColors?.[id]?.[i] ?? 0) * weight;
      }
    }
    for (let i = 0; i < 4; i++) {
      mul[i] *= (slot.multiplyColor?.[i] ?? 1) * (this.skin?.slotMultiplyColors?.[id]?.[i] ?? 1);
      screen[i] =
        1 -
        (1 - screen[i]) * (1 - (slot.screenColor?.[i] ?? 0)) * (1 - (this.skin?.slotScreenColors?.[id]?.[i] ?? 0));
    }
    const blush = Math.min(1, Math.max(0, this.getParameter("ParamCheek")));
    const hasBlushLayer = !!this.doc?.slots.some((s) => /blush/i.test(s.id));
    if (/blush/i.test(id)) {
      opacity = Math.max(opacity, blush);
    } else if (/face|cheek/i.test(id)) {
      const strength = hasBlushLayer ? 0.18 : 0.42;
      mul[1] *= 1 - blush * 0.14 * strength;
      mul[2] *= 1 - blush * 0.08 * strength;
      screen[0] += (1 - screen[0]) * blush * 0.18 * strength;
    }
    this.gl.uniform4fv(this.multiply, mul);
    this.gl.uniform4fv(this.screen, screen);
    this.gl.uniform1i(this.uAtlas, handle.skinTexture ? 1 : 0);
    return Math.max(0, Math.min(1, opacity));
  }

  captureStickerDataUrl(options: StickerOptions = {}): string {
    if (!this.doc || !this.texture) throw new Error("Load a character first");
    const size = options.size ?? 512;
    if (!Number.isInteger(size) || size < 1 || size > 4096) throw new RangeError("Invalid sticker size");
    const canvas = this.gl.canvas as HTMLCanvasElement;
    const { width, height } = canvas;
    const out = document.createElement("canvas");
    out.width = out.height = size;
    const ctx = out.getContext("2d")!;
    try {
      this.capturing = true;
      this.bust = options.bustCrop ?? true;
      canvas.width = canvas.height = size;
      this.renderFrame(0);
      if (options.whiteOutline) {
        const radius = Math.max(1, Math.round(size / 65));
        for (let r = radius; r > 0; r -= 2) {
          for (let i = 0; i < 8 * r; i++) {
            const a = (i * Math.PI) / (4 * r);
            ctx.drawImage(canvas, Math.round(Math.cos(a) * r), Math.round(Math.sin(a) * r));
          }
        }
        ctx.globalCompositeOperation = "source-in";
        ctx.fillStyle = "white";
        ctx.fillRect(0, 0, size, size);
        ctx.globalCompositeOperation = "source-over";
      }
      ctx.drawImage(canvas, 0, 0);
      drawBadge(ctx, options.badge === undefined ? this.expression?.overlayBadge : options.badge);
      if (options.backgroundHex) {
        ctx.globalCompositeOperation = "destination-over";
        ctx.fillStyle = options.backgroundHex;
        ctx.fillRect(0, 0, size, size);
      }
      return out.toDataURL("image/png");
    } finally {
      canvas.width = width;
      canvas.height = height;
      this.bust = this.capturing = false;
      this.renderFrame(0);
    }
  }

  constructor(canvas: HTMLCanvasElement) {
    const gl = canvas.getContext("webgl2", {
      alpha: true,
      antialias: true,
      premultipliedAlpha: true,
      preserveDrawingBuffer: true,
      stencil: true,
    });
    if (!gl) {
      throw new Error("WebGL2 with stencil buffer support is required by EgoBone web runtime.");
    }
    this.gl = gl;
    this.program = createShaderProgram(gl, VERTEX_SHADER_SRC, FRAGMENT_SHADER_SRC);
    this.uViewportSize = gl.getUniformLocation(this.program, "u_viewportSize")!;
    this.uOriginOffset = gl.getUniformLocation(this.program, "u_originOffset")!;
    this.uScale = gl.getUniformLocation(this.program, "u_scale")!;
    this.uAtlas = gl.getUniformLocation(this.program, "u_atlas")!;
    this.uAlpha = gl.getUniformLocation(this.program, "u_alpha")!;
    this.uAlphaCutoff = gl.getUniformLocation(this.program, "u_alphaCutoff")!;

    this.wireProgram = createShaderProgram(gl, WIRE_VERTEX_SHADER_SRC, WIRE_FRAGMENT_SHADER_SRC);
    this.uWireViewport = gl.getUniformLocation(this.wireProgram, "u_viewportSize")!;
    this.uWireOrigin = gl.getUniformLocation(this.wireProgram, "u_originOffset")!;
    this.uWireScale = gl.getUniformLocation(this.wireProgram, "u_scale")!;
    this.multiply = gl.getUniformLocation(this.program, "u_multiplyColor")!;
    this.screen = gl.getUniformLocation(this.program, "u_screenColor")!;
    this.rotationUniform = gl.getUniformLocation(this.program, "u_rotation")!;
    this.wireRotation = gl.getUniformLocation(this.wireProgram, "u_rotation")!;
    this.uWireColor = gl.getUniformLocation(this.wireProgram, "u_color")!;
  }

  async load(pkg: ParsedEbonePackage): Promise<void> {
    if (!pkg.checksumValid) throw new Error("EGOB checksum mismatch");
    const bitmap = pkg.atlasBytes.length ? await decodeAtlas(pkg) : null;
    this.disposeResources();
    this.setPan(0, 0);
    this.rotation = 0;
    this.userZoom = this.speed = 1;
    this.solo = null;
    this.hidden.clear();
    this.windStrength = 25;
    this.showWireframe = false;
    this.elapsedSeconds = 0;
    this.nextBlinkAt = 2.8;
    this.blinkTimer = -1;
    this.setExpression(null, true);
    this.stopAnimation(true);
    this.doc = pkg.document;

    this.parameters.clear();
    for (const p of this.doc.parameters) {
      this.parameters.set(p.id, p.defaultValue);
    }
    this.parameters.set("ParamBreath", 1.0);

    if (bitmap) {
      this.texture = this.uploadAtlasTexture(bitmap);
      bitmap.close();
    }

    this.initBindSkeleton(this.doc);
    this.initSurfaceAnchors(this.doc);
    this.buildGpuMeshes(this.doc);
    this.initPendulums(this.doc);
  }

  setParameter(id: string, value: number): void {
    this.parameters.set(id, value);
  }

  getParameter(id: string, fallback = 0): number {
    const base = this.pose.get("Parameter:" + id) ?? this.base(id, fallback);
    let value = base;
    for (const [expr, w] of this.weights) value += ((expr.parameterOverrides[id] ?? base) - base) * w;
    return value;
  }

  getDocument(): EgoDocument | null {
    return this.doc;
  }

  setWindStrength(wind: number): void {
    this.windStrength = wind;
  }

  setZoom(zoom: number): void {
    this.userZoom = Math.max(0.4, Math.min(2.5, zoom));
  }

  setShowWireframe(enabled: boolean): void {
    this.showWireframe = enabled;
  }

  renderFrame(deltaSeconds: number): void {
    const gl = this.gl;
    if (!this.doc || !this.texture) {
      return;
    }

    this.advance(deltaSeconds);
    this.elapsedSeconds += deltaSeconds;

    // Natural randomized auto-blink timer (2.2s - 5.0s cycle) for multi-part Live2D eye crossfading
    if (this.blinkTimer < 0 && this.elapsedSeconds >= this.nextBlinkAt) {
      this.blinkTimer = 0;
    }
    let autoEyeOpen = 1.0;
    if (this.blinkTimer >= 0) {
      this.blinkTimer += deltaSeconds;
      const blinkDuration = 0.16;
      const bt = this.blinkTimer / blinkDuration;
      if (bt >= 1) {
        this.blinkTimer = -1;
        this.nextBlinkAt = this.elapsedSeconds + 2.2 + (Math.sin(this.elapsedSeconds * 13.7) * 0.5 + 0.5) * 2.8;
      } else {
        autoEyeOpen = 0.5 + 0.5 * Math.cos(bt * Math.PI * 2);
      }
    }
    if (this.capturing) autoEyeOpen = 1;
    const eyeLOpen = Math.min(this.getParameter("ParamEyeLOpen", 1.0), autoEyeOpen);
    const eyeROpen = Math.min(this.getParameter("ParamEyeROpen", 1.0), autoEyeOpen);
    const eyeBallX = Math.max(-1, Math.min(1, this.getParameter("ParamEyeBallX", 0)));
    const eyeBallY = Math.max(-1, Math.min(1, this.getParameter("ParamEyeBallY", 0)));

    const breathAmp = this.getParameter("ParamBreath", 1.0);
    const breathWave = Math.sin(this.elapsedSeconds * 1.95);
    const angleX = Math.max(-30, Math.min(30, this.getParameter("ParamAngleX", 0)));
    const angleY = Math.max(-30, Math.min(30, this.getParameter("ParamAngleY", 0)));
    const angleZ = this.getParameter("ParamAngleZ", 0) - angleX * 0.14;

    const windX =
      Math.sin(this.elapsedSeconds * 1.35) * this.windStrength * 1.2 +
      Math.sin(this.elapsedSeconds * 2.9) * this.windStrength * 0.35;
    const pendulumOutputs: number[][] = [];
    for (const p of this.pendulums) {
      pendulumOutputs.push(
        p.step(deltaSeconds, angleX * 0.9, angleY * 0.5 + breathWave * 2.0 * breathAmp, angleZ * 0.8, windX, 0),
      );
    }

    const hairSwing1 = pendulumOutputs[0]?.[1] ?? 0;
    const hairSwing2 = pendulumOutputs[0]?.[2] ?? hairSwing1;
    const bangsSwing = pendulumOutputs[1]?.[1] ?? hairSwing1 * 0.5;

    // 1. Compute neutral-relative skeletal skinning matrices (identity at rest!)
    const skinMatrices = this.computeSkinMatrices(
      angleX,
      angleY,
      angleZ,
      breathWave * breathAmp,
      hairSwing1,
      bangsSwing,
    );

    // 2. Setup premultiplied-alpha WebGL2 viewport
    gl.viewport(0, 0, gl.canvas.width, gl.canvas.height);
    gl.clearColor(0, 0, 0, 0);
    gl.stencilMask(0xff);
    gl.clearStencil(0);
    gl.clear(gl.COLOR_BUFFER_BIT | gl.STENCIL_BUFFER_BIT);

    gl.enable(gl.BLEND);
    gl.blendFunc(gl.ONE, gl.ONE_MINUS_SRC_ALPHA);
    gl.useProgram(this.program);

    const fitScale = this.bust
      ? gl.canvas.width / Math.max(1, this.anchors.headRx * 4.75, this.anchors.headRy * 5.15)
      : Math.min(
          (gl.canvas.width * 0.92) / Math.max(1, this.doc.canvas.width),
          (gl.canvas.height * 0.92) / Math.max(1, this.doc.canvas.height),
        ) * (this.capturing ? 1 : this.userZoom);

    const r = this.capturing ? 0 : (this.rotation * Math.PI) / 180;
    const c = Math.cos(r),
      s = Math.sin(r);
    const x = this.doc.rootOriginImagePx.x - this.doc.canvas.width * 0.5;
    const y = this.doc.canvas.height * 0.5 - this.doc.rootOriginImagePx.y;
    const originOffsetX = this.bust
      ? -this.anchors.headCx
      : c * x - s * y + (this.capturing ? 0 : this.panX / fitScale);
    const originOffsetY = this.bust
      ? -this.anchors.headCy - this.anchors.headRy * 0.22
      : s * x + c * y - (this.capturing ? 0 : this.panY / fitScale);
    gl.uniform2f(this.rotationUniform, c, s);
    gl.activeTexture(gl.TEXTURE1);
    gl.bindTexture(gl.TEXTURE_2D, this.skinTexture);
    gl.uniform2f(this.uViewportSize, gl.canvas.width, gl.canvas.height);
    gl.uniform2f(this.uOriginOffset, originOffsetX, originOffsetY);
    gl.uniform1f(this.uScale, fitScale);
    gl.activeTexture(gl.TEXTURE0);
    gl.bindTexture(gl.TEXTURE_2D, this.texture);
    gl.uniform1i(this.uAtlas, 0);

    // 3D dome rotation parameters (anatomically balanced front-art Live2D range)
    const headYawRad = (angleX * 0.52 * Math.PI) / 180;
    const headPitchRad = (angleY * 0.42 * Math.PI) / 180;
    const torsoYawRad = (angleX * 0.16 * Math.PI) / 180;
    const torsoPitchRad = (angleY * 0.1 * Math.PI) / 180;

    const { headCx, headCy, headRx, headRy, torsoCx, torsoCy, torsoRx, torsoRy, isContinuousRig } = this.anchors;
    const headDepthScale = headRx * 0.62;
    const headCamDist = headRx * 9.5;
    const torsoDepthScale = torsoRx * 0.28;
    const torsoCamDist = torsoRx * 10.5;
    const chinY = headCy - headRy * 0.92;

    const translucentOverBangs: Array<{ handle: MeshGpuHandle; alpha: number }> = [];

    const drawn: MeshGpuHandle[] = [];
    for (const handle of this.visibleMeshes()) {
      const verts = handle.mesh.vertices;
      const data = handle.vertexBufferData;
      const slotLower = handle.slot.id.toLowerCase();

      // Eye open/closed crossfade + iris gaze tracking (zero diagonal tiltShearY!)
      const isLeftEyePart = slotLower.includes("eye_l");
      const isRightEyePart = slotLower.includes("eye_r");
      const eyeOpenVal = isLeftEyePart ? eyeLOpen : isRightEyePart ? eyeROpen : 1.0;
      const isClosedEye = slotLower.includes("closed");
      const isOpenEyePart = (isLeftEyePart || isRightEyePart) && !isClosedEye;
      const isIrisOrHighlight = slotLower.includes("iris") || slotLower.includes("highlight");
      const isBackHair = slotLower.includes("back_hair") || slotLower.includes("hair_back");
      const isSideHair = slotLower.includes("hair_side");
      const isBangs =
        slotLower.includes("bang") || slotLower.includes("hair_front") || slotLower.includes("ahoge");
      const isHeadwear =
        slotLower.includes("headwear") || slotLower.includes("cat_ear") || slotLower.includes("hat");
      const isHeadFeature =
        slotLower.includes("face") ||
        slotLower.includes("head") ||
        isLeftEyePart ||
        isRightEyePart ||
        slotLower.includes("brow") ||
        slotLower.includes("mouth") ||
        slotLower.includes("nose") ||
        slotLower.includes("blush") ||
        slotLower.includes("eye_fx") ||
        slotLower.includes("emote_fx") ||
        slotLower.includes("sticker_prop") ||
        isBangs ||
        isHeadwear;
      const isArmOrBody = slotLower.includes("body") || slotLower.includes("arm") || slotLower.includes("leg");

      let slotOpacity = 1.0;
      if (isClosedEye) {
        slotOpacity = eyeOpenVal < 0.32 ? Math.min(1, (0.32 - eyeOpenVal) / 0.22) : 0;
      } else if (isOpenEyePart && eyeOpenVal < 0.16) {
        slotOpacity = Math.max(0, eyeOpenVal / 0.16);
      }
      const opacity = this.bindColor(handle);
      slotOpacity = this.solo ? 1 : slotOpacity * opacity;
      if (slotOpacity <= 0.005) {
        continue;
      }

      drawn.push(handle);
      const mouth = slotLower.includes("mouth") ? this.getParameter("ParamMouthOpenY") : 0;
      const droop = isHeadwear ? this.getParameter("ParamEarDroop") * 0.18 : 0;
      const gazeOffsetX = isIrisOrHighlight ? eyeBallX * (headRx * 0.055) : 0;
      const gazeOffsetY = isIrisOrHighlight ? eyeBallY * (headRy * 0.042) : 0;

      // Compute layer vertical bounds for blink squash and root-to-tip hair sway
      let minLayerY = Infinity;
      let maxLayerY = -Infinity;
      for (let i = 0; i < verts.length; i++) {
        const vy = verts[i].position.y;
        if (vy < minLayerY) minLayerY = vy;
        if (vy > maxLayerY) maxLayerY = vy;
      }
      const layerHeight = Math.max(1, maxLayerY - minLayerY);
      const eyeCenterY = minLayerY + layerHeight * 0.44;

      // Shared 3D head surface relief (additive zBias on ONE unified skull surface —
      // ALL parts of an eye share the EXACT SAME zBias so sclera/iris/lashes NEVER drift apart!)
      let headReliefZ = 0;
      if (isLeftEyePart || isRightEyePart || slotLower.includes("brow")) {
        headReliefZ = headRx * 0.03;
      } else if (slotLower.includes("mouth") || slotLower.includes("nose")) {
        headReliefZ = headRx * 0.07;
      } else if (isBangs) {
        headReliefZ = headRx * 0.1;
      } else if (isHeadwear) {
        headReliefZ = headRx * 0.08;
      } else if (isSideHair) {
        headReliefZ = headRx * 0.05;
      }

      if (slotLower.includes("brow")) {
        translucentOverBangs.push({ handle, alpha: 0.68 * slotOpacity });
      } else if (slotLower.includes("lashes_upper") || slotLower.includes("lash")) {
        translucentOverBangs.push({ handle, alpha: 0.28 * slotOpacity });
      }

      for (let i = 0; i < verts.length; i++) {
        const v = verts[i];
        // localTipT = 0 at top root of layer, 1 at bottom tip of layer (+Y is UP)
        const localTipT = Math.max(0, Math.min(1, (maxLayerY - v.position.y) / layerHeight));
        let px = v.position.x + gazeOffsetX;
        let py = v.position.y + gazeOffsetY;

        if (mouth) py += (py - maxLayerY) * mouth * 0.85;
        if (droop) {
          const side = Math.sign(px - headCx);
          px += side * (py - minLayerY) * droop;
          py -= Math.abs(px - headCx) * droop;
        }
        if (!this.solo && isOpenEyePart && eyeOpenVal < 0.995) {
          py = eyeCenterY + (py - eyeCenterY) * Math.max(0.08, eyeOpenVal);
        }

        if (!v.bottomEdgePinned) {
          // A. True Linear Blend Skinning from animated FK skeleton (neutral-relative)
          if (v.weights && v.weights.length > 0 && skinMatrices.length > 0) {
            let sx = 0;
            let sy = 0;
            let wSum = 0;
            for (let k = 0; k < v.weights.length; k++) {
              const bw = v.weights[k];
              const m = skinMatrices[bw.boneIndex];
              if (!m || bw.weight <= 0) continue;
              sx += (px * m[0] + py * m[2] + m[4]) * bw.weight;
              sy += (px * m[1] + py * m[3] + m[5]) * bw.weight;
              wSum += bw.weight;
            }
            if (wSum > 1e-5) {
              px = sx / wSum;
              py = sy / wSum;
            }
          }

          // B. Unified Single-Pass 3D Head / Torso Projection (ZERO double-stacking!)
          if (Math.abs(angleX) > 0.01 || Math.abs(angleY) > 0.01) {
            if (isContinuousRig) {
              // Continuous single-mesh fallback mode
              const hnx = (px - headCx) / Math.max(1, headRx * 1.45);
              const hny = (py - headCy) / Math.max(1, headRy * 1.35);
              const headInfluence = Math.exp(-(hnx * hnx + hny * hny) * 0.95);
              if (headInfluence > 0.005) {
                const projected = projectDome3D(
                  px,
                  py,
                  headCx,
                  headCy,
                  headRx,
                  headRy,
                  headDepthScale,
                  0,
                  headCamDist,
                  headYawRad,
                  headPitchRad,
                );
                px += (projected.x - px) * headInfluence;
                py += (projected.y - py) * headInfluence;
              }
              const tnx = (px - torsoCx) / Math.max(1, torsoRx * 1.65);
              const tny = (py - torsoCy) / Math.max(1, torsoRy * 1.55);
              const groundLock = Math.max(0, Math.min(1, (py - 180) / 360));
              const torsoInfluence =
                Math.exp(-(tnx * tnx + tny * tny) * 0.85) * (1 - headInfluence * 0.85) * groundLock;
              if (torsoInfluence > 0.005) {
                const projected = projectDome3D(
                  px,
                  py,
                  torsoCx,
                  torsoCy,
                  torsoRx,
                  torsoRy,
                  torsoDepthScale,
                  0,
                  torsoCamDist,
                  torsoYawRad,
                  torsoPitchRad,
                );
                px += (projected.x - px) * torsoInfluence;
                py += (projected.y - py) * torsoInfluence;
              }
            } else if (isHeadFeature) {
              // ALL head parts share ONE unified 3D head surface with 100% cohesive influence
              const projected = projectDome3D(
                px,
                py,
                headCx,
                headCy,
                headRx,
                headRy,
                headDepthScale,
                headReliefZ,
                headCamDist,
                headYawRad,
                headPitchRad,
              );
              px = projected.x;
              py = projected.y;
            } else if (isSideHair) {
              // Side hair roots stay 100% welded to the skull; below chin smoothly relax into gentle drape
              const belowChin = Math.max(0, Math.min(1, (chinY - v.position.y) / Math.max(1, headRy * 1.8)));
              const headFollow = 1 - belowChin * 0.72;
              const projected = projectDome3D(
                px,
                py,
                headCx,
                headCy,
                headRx,
                headRy,
                headDepthScale,
                headReliefZ,
                headCamDist,
                headYawRad,
                headPitchRad,
              );
              px += (projected.x - px) * headFollow;
              py += (projected.y - py) * headFollow;
            } else if (isBackHair) {
              // Back hair sits behind the head pivot: subtle opposite parallax at nape/shoulders, fading to 0 at tail
              const napeBand = Math.max(
                0,
                Math.min(
                  1,
                  (v.position.y - (torsoCy - torsoRy * 0.6)) / Math.max(1, headCy - (torsoCy - torsoRy * 0.6)),
                ),
              );
              px -= Math.sin(headYawRad) * (headRx * 0.24) * napeBand;
              py -= Math.sin(headPitchRad) * (headRy * 0.14) * napeBand;
            } else if (isArmOrBody) {
              // Subtle torso 3D turn above knees, keeping shoes/ankles grounded and shoulder seams smooth
              const groundLock = Math.max(0, Math.min(1, (v.position.y - 220) / 420));
              const tnx = (px - torsoCx) / Math.max(1, torsoRx * 2.0);
              const tny = (py - torsoCy) / Math.max(1, torsoRy * 1.8);
              const torsoInfluence = Math.exp(-(tnx * tnx + tny * tny) * 0.65) * groundLock * 0.75;
              if (torsoInfluence > 0.005) {
                const projected = projectDome3D(
                  px,
                  py,
                  torsoCx,
                  torsoCy,
                  torsoRx,
                  torsoRy,
                  torsoDepthScale,
                  0,
                  torsoCamDist,
                  torsoYawRad,
                  torsoPitchRad,
                );
                px += (projected.x - px) * torsoInfluence;
                py += (projected.y - py) * torsoInfluence;
              }
            }
          }

          // C. Tip-only 60Hz pendulum sway strictly on hair & tail (NEVER warps body/arms!)
          if (isContinuousRig) {
            const distFromCenterX = Math.abs(px - torsoCx) / Math.max(1, torsoRx);
            const midBandY = Math.exp(-Math.pow((py - torsoCy) / Math.max(1, torsoRy * 1.35), 2));
            const outerHairWeight = Math.max(0, Math.min(1, (distFromCenterX - 0.52) * 1.25)) * midBandY;
            if (outerHairWeight > 0.01) {
              px += hairSwing2 * 0.65 * outerHairWeight;
              py -= Math.abs(hairSwing2) * 0.12 * outerHairWeight;
            }
          } else if (isBangs) {
            // Only bottom tips of bangs gently flutter (roots remain 100% locked to forehead)
            const tipSway = localTipT * localTipT;
            px += bangsSwing * 0.22 * tipSway;
          } else if (isSideHair) {
            const tipSway = localTipT * localTipT;
            px += hairSwing1 * 0.35 * tipSway;
            py -= Math.abs(hairSwing1) * 0.05 * tipSway;
          } else if (isBackHair) {
            const tipSway = Math.max(0, localTipT - 0.15) / 0.85;
            px += hairSwing2 * 0.55 * tipSway * tipSway;
            py -= Math.abs(hairSwing2) * 0.08 * tipSway;
          }
        }

        const base = i * 4;
        data[base] = px;
        data[base + 1] = py;
        data[base + 2] = v.uv.x;
        data[base + 3] = v.uv.y;
      }

      gl.bindVertexArray(handle.vao);
      gl.bindBuffer(gl.ARRAY_BUFFER, handle.vbo);
      gl.bufferSubData(gl.ARRAY_BUFFER, 0, data);

      const isBrowThroughBangs = handle.slot.folderGroup === "Brows" && handle.slot.stencilMode === "ClipInside";

      if (handle.slot.stencilMode === "WriteMask") {
        gl.enable(gl.STENCIL_TEST);
        gl.stencilMask(0xff);
        gl.stencilFunc(gl.ALWAYS, handle.stencilRef, 0xff);
        gl.stencilOp(gl.KEEP, gl.KEEP, gl.REPLACE);
        gl.uniform1f(this.uAlpha, slotOpacity);
        gl.uniform1f(this.uAlphaCutoff, 0.08);
        gl.drawElements(gl.TRIANGLES, handle.indexCount, gl.UNSIGNED_INT, 0);
        gl.disable(gl.STENCIL_TEST);
      } else if (!this.solo && handle.slot.stencilMode === "ClipInside") {
        gl.enable(gl.STENCIL_TEST);
        gl.stencilMask(0x00);
        gl.stencilFunc(gl.EQUAL, handle.stencilRef, 0xff);
        gl.stencilOp(gl.KEEP, gl.KEEP, gl.KEEP);
        gl.uniform1f(this.uAlpha, (isBrowThroughBangs ? 0.68 : 1.0) * slotOpacity);
        gl.uniform1f(this.uAlphaCutoff, 0.005);
        gl.drawElements(gl.TRIANGLES, handle.indexCount, gl.UNSIGNED_INT, 0);
        gl.disable(gl.STENCIL_TEST);
      } else if (!this.solo && handle.slot.stencilMode === "ClipOutside") {
        gl.enable(gl.STENCIL_TEST);
        gl.stencilMask(0x00);
        gl.stencilFunc(gl.NOTEQUAL, handle.stencilRef, 0xff);
        gl.stencilOp(gl.KEEP, gl.KEEP, gl.KEEP);
        gl.uniform1f(this.uAlpha, slotOpacity);
        gl.uniform1f(this.uAlphaCutoff, 0.005);
        gl.drawElements(gl.TRIANGLES, handle.indexCount, gl.UNSIGNED_INT, 0);
        gl.disable(gl.STENCIL_TEST);
      } else {
        gl.disable(gl.STENCIL_TEST);
        gl.uniform1f(this.uAlpha, slotOpacity);
        gl.uniform1f(this.uAlphaCutoff, 0.005);
        gl.drawElements(gl.TRIANGLES, handle.indexCount, gl.UNSIGNED_INT, 0);
      }
    }

    // 2b. Authentic Anime Second Pass: translucent brows (68%) & upper lashes (28%) rendered over bangs
    if (translucentOverBangs.length > 0 && !isContinuousRig) {
      gl.disable(gl.STENCIL_TEST);
      for (const item of translucentOverBangs) {
        if (item.alpha <= 0.01) continue;
        this.bindColor(item.handle);
        gl.bindVertexArray(item.handle.vao);
        gl.uniform1f(this.uAlpha, item.alpha);
        gl.uniform1f(this.uAlphaCutoff, 0.005);
        gl.drawElements(gl.TRIANGLES, item.handle.indexCount, gl.UNSIGNED_INT, 0);
      }
    }

    // 3. Optional crisp triangle wireframe overlay drawn cleanly on top of character
    if (this.showWireframe && !this.capturing) {
      gl.disable(gl.STENCIL_TEST);
      gl.useProgram(this.wireProgram);
      gl.uniform2f(this.wireRotation, c, s);
      gl.uniform2f(this.uWireViewport, gl.canvas.width, gl.canvas.height);
      gl.uniform2f(this.uWireOrigin, originOffsetX, originOffsetY);
      gl.uniform1f(this.uWireScale, fitScale);
      gl.uniform4f(this.uWireColor, 0.36, 0.88, 0.9, 0.32);

      for (const handle of drawn) {
        gl.bindVertexArray(handle.wireVao);
        gl.drawElements(gl.LINES, handle.wireIndexCount, gl.UNSIGNED_INT, 0);
      }
    }

    gl.bindVertexArray(null);
  }

  disposeResources(): void {
    const gl = this.gl;
    this.freeMeshes(this.meshes);
    gl.deleteTexture(this.skinTexture);
    this.skinTexture = null;
    this.mounted = this.skin = this.doc = null;
    this.meshes = [];
    gl.deleteTexture(this.texture);
    this.texture = null;
  }

  private freeMeshes(meshes: MeshGpuHandle[]) {
    const gl = this.gl;
    for (const m of meshes) {
      gl.deleteBuffer(m.vbo);
      gl.deleteBuffer(m.ebo);
      gl.deleteBuffer(m.wireEbo);
      gl.deleteVertexArray(m.vao);
      gl.deleteVertexArray(m.wireVao);
    }
  }

  private uploadAtlasTexture(bitmap: ImageBitmap): WebGLTexture {
    const gl = this.gl;
    const tex = gl.createTexture()!;
    gl.bindTexture(gl.TEXTURE_2D, tex);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);
    // Premultiply alpha on upload to eliminate dark edge halos during linear filtering
    gl.pixelStorei(gl.UNPACK_PREMULTIPLY_ALPHA_WEBGL, 1);
    gl.pixelStorei(gl.UNPACK_FLIP_Y_WEBGL, 0);
    gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, bitmap);
    return tex;
  }

  private initBindSkeleton(doc: EgoDocument): void {
    this.boneIndexById.clear();
    for (let i = 0; i < doc.bones.length; i++) {
      this.boneIndexById.set(doc.bones[i].id, i);
    }

    this.bindWorlds = computeWorldMatrices(doc.bones, this.boneIndexById, () => ({
      dx: 0,
      dy: 0,
      dRot: 0,
      sx: 1,
      sy: 1,
    }));
    this.invBindWorlds = this.bindWorlds.map(invertMat3x2);
  }

  private computeSkinMatrices(
    angleX: number,
    angleY: number,
    angleZ: number,
    breath: number,
    hairSwing: number,
    _bangsSwing: number,
  ): Mat3x2[] {
    if (!this.doc || this.doc.bones.length === 0) {
      return [];
    }

    const procedural = (bone: EgoBoneNode) => {
      switch (bone.role) {
        case "body":
          return {
            dx: angleX * 0.08,
            dy: breath * 3.2,
            dRot: -angleX * 0.05,
            sx: 1 + breath * 0.003,
            sy: 1 + breath * 0.007,
          };
        case "neck":
          return {
            dx: 0,
            dy: breath * 0.8,
            dRot: angleZ * 0.28,
            sx: 1,
            sy: 1,
          };
        case "head":
          return {
            dx: 0,
            dy: angleY * 0.14,
            dRot: angleZ * 0.42,
            sx: 1,
            sy: 1,
          };
        case "hair":
          // Keep hair_front rigidly locked to head (tip-only sway runs in vertex shader pass);
          // keep hair_back rotation gentle so rear nape stays welded behind head.
          return {
            dx: 0,
            dy: 0,
            dRot: bone.id.includes("front") ? 0 : hairSwing * 0.18,
            sx: 1,
            sy: 1,
          };
        case "arm_l":
          return { dx: 0, dy: breath * 0.8, dRot: breath * 0.9, sx: 1, sy: 1 };
        case "arm_r":
          return { dx: 0, dy: breath * 0.8, dRot: -breath * 0.8, sx: 1, sy: 1 };
        default:
          return { dx: 0, dy: 0, dRot: 0, sx: 1, sy: 1 };
      }
    };
    const poseWorlds = computeWorldMatrices(this.doc.bones, this.boneIndexById, (bone) => {
      const d = procedural(bone);
      d.dx += this.pose.get("Translate:" + bone.id) ?? 0;
      d.dy += this.pose.get("YTranslate:" + bone.id) ?? 0;
      d.dRot += this.pose.get("Rotate:" + bone.id) ?? 0;
      d.sx *= this.pose.get("Scale:" + bone.id) ?? 1;
      d.sy *= this.pose.get("YScale:" + bone.id) ?? 1;
      return d;
    });

    const skins = new Array<Mat3x2>(poseWorlds.length);
    for (let i = 0; i < poseWorlds.length; i++) {
      // Neutral-relative skin matrix: v_posed = v_rest * inv(bindWorld) * poseWorld
      skins[i] = mulMat3x2(this.invBindWorlds[i], poseWorlds[i]);
    }
    return skins;
  }

  private initSurfaceAnchors(doc: EgoDocument): void {
    const m = doc.metadata ?? {};
    const headIdx = this.boneIndexById.get("head");
    const bodyIdx = this.boneIndexById.get("body");
    const headBonePos = headIdx !== undefined ? this.bindWorlds[headIdx] : null;
    const bodyBonePos = bodyIdx !== undefined ? this.bindWorlds[bodyIdx] : null;

    const parseNum = (key: string, fallback: number): number => {
      const raw = m[key];
      const n = raw !== undefined ? Number(raw) : NaN;
      return Number.isFinite(n) ? n : fallback;
    };

    // Auto-derive accurate face_base bounds if metadata anchors are absent
    let measuredFaceCx: number | null = null;
    let measuredFaceCy: number | null = null;
    let measuredFaceRx: number | null = null;
    let measuredFaceRy: number | null = null;
    const faceMesh = doc.meshes.find((mesh) => mesh.slotId.toLowerCase().includes("face"));
    if (faceMesh && faceMesh.vertices.length > 0) {
      let minX = Infinity,
        maxX = -Infinity,
        minY = Infinity,
        maxY = -Infinity;
      for (const v of faceMesh.vertices) {
        if (v.position.x < minX) minX = v.position.x;
        if (v.position.x > maxX) maxX = v.position.x;
        if (v.position.y < minY) minY = v.position.y;
        if (v.position.y > maxY) maxY = v.position.y;
      }
      measuredFaceCx = (minX + maxX) * 0.5;
      measuredFaceCy = (minY + maxY) * 0.5;
      measuredFaceRx = Math.max(48, (maxX - minX) * 0.5);
      measuredFaceRy = Math.max(48, (maxY - minY) * 0.5);
    }

    const w = doc.canvas.width;
    const h = doc.canvas.height;
    this.anchors = {
      headCx: parseNum("headCenterWorldX", measuredFaceCx ?? (headBonePos ? headBonePos[4] : 0)),
      headCy: parseNum("headCenterWorldY", measuredFaceCy ?? (headBonePos ? headBonePos[5] + h * 0.03 : h * 0.82)),
      headRx: parseNum("headRadiusX", measuredFaceRx ?? w * 0.12),
      headRy: parseNum("headRadiusY", measuredFaceRy ?? h * 0.07),
      torsoCx: parseNum("torsoCenterWorldX", bodyBonePos ? bodyBonePos[4] : 0),
      torsoCy: parseNum("torsoCenterWorldY", bodyBonePos ? bodyBonePos[5] : h * 0.55),
      torsoRx: parseNum("torsoRadiusX", w * 0.28),
      torsoRy: parseNum("torsoRadiusY", h * 0.24),
      isContinuousRig: m["rigMode"] === "continuous_skinned",
    };
  }

  private buildGpuMeshes(doc: EgoDocument, output = this.meshes, skinTexture: WebGLTexture | null = null): void {
    const gl = this.gl;
    const stencilIds = new Map<string, number>();
    let nextStencilRef = 1;

    const sortedSlots = [...doc.slots].sort((a, b) => a.zOrder - b.zOrder);
    for (const slot of sortedSlots) {
      let stencilRef = 0;
      if (slot.stencilMaskId) {
        const existing = stencilIds.get(slot.stencilMaskId);
        if (existing !== undefined) {
          stencilRef = existing;
        } else {
          stencilRef = nextStencilRef++;
          stencilIds.set(slot.stencilMaskId, stencilRef);
        }
      }

      for (const mesh of doc.meshes) {
        if (mesh.slotId !== slot.id || !mesh.vertices.length || !mesh.triangles.length) continue;
        const vao = gl.createVertexArray()!;
        const vbo = gl.createBuffer()!;
        const ebo = gl.createBuffer()!;

        const vertexData = new Float32Array(mesh.vertices.length * 4);
        const indices = new Uint32Array(mesh.triangles);

        gl.bindVertexArray(vao);
        gl.bindBuffer(gl.ARRAY_BUFFER, vbo);
        gl.bufferData(gl.ARRAY_BUFFER, vertexData.byteLength, gl.DYNAMIC_DRAW);

        gl.enableVertexAttribArray(0);
        gl.vertexAttribPointer(0, 2, gl.FLOAT, false, 16, 0);
        gl.enableVertexAttribArray(1);
        gl.vertexAttribPointer(1, 2, gl.FLOAT, false, 16, 8);

        gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER, ebo);
        gl.bufferData(gl.ELEMENT_ARRAY_BUFFER, indices, gl.STATIC_DRAW);

        // Build triangle-edge line indices for clean wireframe overlay
        const wireIndices = new Uint32Array(mesh.triangles.length * 2);
        for (let t = 0, wIdx = 0; t + 2 < mesh.triangles.length; t += 3) {
          const a = mesh.triangles[t];
          const b = mesh.triangles[t + 1];
          const c = mesh.triangles[t + 2];
          wireIndices[wIdx++] = a;
          wireIndices[wIdx++] = b;
          wireIndices[wIdx++] = b;
          wireIndices[wIdx++] = c;
          wireIndices[wIdx++] = c;
          wireIndices[wIdx++] = a;
        }

        const wireVao = gl.createVertexArray()!;
        const wireEbo = gl.createBuffer()!;
        gl.bindVertexArray(wireVao);
        gl.bindBuffer(gl.ARRAY_BUFFER, vbo);
        gl.enableVertexAttribArray(0);
        gl.vertexAttribPointer(0, 2, gl.FLOAT, false, 16, 0);
        gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER, wireEbo);
        gl.bufferData(gl.ELEMENT_ARRAY_BUFFER, wireIndices, gl.STATIC_DRAW);

        gl.bindVertexArray(null);

        output.push({
          skinTexture,
          slot,
          mesh,
          vao,
          vbo,
          ebo,
          wireVao,
          wireEbo,
          vertexBufferData: vertexData,
          indexCount: indices.length,
          wireIndexCount: wireIndices.length,
          stencilRef,
        });
      }
    }
  }

  private initPendulums(doc: EgoDocument): void {
    this.pendulums = doc.springs.map((chain) => new PendulumChainInstance(chain, 3));
  }
}

/**
 * Tangent-continuous 3D dome relief function (inspired by StandRig surfaceFit.ts):
 * Keeps a true ellipsoidal center while continuing the tangent smoothly outward so
 * silhouette edges remain single-valued and never fold over under combined yaw and pitch.
 */
function domeHeight(nx: number, ny: number): number {
  const d = nx * nx + ny * ny;
  return d <= 0.25 ? Math.sqrt(1 - d) : Math.sqrt(0.75) / (1 + (d - 0.25) / 1.5);
}

function projectDome3D(
  x: number,
  y: number,
  cx: number,
  cy: number,
  rx: number,
  ry: number,
  depthScale: number,
  zBias: number,
  cameraDistance: number,
  yawRad: number,
  pitchRad: number,
): { x: number; y: number } {
  const lx = x - cx;
  const ly = y - cy;
  const nx = lx / Math.max(1, rx);
  const ny = ly / Math.max(1, ry);
  const z = depthScale * domeHeight(nx, ny * 0.88) + zBias;

  const cosY = Math.cos(yawRad);
  const sinY = Math.sin(yawRad);
  const cosP = Math.cos(pitchRad);
  const sinP = Math.sin(pitchRad);

  const rotX = lx * cosY + z * sinY;
  const rotZ1 = z * cosY - lx * sinY;
  // +Y is UP in EgoBone world space: positive pitch looks UP
  const rotY = ly * cosP + rotZ1 * sinP;
  const rotZ2 = rotZ1 * cosP - ly * sinP;

  const k = cameraDistance / Math.max(20, cameraDistance + z - rotZ2);
  return {
    x: cx + rotX * k,
    y: cy + rotY * k,
  };
}

interface BoneAnimDelta {
  dx: number;
  dy: number;
  dRot: number;
  sx: number;
  sy: number;
}

function makeTrsMat3x2(x: number, y: number, rotDeg: number, sx: number, sy: number): Mat3x2 {
  const rad = (rotDeg * Math.PI) / 180;
  const c = Math.cos(rad);
  const s = Math.sin(rad);
  // Row-vector SRT = Scale * Rotate * Translate
  return [sx * c, sx * s, -sy * s, sy * c, x, y];
}

function mulMat3x2(a: Mat3x2, b: Mat3x2): Mat3x2 {
  return [
    a[0] * b[0] + a[1] * b[2],
    a[0] * b[1] + a[1] * b[3],
    a[2] * b[0] + a[3] * b[2],
    a[2] * b[1] + a[3] * b[3],
    a[4] * b[0] + a[5] * b[2] + b[4],
    a[4] * b[1] + a[5] * b[3] + b[5],
  ];
}

function invertMat3x2(m: Mat3x2): Mat3x2 {
  const det = m[0] * m[3] - m[1] * m[2];
  if (Math.abs(det) < 1e-8) {
    return [1, 0, 0, 1, 0, 0];
  }
  const invDet = 1 / det;
  const a = m[3] * invDet;
  const b = -m[1] * invDet;
  const c = -m[2] * invDet;
  const d = m[0] * invDet;
  const e = -(m[4] * a + m[5] * c);
  const f = -(m[4] * b + m[5] * d);
  return [a, b, c, d, e, f];
}

function computeWorldMatrices(
  bones: readonly EgoBoneNode[],
  indexById: ReadonlyMap<string, number>,
  deltaFn: (bone: EgoBoneNode) => BoneAnimDelta,
): Mat3x2[] {
  const worlds = new Array<Mat3x2 | undefined>(bones.length);

  const resolve = (index: number): Mat3x2 => {
    const cached = worlds[index];
    if (cached) return cached;

    const bone = bones[index];
    const d = deltaFn(bone);
    const t = bone.localTransform;
    const local = makeTrsMat3x2(
      t.position.x + d.dx,
      t.position.y + d.dy,
      t.rotationDegrees + d.dRot,
      t.scale.x * d.sx,
      t.scale.y * d.sy,
    );

    const parentIdx = bone.parentId ? indexById.get(bone.parentId) : undefined;
    const world = parentIdx !== undefined ? mulMat3x2(local, resolve(parentIdx)) : local;
    worlds[index] = world;
    return world;
  };

  for (let i = 0; i < bones.length; i++) {
    resolve(i);
  }
  return worlds as Mat3x2[];
}

function createShaderProgram(gl: WebGL2RenderingContext, vertSrc: string, fragSrc: string): WebGLProgram {
  const vs = compileShader(gl, gl.VERTEX_SHADER, vertSrc);
  const fs = compileShader(gl, gl.FRAGMENT_SHADER, fragSrc);
  const prog = gl.createProgram()!;
  gl.attachShader(prog, vs);
  gl.attachShader(prog, fs);
  gl.linkProgram(prog);
  if (!gl.getProgramParameter(prog, gl.LINK_STATUS)) {
    throw new Error(`WebGL2 program link error: ${gl.getProgramInfoLog(prog)}`);
  }
  gl.deleteShader(vs);
  gl.deleteShader(fs);
  return prog;
}

function compileShader(gl: WebGL2RenderingContext, type: number, src: string): WebGLShader {
  const shader = gl.createShader(type)!;
  gl.shaderSource(shader, src);
  gl.compileShader(shader);
  if (!gl.getShaderParameter(shader, gl.COMPILE_STATUS)) {
    throw new Error(`WebGL2 shader compile error: ${gl.getShaderInfoLog(shader)}`);
  }
  return shader;
}
function decodeAtlas(pkg: ParsedEbonePackage | ParsedEskinPackage) {
  const blob = new Blob([pkg.atlasBytes.slice().buffer], { type: pkg.atlasMimeType });
  return createImageBitmap(blob, { premultiplyAlpha: "premultiply" });
}

function sample(keys: EgoKeyframe[], time: number): [number, number] {
  const end = keys.findIndex((k) => k.timeSeconds > time);
  const a = end < 0 ? keys[keys.length - 1] : keys[Math.max(0, end - 1)];
  if (end <= 0 || a.curve === "Stepped") return [a.valueX, a.valueY ?? 0];
  const b = keys[end];
  let t = (time - a.timeSeconds) / (b.timeSeconds - a.timeSeconds);
  if (a.curve === "Bezier" && a.bezierHandles?.length === 4) {
    const [x1, y1, x2, y2] = a.bezierHandles;
    const cubic = (u: number, p: number, q: number) => 3 * (1 - u) * u * ((1 - u) * p + u * q) + u * u * u;
    let lo = 0,
      hi = 1;
    for (let i = 0; i < 20; i++) {
      const mid = (lo + hi) / 2;
      if (cubic(mid, x1, x2) < t) lo = mid;
      else hi = mid;
    }
    t = cubic((lo + hi) / 2, y1, y2);
  }
  return [a.valueX + (b.valueX - a.valueX) * t, (a.valueY ?? 0) * (1 - t) + (b.valueY ?? 0) * t];
}

function drawBadge(ctx: CanvasRenderingContext2D, badge?: string | null) {
  if (!badge || badge === "none") return;
  const paths: Record<string, [string, string]> = {
    heart: ["#ff4673", "M0 39 C-95 -24 -22 -64 0 -25 C22 -64 95 -24 0 39Z"],
    sparkle: [
      "#ffbd23",
      "M-9 -44 Q-4 -5 25 0 Q-4 5 -9 44 Q-14 5 -43 0 Q-14 -5 -9 -44Z M27 -43 L32 -30 44 -25 32 -20 27 -7 22 -20 10 -25 22 -30Z",
    ],
    sweat: ["#35b9ff", "M0 -43 C-10 -25 -32 0 -32 14 A32 32 0 0 0 32 14 C32 0 10 -25 0 -43Z"],
    anger: [
      "#ff4242",
      Array.from({ length: 4 }, (_, i) => {
        const p = (x: number, y: number) => [x, y, -x, -y, x][i] + " " + [y, -x, -y, x, y][i];
        return (
          "M" +
          p(5, 42) +
          " Q" +
          p(5, 5) +
          " " +
          p(42, 5) +
          " L" +
          p(42, 15) +
          " Q" +
          p(17, 17) +
          " " +
          p(15, 42) +
          "Z"
        );
      }).join(" "),
    ],
  };
  ctx.save();
  ctx.scale(ctx.canvas.width / 512, ctx.canvas.height / 512);
  ctx.translate(431, 82);
  ctx.rotate(0.16);
  ctx.lineJoin = "round";
  ctx.lineWidth = 12;
  ctx.strokeStyle = "white";
  if (Object.hasOwn(paths, badge)) {
    const [color, data] = paths[badge];
    const path = new Path2D(data);
    ctx.fillStyle = color;
    ctx.stroke(path);
    ctx.fill(path);
  } else {
    const text = badge === "question" ? "?" : badge === "exclaim" ? "!!" : badge === "zzz" ? "Zzz" : "";
    ctx.font = "900 " + (badge === "zzz" ? 56 : 108) + "px sans-serif";
    ctx.textAlign = "center";
    ctx.textBaseline = "middle";
    ctx.fillStyle = badge === "exclaim" ? "#ff6638" : "#7760eb";
    ctx.strokeText(text, 0, 0);
    ctx.fillText(text, 0, 0);
  }
  ctx.restore();
}
