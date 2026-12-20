import * as v41 from "@esotericsoftware/spine-player-41";
import * as v42 from "@esotericsoftware/spine-player-42";
import * as v43 from "@esotericsoftware/spine-player-43";
export { previewPsd } from "./psd";
export { previewCubism } from "./cubism";

const players = { spine41: v41, spine42: v42, spine43: v43 };
type Player = v41.SpinePlayer | v42.SpinePlayer | v43.SpinePlayer;

export async function previewSpine(
  stage: HTMLElement,
  panel: HTMLElement,
  signal: AbortSignal,
  switchDialect: (value: string) => void,
  dialect: string,
) {
  const request = async (path: string) => {
    const response = await fetch("/export/spine/" + path, { signal, cache: "no-store" });
    if (!response.ok) throw Error(path + ": HTTP " + response.status);
    return response;
  };
  const manifest = await (
    await request("manifest" + (dialect ? "?dialect=" + encodeURIComponent(dialect) : ""))
  ).json();
  const select = panel.querySelector<HTMLSelectElement>("#dialect")!;
  for (const name of new Set<string>([...manifest.availableDialects, manifest.activeDialect]))
    if (name) select.add(new Option(name, name));
  select.value = manifest.activeDialect;
  select.onchange = () => switchDialect(select.value);
  const report = panel.querySelector(".report")!;
  if (!manifest.available) throw Error("Open a Spine JSON file with its atlas and page image.");
  const json = await (await request("skeleton.json")).json();
  const version = json.skeleton?.spine ?? "";
  const key = "spine" + version.split(".").slice(0, 2).join("");
  const runtime = players[key as keyof typeof players];
  if (!runtime) {
    const atlas = new v41.TextureAtlas(await (await request("skeleton.atlas")).text());
    if (!atlas.regions.length || !json.bones?.length) throw Error("No atlas regions or skeleton bones.");
    report.textContent =
      "No matching player for Spine " +
      (version || "unknown") +
      ". JSON and atlas structure only: " +
      json.bones.length +
      " bones, " +
      atlas.pages.length +
      " pages, " +
      atlas.regions.length +
      " regions. Playback unavailable.";
    panel.querySelector<HTMLElement>(".playback")!.hidden = true;
    return;
  }
  signal.throwIfAborted();
  const debug = {
    bones: false,
    regions: false,
    meshes: false,
    hulls: false,
    bounds: false,
    paths: false,
    clipping: false,
    points: false,
  };
  for (const box of panel.querySelectorAll<HTMLInputElement>("[data-debug]"))
    box.onchange = () => {
      debug[box.dataset.debug as keyof typeof debug] = box.checked;
    };

  return new Promise<HTMLCanvasElement>((resolve, reject) => {
    let player: Player | undefined;
    let frames = 0,
      loaded = false;
    const timeout = setTimeout(() => fail("Timed out waiting for Spine Player to render."), 30000);
    function fail(message: string) {
      clearTimeout(timeout);
      report.textContent = message;
      report.classList.add("bad");
      console.error("Spine Player", message);
      reject(Error(message));
    }
    signal.addEventListener(
      "abort",
      () => {
        clearTimeout(timeout);
        reject(signal.reason);
        player?.dispose();
      },
      { once: true },
    );
    const jsonUrl = "/export/spine/skeleton.json";
    const config = {
      jsonUrl,
      skeleton: jsonUrl,
      atlas: "/export/spine/skeleton.atlas",
      atlasUrl: "/export/spine/skeleton.atlas",
      skin: json.skins?.[0]?.name,
      animation: Object.keys(json.animations ?? {})[0],
      viewport: { transitionTime: 0 },
      premultipliedAlpha: false,
      preserveDrawingBuffer: true,
      alpha: false,
      backgroundColor: "#141624",
      showControls: true,
      showLoading: false,
      debug,
      success(p: Player) {
        if (signal.aborted) return;
        const skeleton = p.skeleton!;
        const data = skeleton.data;
        report.textContent =
          "Spine Player loaded " +
          data.version +
          " · " +
          data.bones.length +
          " bones · " +
          data.slots.length +
          " slots";
        const skin = panel.querySelector<HTMLSelectElement>("#spineSkin")!;
        const animation = panel.querySelector<HTMLSelectElement>("#animation")!;
        for (const item of data.skins) skin.add(new Option(item.name, item.name));
        for (const item of data.animations) animation.add(new Option(item.name, item.name));
        skin.onchange = () => {
          if ("setupPoseSlots" in skeleton) {
            skeleton.setSkin(skin.value);
            skeleton.setupPoseSlots();
          } else {
            skeleton.setSkinByName(skin.value);
            skeleton.setSlotsToSetupPose();
          }
        };
        animation.onchange = () => {
          p.setAnimation(animation.value, true);
          p.play();
        };
        loaded = true;
      },
      draw(p: Player) {
        if (loaded && ++frames === 3) {
          clearTimeout(timeout);
          resolve(p.canvas!);
        }
      },
      error(_: Player, message: string) {
        if (!signal.aborted) fail(message);
      },
    };
    try {
      player = new runtime.SpinePlayer(stage, config);
    } catch (error) {
      clearTimeout(timeout);
      reject(error);
    }
  });
}
