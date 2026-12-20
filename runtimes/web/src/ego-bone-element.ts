import { parseEskinPackage, loadEboneFromUrl } from "./ebone-parser.js";
import type { ParsedEskinPackage, StickerOptions, ParsedEbonePackage } from "./types.js";
import { WebGL2EgoRenderer } from "./webgl2-renderer.js";

/**
 * <ego-bone src="character.ebone" interactive></ego-bone>
 * Zero-dependency WebGL2 Custom Element with pointer look-at tracking and hardware stencil masking.
 */
export class EgoBoneElement extends HTMLElement {
  static observedAttributes = ["src", "interactive"];

  private readonly shadow: ShadowRoot;
  private readonly canvas: HTMLCanvasElement;
  private renderer: WebGL2EgoRenderer | null = null;
  private loadedPackage: ParsedEbonePackage | null = null;
  private rafId = 0;
  private lastTimestamp = 0;
  private targetLookX = 0;
  private targetLookY = 0;
  private currentLookX = 0;
  private currentLookY = 0;
  private pointerActive = false;
  private fps = 60;

  private zoomTarget = 1;
  private zoom = 1;
  private space = false;
  private drag: { id: number; x: number; y: number } | null = null;
  private resizeObserver = new ResizeObserver(() => this.resizeCanvas());

  private readonly key = (e: KeyboardEvent) => {
    if (
      e.code !== "Space" ||
      (e.type === "keydown" && e.target instanceof Element && e.target.closest("input,button,select,textarea"))
    )
      return;
    this.space = e.type === "keydown";
    if (this.space) e.preventDefault();
  };
  private readonly onBlur = () => {
    this.space = false;
    this.drag = null;
  };

  constructor() {
    super();
    this.shadow = this.attachShadow({ mode: "open" });
    this.canvas = document.createElement("canvas");
    this.canvas.style.width = "100%";
    this.canvas.style.height = "100%";
    this.canvas.style.display = "block";
    this.canvas.style.touchAction = "none";
    this.canvas.oncontextmenu = (e) => e.preventDefault();
    this.canvas.onwheel = (e) => {
      e.preventDefault();
      this.zoomTarget = Math.min(
        2.5,
        Math.max(0.4, this.zoomTarget * Math.exp(-e.deltaY * (e.deltaMode ? 0.04 : 0.0015))),
      );
    };
    this.canvas.onpointerdown = (e) => {
      if (!this.space && e.button !== 1 && e.button !== 2) return;
      e.preventDefault();
      this.canvas.setPointerCapture(e.pointerId);
      this.drag = { id: e.pointerId, x: e.clientX, y: e.clientY };
    };
    this.canvas.onlostpointercapture = () => {
      this.drag = null;
    };
    this.shadow.appendChild(this.canvas);
  }

  connectedCallback(): void {
    this.resizeObserver.observe(this);
    window.addEventListener("keydown", this.key);
    window.addEventListener("keyup", this.key);
    window.addEventListener("blur", this.onBlur);
    this.resizeCanvas();
    this.renderer = new WebGL2EgoRenderer(this.canvas);
    window.addEventListener("pointermove", this.onPointerMove);
    window.addEventListener("resize", this.onResize);

    const src = this.getAttribute("src");
    if (src) {
      void this.loadSrc(src);
    }
    this.startLoop();
  }

  disconnectedCallback(): void {
    this.resizeObserver.disconnect();
    window.removeEventListener("keydown", this.key);
    window.removeEventListener("keyup", this.key);
    window.removeEventListener("blur", this.onBlur);
    cancelAnimationFrame(this.rafId);
    window.removeEventListener("pointermove", this.onPointerMove);
    window.removeEventListener("resize", this.onResize);
    this.renderer?.disposeResources();
    this.renderer = null;
  }

