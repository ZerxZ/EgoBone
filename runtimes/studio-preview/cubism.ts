let core: Promise<void> | undefined;
function loadCore() {
  if ("Live2DCubismCore" in window) return Promise.resolve();
  return (core ??= new Promise<void>((resolve, reject) => {
    const script = document.createElement("script");
    script.src = "/export/cubism/core.js";
    function fail() {
      core = undefined;
      script.remove();
      reject(Error("Cannot load Live2D Cubism Web Core. Check the selected JavaScript file."));
    }
    script.onload = () => ("Live2DCubismCore" in window ? resolve() : fail());
    script.onerror = fail;
    document.head.append(script);
  }));
}

export async function previewCubism(stage: HTMLElement, panel: HTMLElement, signal: AbortSignal) {
  const response = await fetch("/export/cubism/manifest", { signal, cache: "no-store" });
  if (!response.ok) throw Error("Cubism manifest: HTTP " + response.status);
  const manifest = await response.json();
  panel.querySelector(".report")!.textContent = [
    manifest.modelFileName || "No compiled model selected",
    manifest.coreJsAvailable ? "Web Core available" : "Web Core required",
    manifest.nativeCoreStatus,
  ].join("\n");
  if (!manifest.modelAvailable || !manifest.coreJsAvailable) {
    const setup = document.createElement("section");
    setup.className = "setup";
    setup.innerHTML =
      "<h1>Set up Live2D Cubism</h1><p>Open a compiled .model3.json with its .moc3 and textures in place. If you have a PSD, rig and export it in Cubism Editor first.</p><p>Load live2dcubismcore.min.js from your Cubism SDK for Web. Native Core cannot run in this web view.</p>";
    stage.append(setup);
    return;
  }
  await loadCore();
  const PIXI = await import("pixi.js");
  const { Live2DModel } = await import("pixi-live2d-display-lipsyncpatch/cubism4");
  signal.throwIfAborted();
  Live2DModel.registerTicker(PIXI.Ticker);
  const model = await Live2DModel.from(new URL(manifest.modelUrl, location.href).href, { autoFocus: false });
  if (signal.aborted) {
    model.destroy({ texture: true, baseTexture: true });
    return;
  }
  const app = new PIXI.Application<HTMLCanvasElement>({ preserveDrawingBuffer: true, backgroundAlpha: 0 });
  stage.append(app.view);
  app.stage.addChild(model);
  model.anchor.set(0.5);
  const w = model.width,
    h = model.height;
  function fit() {
    const width = stage.clientWidth,
      height = stage.clientHeight;
    app.renderer.resize(width, height);
    model.position.set(width / 2, height / 2);
    model.scale.set(0.95 * Math.min(width / w, height / h));
  }
  fit();
  const observer = new ResizeObserver(fit);
  observer.observe(stage);
  signal.addEventListener(
    "abort",
    () => {
      observer.disconnect();
      app.destroy(true, { children: true, texture: true, baseTexture: true });
    },
    { once: true },
  );
  app.view.onpointermove = (event) => model.focus(event.offsetX, event.offsetY);
  app.view.onpointerleave = () => model.focus(app.screen.width / 2, app.screen.height / 2);
  const manager = model.internalModel.motionManager;
  function control(label: string, play: () => Promise<boolean>) {
    const button = document.createElement("button");
    button.textContent = label;
    button.onclick = async () => {
      try {
        await play();
      } catch (error) {
        panel.querySelector(".report")!.textContent = String(error);
      }
    };
    panel.append(button);
  }
  for (const [group, motions] of Object.entries(manager.definitions))
    motions?.forEach((_, i) => control((group || "Motion") + " " + (i + 1), () => model.motion(group, i, 3)));
  manager.expressionManager?.definitions.forEach((_, i) =>
    control("Expression " + (i + 1), () => model.expression(i)),
  );
}
