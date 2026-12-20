import { readPsd, type Layer } from "ag-psd";

export async function previewPsd(stage: HTMLElement, panel: HTMLElement, signal: AbortSignal) {
  const response = await fetch("/export/psd/file.psd", { signal, cache: "no-store" });
  if (!response.ok) throw Error("Open a layered PSD file. HTTP " + response.status);
  const psd = readPsd(new Uint8Array(await response.arrayBuffer()));
  const roots = psd.children ?? [];
  const canvas = document.createElement("canvas");
  stage.append(canvas);
  const ctx = canvas.getContext("2d")!;
  const visible = new Set<Layer>();
  const parents = new Map<Layer, Layer | undefined>();
  let solo: Layer | undefined, hover: Layer | undefined, selected: Layer | undefined;
  let zoom = 1,
    x = 0,
    y = 0;
  let count = 0;
  function related(a: Layer | undefined, b: Layer) {
    while (a && a !== b) a = parents.get(a);
    return !!a;
  }
  function paint(layers: Layer[], isolated = false) {
    // ag-psd returns children in paint order. Only the inspector reverses it.
    for (const layer of layers) {
      const inSolo = isolated || solo === layer;
      if (solo && !inSolo ? !related(solo, layer) : layer !== solo && !visible.has(layer)) continue;
      ctx.save();
      ctx.globalAlpha *= layer.opacity ?? 1;
      if (layer.children) paint(layer.children, inSolo);
      else if (layer.canvas) ctx.drawImage(layer.canvas, layer.left ?? 0, layer.top ?? 0);
      ctx.restore();
    }
  }
  function draw() {
    ctx.resetTransform();
    ctx.clearRect(0, 0, canvas.width, canvas.height);
    const scale = zoom * Math.min(canvas.width / psd.width, canvas.height / psd.height);
    ctx.translate((canvas.width - psd.width * scale) / 2 + x, (canvas.height - psd.height * scale) / 2 + y);
    ctx.scale(scale, scale);
    paint(roots);
    const target = hover ?? selected;
    if (target) {
      const items = [...parents.keys()].filter((l) => l.canvas && related(l, target));
      if (!items.length) return;
      const left = Math.min(...items.map((l) => l.left ?? 0));
      const top = Math.min(...items.map((l) => l.top ?? 0));
      ctx.strokeStyle = "#87e8d0";
      ctx.lineWidth = 2 / scale;
      ctx.strokeRect(
        left,
        top,
        Math.max(...items.map((l) => l.right ?? 0)) - left,
        Math.max(...items.map((l) => l.bottom ?? 0)) - top,
      );
    }
  }
  let soloButton: HTMLButtonElement | undefined;
  function tree(layers: Layer[], root: HTMLElement, parent?: Layer) {
    for (const layer of [...layers].reverse()) {
      parents.set(layer, parent);
      const name = layer.name || "Untitled";
      const row = document.createElement("div");
      row.className = "layer";
      const check = document.createElement("input");
      check.type = "checkbox";
      check.ariaLabel = "Show " + name;
      check.checked =
        !layer.hidden &&
        !/^(Outfit_|Expressions$)|closed|blush_overlay|mouth_alt|eye_fx|emote_fx/i.test(name);
      if (check.checked) visible.add(layer);
      check.onchange = () => {
        if (check.checked) visible.add(layer);
        else visible.delete(layer);
        draw();
      };
      const label = document.createElement("button");
      label.textContent = name;
      label.onclick = () => {
        selected = selected === layer ? undefined : layer;
        draw();
      };
      row.onmouseenter = () => {
        hover = layer;
        draw();
      };
      row.onmouseleave = () => {
        hover = undefined;
        draw();
      };
      const button = document.createElement("button");
      button.textContent = "Solo";
      button.onclick = () => {
        if (soloButton) soloButton.textContent = "Solo";
        solo = solo === layer ? undefined : layer;
        soloButton = button;
        if (solo) button.textContent = "Unsolo";
        draw();
      };
      row.append(check, label, button);
      root.append(row);
      if (layer.children) {
        const details = document.createElement("details");
        const summary = document.createElement("summary");
        summary.textContent = layer.children.length + " items";
        details.append(summary);
        details.open = check.checked;
        root.append(details);
        tree(layer.children, details, layer);
      } else if (layer.canvas) count++;
    }
  }
  tree(roots, panel.querySelector("#layers")!);
  if (!count) throw Error("ag-psd found no raster layers.");
  panel.querySelector(".report")!.textContent =
    "ag-psd · " + psd.width + " × " + psd.height + " · " + count + " layers";
  const checker = panel.querySelector<HTMLInputElement>("#checker")!;
  checker.onchange = () => canvas.classList.toggle("checker", checker.checked);
  canvas.classList.toggle("checker", checker.checked);
  panel.querySelector<HTMLButtonElement>("#fit")!.onclick = () => {
    zoom = 1;
    x = y = 0;
    draw();
  };
  canvas.onwheel = (e) => {
    e.preventDefault();
    const next = Math.max(0.1, Math.min(20, zoom * Math.exp(-e.deltaY * 0.001)));
    x += (e.offsetX * devicePixelRatio - canvas.width / 2 - x) * (1 - next / zoom);
    y += (e.offsetY * devicePixelRatio - canvas.height / 2 - y) * (1 - next / zoom);
    zoom = next;
    draw();
  };
  canvas.onpointerdown = (e) => canvas.setPointerCapture(e.pointerId);
  canvas.onpointermove = (e) => {
    if (!canvas.hasPointerCapture(e.pointerId)) return;
    x += e.movementX * devicePixelRatio;
    y += e.movementY * devicePixelRatio;
    draw();
  };
  function resize() {
    canvas.width = canvas.clientWidth * devicePixelRatio;
    canvas.height = canvas.clientHeight * devicePixelRatio;
    draw();
  }
  const observer = new ResizeObserver(resize);
  observer.observe(stage);
  signal.addEventListener("abort", () => observer.disconnect(), { once: true });
  resize();
  return canvas;
}
