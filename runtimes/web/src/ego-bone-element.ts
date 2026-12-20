import { loadEboneFromUrl } from "./ebone-parser.js";
import type { ParsedEbonePackage } from "./types.js";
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

  constructor() {
    super();
    this.shadow = this.attachShadow({ mode: "open" });
    this.canvas = document.createElement("canvas");
    this.canvas.style.width = "100%";
    this.canvas.style.height = "100%";
    this.canvas.style.display = "block";
    this.shadow.appendChild(this.canvas);
  }

  connectedCallback(): void {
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
    this.loadedPackage = pkg;
    await this.renderer.load(pkg);
    this.dispatchEvent(
      new CustomEvent("egobone:loaded", {
        detail: {
          name: pkg.document.name,
          package: pkg,
        },
      })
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
    this.renderer?.setZoom(zoom);
  }

  setShowWireframe(enabled: boolean): void {
    this.renderer?.setShowWireframe(enabled);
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
    if (!this.hasAttribute("interactive")) return;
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
