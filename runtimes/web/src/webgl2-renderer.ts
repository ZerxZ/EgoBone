import { PendulumChainInstance } from "./physics.js";
import type { EgoBoneNode, EgoDocument, EgoMeshAttachment, EgoSlot, ParsedEbonePackage } from "./types.js";

const VERTEX_SHADER_SRC = `#version 300 es
precision highp float;
layout(location = 0) in vec2 a_pos;
layout(location = 1) in vec2 a_uv;

uniform vec2 u_viewportSize;
uniform vec2 u_originOffset;
uniform float u_scale;

out vec2 v_uv;

void main() {
  vec2 world = (a_pos + u_originOffset) * u_scale;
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
uniform float u_alphaCutoff;
out vec4 outColor;

void main() {
  // Texture uploaded with UNPACK_PREMULTIPLY_ALPHA_WEBGL = true on alpha-bled atlas
  vec4 tex = texture(u_atlas, v_uv);
  if (tex.a <= u_alphaCutoff) {
    discard;
  }
  outColor = tex * u_alpha;
}
`;

const WIRE_VERTEX_SHADER_SRC = `#version 300 es
precision highp float;
layout(location = 0) in vec2 a_pos;

uniform vec2 u_viewportSize;
uniform vec2 u_originOffset;
uniform float u_scale;

void main() {
  vec2 world = (a_pos + u_originOffset) * u_scale;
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
    this.uWireColor = gl.getUniformLocation(this.wireProgram, "u_color")!;
  }

  async load(pkg: ParsedEbonePackage): Promise<void> {
    this.disposeResources();
    this.doc = pkg.document;

    this.parameters.clear();
    for (const p of this.doc.parameters) {
      this.parameters.set(p.id, p.defaultValue);
    }
    this.parameters.set("ParamBreath", 1.0);

    if (pkg.atlasBytes.byteLength > 0) {
      const copy = new Uint8Array(pkg.atlasBytes.byteLength);
      copy.set(pkg.atlasBytes);
      const blob = new Blob([copy.buffer], { type: pkg.atlasMimeType });
      const bitmap = await createImageBitmap(blob);
      this.uploadAtlasTexture(bitmap);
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
    return this.parameters.get(id) ?? fallback;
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
        this.nextBlinkAt = this.elapsedSeconds + 2.2 + ((Math.sin(this.elapsedSeconds * 13.7) * 0.5 + 0.5) * 2.8);
      } else {
        autoEyeOpen = 0.5 + 0.5 * Math.cos(bt * Math.PI * 2);
      }
    }
    const eyeLOpen = Math.min(this.getParameter("ParamEyeLOpen", 1.0), autoEyeOpen);
    const eyeROpen = Math.min(this.getParameter("ParamEyeROpen", 1.0), autoEyeOpen);
    const eyeBallX = Math.max(-1, Math.min(1, this.getParameter("ParamEyeBallX", 0)));
    const eyeBallY = Math.max(-1, Math.min(1, this.getParameter("ParamEyeBallY", 0)));

    const breathAmp = this.getParameter("ParamBreath", 1.0);
    const breathWave = Math.sin(this.elapsedSeconds * 1.95);
    const angleX = Math.max(-30, Math.min(30, this.getParameter("ParamAngleX", 0)));
    const angleY = Math.max(-30, Math.min(30, this.getParameter("ParamAngleY", 0)));
    const angleZ = this.getParameter("ParamAngleZ", 0) - angleX * 0.14;

    const windX = Math.sin(this.elapsedSeconds * 1.35) * this.windStrength * 1.2 + Math.sin(this.elapsedSeconds * 2.9) * this.windStrength * 0.35;
    const pendulumOutputs: number[][] = [];
    for (const p of this.pendulums) {
      pendulumOutputs.push(
        p.step(deltaSeconds, angleX * 0.9, angleY * 0.5 + breathWave * 2.0 * breathAmp, angleZ * 0.8, windX, 0)
      );
    }

    const hairSwing1 = pendulumOutputs[0]?.[1] ?? 0;
    const hairSwing2 = pendulumOutputs[0]?.[2] ?? hairSwing1;
    const bangsSwing = pendulumOutputs[1]?.[1] ?? hairSwing1 * 0.5;

    // 1. Compute neutral-relative skeletal skinning matrices (identity at rest!)
    const skinMatrices = this.computeSkinMatrices(angleX, angleY, angleZ, breathWave * breathAmp, hairSwing1, bangsSwing);

    // 2. Setup premultiplied-alpha WebGL2 viewport
    gl.viewport(0, 0, gl.canvas.width, gl.canvas.height);
    gl.clearColor(0, 0, 0, 0);
    gl.clearStencil(0);
    gl.clear(gl.COLOR_BUFFER_BIT | gl.STENCIL_BUFFER_BIT);

    gl.enable(gl.BLEND);
    gl.blendFunc(gl.ONE, gl.ONE_MINUS_SRC_ALPHA);
    gl.useProgram(this.program);

    const fitScale =
      Math.min(
        (gl.canvas.width * 0.92) / Math.max(1, this.doc.canvas.width),
        (gl.canvas.height * 0.92) / Math.max(1, this.doc.canvas.height)
      ) * this.userZoom;

    const originOffsetX = this.doc.rootOriginImagePx.x - this.doc.canvas.width * 0.5;
    const originOffsetY = this.doc.canvas.height * 0.5 - this.doc.rootOriginImagePx.y;

    gl.uniform2f(this.uViewportSize, gl.canvas.width, gl.canvas.height);
    gl.uniform2f(this.uOriginOffset, originOffsetX, originOffsetY);
    gl.uniform1f(this.uScale, fitScale);
    gl.activeTexture(gl.TEXTURE0);
    gl.bindTexture(gl.TEXTURE_2D, this.texture);
    gl.uniform1i(this.uAtlas, 0);

    // 3D dome rotation parameters (anatomically balanced front-art Live2D range)
    const headYawRad = ((angleX * 0.52) * Math.PI) / 180;
    const headPitchRad = ((angleY * 0.42) * Math.PI) / 180;
    const torsoYawRad = ((angleX * 0.16) * Math.PI) / 180;
    const torsoPitchRad = ((angleY * 0.10) * Math.PI) / 180;

    const { headCx, headCy, headRx, headRy, torsoCx, torsoCy, torsoRx, torsoRy, isContinuousRig } = this.anchors;
    const headDepthScale = headRx * 0.62;
    const headCamDist = headRx * 9.5;
    const torsoDepthScale = torsoRx * 0.28;
    const torsoCamDist = torsoRx * 10.5;
    const chinY = headCy - headRy * 0.92;

    const translucentOverBangs: Array<{ handle: MeshGpuHandle; alpha: number }> = [];

    for (const handle of this.meshes) {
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
      const isBangs = slotLower.includes("bang") || slotLower.includes("hair_front") || slotLower.includes("ahoge");
      const isHeadwear = slotLower.includes("headwear") || slotLower.includes("cat_ear") || slotLower.includes("hat");
      const isHeadFeature =
        slotLower.includes("face") ||
        slotLower.includes("head") ||
        isLeftEyePart ||
        isRightEyePart ||
        slotLower.includes("brow") ||
        slotLower.includes("mouth") ||
        slotLower.includes("nose") ||
        slotLower.includes("blush") ||
        isBangs ||
        isHeadwear;
      const isArmOrBody = slotLower.includes("body") || slotLower.includes("arm") || slotLower.includes("leg");

      let slotOpacity = 1.0;
      if (isClosedEye) {
        slotOpacity = eyeOpenVal < 0.32 ? Math.min(1, (0.32 - eyeOpenVal) / 0.22) : 0;
      } else if (isOpenEyePart && eyeOpenVal < 0.16) {
        slotOpacity = Math.max(0, eyeOpenVal / 0.16);
      }
      if (slotOpacity <= 0.005) {
        continue;
      }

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
        headReliefZ = headRx * 0.10;
      } else if (isHeadwear) {
        headReliefZ = headRx * 0.08;
      } else if (isSideHair) {
        headReliefZ = headRx * 0.05;
      }

      if (slotLower.includes("brow")) {
        translucentOverBangs.push({ handle, alpha: 0.68 });
      } else if (slotLower.includes("lashes_upper") || slotLower.includes("lash")) {
        translucentOverBangs.push({ handle, alpha: 0.28 * slotOpacity });
      }

      for (let i = 0; i < verts.length; i++) {
        const v = verts[i];
        // localTipT = 0 at top root of layer, 1 at bottom tip of layer (+Y is UP)
        const localTipT = Math.max(0, Math.min(1, (maxLayerY - v.position.y) / layerHeight));
        let px = v.position.x + gazeOffsetX;
        let py = v.position.y + gazeOffsetY;

        if (isOpenEyePart && eyeOpenVal < 0.995) {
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
                  px, py, headCx, headCy, headRx, headRy,
                  headDepthScale, 0, headCamDist, headYawRad, headPitchRad
                );
                px += (projected.x - px) * headInfluence;
                py += (projected.y - py) * headInfluence;
              }
              const tnx = (px - torsoCx) / Math.max(1, torsoRx * 1.65);
              const tny = (py - torsoCy) / Math.max(1, torsoRy * 1.55);
              const groundLock = Math.max(0, Math.min(1, (py - 180) / 360));
              const torsoInfluence = Math.exp(-(tnx * tnx + tny * tny) * 0.85) * (1 - headInfluence * 0.85) * groundLock;
              if (torsoInfluence > 0.005) {
                const projected = projectDome3D(
                  px, py, torsoCx, torsoCy, torsoRx, torsoRy,
                  torsoDepthScale, 0, torsoCamDist, torsoYawRad, torsoPitchRad
                );
                px += (projected.x - px) * torsoInfluence;
                py += (projected.y - py) * torsoInfluence;
              }
            } else if (isHeadFeature) {
              // ALL head parts share ONE unified 3D head surface with 100% cohesive influence
              const projected = projectDome3D(
                px, py, headCx, headCy, headRx, headRy,
                headDepthScale, headReliefZ, headCamDist, headYawRad, headPitchRad
              );
              px = projected.x;
              py = projected.y;
            } else if (isSideHair) {
              // Side hair roots stay 100% welded to the skull; below chin smoothly relax into gentle drape
              const belowChin = Math.max(0, Math.min(1, (chinY - v.position.y) / Math.max(1, headRy * 1.8)));
              const headFollow = 1 - belowChin * 0.72;
              const projected = projectDome3D(
                px, py, headCx, headCy, headRx, headRy,
                headDepthScale, headReliefZ, headCamDist, headYawRad, headPitchRad
              );
              px += (projected.x - px) * headFollow;
              py += (projected.y - py) * headFollow;
            } else if (isBackHair) {
              // Back hair sits behind the head pivot: subtle opposite parallax at nape/shoulders, fading to 0 at tail
              const napeBand = Math.max(0, Math.min(1, (v.position.y - (torsoCy - torsoRy * 0.6)) / Math.max(1, headCy - (torsoCy - torsoRy * 0.6))));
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
                  px, py, torsoCx, torsoCy, torsoRx, torsoRy,
                  torsoDepthScale, 0, torsoCamDist, torsoYawRad, torsoPitchRad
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

      const isBrowThroughBangs =
        handle.slot.folderGroup === "Brows" && handle.slot.stencilMode === "ClipInside";

      if (handle.slot.stencilMode === "WriteMask") {
        gl.enable(gl.STENCIL_TEST);
        gl.stencilMask(0xff);
        gl.stencilFunc(gl.ALWAYS, handle.stencilRef, 0xff);
        gl.stencilOp(gl.KEEP, gl.KEEP, gl.REPLACE);
        gl.uniform1f(this.uAlpha, slotOpacity);
        gl.uniform1f(this.uAlphaCutoff, 0.08);
        gl.drawElements(gl.TRIANGLES, handle.indexCount, gl.UNSIGNED_INT, 0);
        gl.disable(gl.STENCIL_TEST);
      } else if (handle.slot.stencilMode === "ClipInside") {
        gl.enable(gl.STENCIL_TEST);
        gl.stencilMask(0x00);
        gl.stencilFunc(gl.EQUAL, handle.stencilRef, 0xff);
        gl.stencilOp(gl.KEEP, gl.KEEP, gl.KEEP);
        gl.uniform1f(this.uAlpha, (isBrowThroughBangs ? 0.68 : 1.0) * slotOpacity);
        gl.uniform1f(this.uAlphaCutoff, 0.005);
        gl.drawElements(gl.TRIANGLES, handle.indexCount, gl.UNSIGNED_INT, 0);
        gl.disable(gl.STENCIL_TEST);
      } else if (handle.slot.stencilMode === "ClipOutside") {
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
        gl.bindVertexArray(item.handle.vao);
        gl.uniform1f(this.uAlpha, item.alpha);
        gl.uniform1f(this.uAlphaCutoff, 0.005);
        gl.drawElements(gl.TRIANGLES, item.handle.indexCount, gl.UNSIGNED_INT, 0);
      }
    }

    // 3. Optional crisp triangle wireframe overlay drawn cleanly on top of character
    if (this.showWireframe) {
      gl.disable(gl.STENCIL_TEST);
      gl.useProgram(this.wireProgram);
      gl.uniform2f(this.uWireViewport, gl.canvas.width, gl.canvas.height);
      gl.uniform2f(this.uWireOrigin, originOffsetX, originOffsetY);
      gl.uniform1f(this.uWireScale, fitScale);
      gl.uniform4f(this.uWireColor, 0.36, 0.88, 0.9, 0.32);

      for (const handle of this.meshes) {
        gl.bindVertexArray(handle.wireVao);
        gl.drawElements(gl.LINES, handle.wireIndexCount, gl.UNSIGNED_INT, 0);
      }
    }

    gl.bindVertexArray(null);
  }

  disposeResources(): void {
    const gl = this.gl;
    for (const m of this.meshes) {
      gl.deleteBuffer(m.vbo);
      gl.deleteBuffer(m.ebo);
      gl.deleteBuffer(m.wireEbo);
      gl.deleteVertexArray(m.vao);
      gl.deleteVertexArray(m.wireVao);
    }
    this.meshes = [];
    if (this.texture) {
      gl.deleteTexture(this.texture);
      this.texture = null;
    }
  }

  private uploadAtlasTexture(bitmap: ImageBitmap): void {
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
    this.texture = tex;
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
    _bangsSwing: number
  ): Mat3x2[] {
    if (!this.doc || this.doc.bones.length === 0) {
      return [];
    }

    const poseWorlds = computeWorldMatrices(this.doc.bones, this.boneIndexById, (bone) => {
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
      let minX = Infinity, maxX = -Infinity, minY = Infinity, maxY = -Infinity;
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

  private buildGpuMeshes(doc: EgoDocument): void {
    const gl = this.gl;
    const meshBySlot = new Map<string, EgoMeshAttachment>();
    for (const m of doc.meshes) {
      meshBySlot.set(m.slotId, m);
    }

    const stencilIds = new Map<string, number>();
    let nextStencilRef = 1;

    const sortedSlots = [...doc.slots].sort((a, b) => a.zOrder - b.zOrder);
    for (const slot of sortedSlots) {
      const mesh = meshBySlot.get(slot.id);
      if (!mesh || mesh.vertices.length === 0 || mesh.triangles.length === 0) continue;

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

      this.meshes.push({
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
  pitchRad: number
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
  deltaFn: (bone: EgoBoneNode) => BoneAnimDelta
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
      t.scale.y * d.sy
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

function createShaderProgram(
  gl: WebGL2RenderingContext,
  vertSrc: string,
  fragSrc: string
): WebGLProgram {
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