  attributeChangedCallback(name: string, _oldVal: string | null, newVal: string | null): void {
    if (name === "src" && newVal && this.renderer) {
      void this.loadSrc(newVal);
    }
    if (name === "interactive" && newVal === null) {
      this.pointerActive = false;
    }
  }

  async loadSrc(url: string): Promise<void> {
    if (!this.renderer) return;
    const pkg = await loadEboneFromUrl(url);
    await this.renderer.load(pkg);
    this.loadedPackage = pkg;
    this.zoomTarget = this.zoom = 1;
    this.pointerActive = false;
    this.dispatchEvent(
      new CustomEvent("egobone:loaded", {
        detail: {
          name: pkg.document.name,
          package: pkg,
        },
      }),
    );
  }

  setParameter(id: string, value: number): void {
    if (id === "ParamAngleX") {
      this.targetLookX = value / 30;
      this.currentLookX = this.targetLookX;
    } else if (id === "ParamAngleY") {
      this.targetLookY = value / 30;
      this.currentLookY = this.targetLookY;
    }
    this.renderer?.setParameter(id, value);
  }

  setWindStrength(wind: number): void {
    this.renderer?.setWindStrength(wind);
  }

  setZoom(zoom: number): void {
    this.zoomTarget = this.zoom = Math.max(0.4, Math.min(2.5, zoom));
    this.renderer?.setZoom(this.zoom);
  }

  setShowWireframe(enabled: boolean): void {
    this.renderer?.setShowWireframe(enabled);
  }

  setExpression(id: string | null, instant = false) {
    this.renderer?.setExpression(id, instant);
  }
  playAnimation(name: string | null, loop?: boolean, instant = false) {
    this.renderer?.playAnimation(name, loop, instant);
  }
  stopAnimation(instant = false) {
    this.renderer?.stopAnimation(instant);
  }
  setAnimationSpeed(speed: number) {
    this.renderer?.setAnimationSpeed(speed);
  }
  setAnimationLoop(loop: boolean) {
    this.renderer?.setAnimationLoop(loop);
  }
  setSkin(id: string | null) {
    this.renderer?.setSkin(id);
  }
  async mountSkinPackage(pkg: ParsedEskinPackage) {
    if (!this.renderer) throw new Error("Element disconnected");
    await this.renderer.mountSkinPackage(pkg);
    return pkg.skin;
  }
  async loadSkinSrc(url: string) {
    const response = await fetch(url);
    if (!response.ok) throw new Error("Skin HTTP " + response.status);
    return this.mountSkinPackage(parseEskinPackage(await response.arrayBuffer()));
  }
  setPan(x: number, y: number) {
    this.renderer?.setPan(x, y);
  }
  setCanvasRotation(deg: number) {
    this.renderer?.setCanvasRotation(deg);
  }
  setSoloSlot(id: string | null) {
    this.renderer?.setSoloSlot(id);
  }
  setSlotVisibility(id: string, visible: boolean) {
    this.renderer?.setSlotVisibility(id, visible);
  }
  captureStickerDataUrl(options?: StickerOptions) {
    if (!this.renderer) throw new Error("Element disconnected");
    return this.renderer.captureStickerDataUrl(options);
  }
  getActiveState() {
    return this.renderer?.getActiveState() ?? null;
  }
  restoreState(s: ReturnType<WebGL2EgoRenderer["getActiveState"]>) {
    this.pointerActive = false;
    this.zoomTarget = this.zoom = s.zoom;
    this.renderer?.restoreState(s);
  }

  getLoadedPackage(): ParsedEbonePackage | null {
    return this.loadedPackage;
  }

  getFps(): number {
    return this.fps;
  }

  renderNow(deltaSeconds = 0.016): void {
    this.resizeCanvas();
    this.renderer?.renderFrame(deltaSeconds);
  }

  captureSnapshotDataUrl(backgroundHex = "#181a28"): string {
    this.resizeCanvas();
    this.renderer?.renderFrame(0.016);
    const w = this.canvas.width;
    const h = this.canvas.height;
    const out = document.createElement("canvas");
    out.width = w;
    out.height = h;
    const ctx = out.getContext("2d");
    if (!ctx) {
      return this.canvas.toDataURL("image/png");
    }
    ctx.fillStyle = backgroundHex;
    ctx.fillRect(0, 0, w, h);
    ctx.drawImage(this.canvas, 0, 0);
    return out.toDataURL("image/png");
  }

  private readonly onPointerMove = (evt: PointerEvent): void => {
    if (this.drag && this.drag.id === evt.pointerId) {
      const state = this.getActiveState();
      if (state) {
        const scale = this.canvas.width / Math.max(1, this.clientWidth);
        this.setPan(
          state.panX + (evt.clientX - this.drag.x) * scale,
          state.panY + (evt.clientY - this.drag.y) * scale,
        );
        this.drag.x = evt.clientX;
        this.drag.y = evt.clientY;
      }
      return;
    }
    if (!this.hasAttribute("interactive") || !evt.composedPath().includes(this)) return;
    const rect = this.getBoundingClientRect();
    if (rect.width <= 0 || rect.height <= 0) return;
    const nx = ((evt.clientX - rect.left) / rect.width) * 2 - 1;
    const ny = 1 - ((evt.clientY - rect.top) / rect.height) * 2;
    this.targetLookX = Math.max(-1, Math.min(1, nx));
    this.targetLookY = Math.max(-1, Math.min(1, ny));
    this.pointerActive = true;
  };

  private readonly onResize = (): void => {
    this.resizeCanvas();
  };

  private resizeCanvas(): void {
    const dpr = Math.min(window.devicePixelRatio || 1, 2);
    const width = Math.max(1, Math.floor((this.clientWidth || 512) * dpr));
    const height = Math.max(1, Math.floor((this.clientHeight || 512) * dpr));
    if (this.canvas.width !== width || this.canvas.height !== height) {
      this.canvas.width = width;
      this.canvas.height = height;
    }
  }

  private startLoop(): void {
    const tick = (now: number): void => {
      const dt = this.lastTimestamp > 0 ? Math.min(0.05, (now - this.lastTimestamp) / 1000) : 1 / 60;
      this.lastTimestamp = now;
      if (dt > 0.001) {
        this.fps = this.fps * 0.9 + (1 / dt) * 0.1;
      }

      if (this.hasAttribute("interactive") && this.pointerActive) {
        const lerpAlpha = 1 - Math.exp(-8 * dt);
        this.currentLookX += (this.targetLookX - this.currentLookX) * lerpAlpha;
        this.currentLookY += (this.targetLookY - this.currentLookY) * lerpAlpha;
        this.renderer?.setParameter("ParamAngleX", this.currentLookX * 30);
        this.renderer?.setParameter("ParamAngleY", this.currentLookY * 30);
        this.renderer?.setParameter("ParamEyeBallX", this.currentLookX);
        this.renderer?.setParameter("ParamEyeBallY", this.currentLookY);
      }

      if (this.zoom !== this.zoomTarget) {
        this.zoom += (this.zoomTarget - this.zoom) * (1 - Math.exp(-18 * dt));
        if (Math.abs(this.zoomTarget - this.zoom) < 0.0001) this.zoom = this.zoomTarget;
        this.renderer?.setZoom(this.zoom);
        this.dispatchEvent(new CustomEvent("egobone:zoom", { detail: this.zoom }));
      }
      this.renderer?.renderFrame(dt);
      this.rafId = requestAnimationFrame(tick);
    };
    this.rafId = requestAnimationFrame(tick);
  }
}

export function registerEgoBoneElement(tagName = "ego-bone"): void {
  if (typeof customElements !== "undefined" && !customElements.get(tagName)) {
    customElements.define(tagName, EgoBoneElement);
  }
}
