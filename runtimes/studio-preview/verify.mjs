import { readFileSync } from "node:fs";
import { fileURLToPath } from "node:url";
import { initializeCanvas, readPsd } from "ag-psd";

const root =
  process.argv[2] ??
  fileURLToPath(new URL("../../workspace/tasks/gemini_chan_4pass_demo/exports", import.meta.url));
const stem = "gemini_chan_live2d";
initializeCanvas(
  () => {
    throw Error("Unexpected canvas");
  },
  (width, height) => ({ width, height, data: new Uint8ClampedArray(width * height * 4) }),
);
try {
  const psd = readPsd(readFileSync(root + "/" + stem + ".psd"), {
    skipLayerImageData: false,
    useImageData: true,
  });
  let buffers = 0;
  function walk(layers) {
    for (const layer of layers) {
      if (layer.children) {
        console.log("Folder", layer.name);
        walk(layer.children);
      } else if (layer.imageData?.data.some(Boolean)) buffers++;
      else throw Error("Empty layer: " + layer.name);
    }
  }
  walk(psd.children);
  if (!buffers) throw Error("No decoded pixels");
  console.log("Nonempty layer buffers", buffers);
} catch (error) {
  console.error(error.stack);
  process.exitCode = 1;
}

for (const version of ["43", "42", "41"]) {
  const warn = console.warn;
  console.warn = (...args) => {
    warn(...args, new Error().stack);
    process.exitCode = 1;
  };
  try {
    const runtime = await import("@esotericsoftware/spine-player-" + version);
    const file = root + "/spine" + version + "/" + stem;
    const atlas = new runtime.TextureAtlas(readFileSync(file + ".atlas", "utf8"));
    for (const page of atlas.pages) {
      const png = readFileSync(root + "/spine" + version + "/" + page.name);
      const width = png.readUInt32BE(16),
        height = png.readUInt32BE(20);
      if (width !== page.width || height !== page.height) throw Error("Atlas dimensions mismatch");
      page.setTexture(new runtime.FakeTexture({ width, height }));
    }
    const parser = new runtime.SkeletonJson(new runtime.AtlasAttachmentLoader(atlas));
    const data = parser.readSkeletonData(readFileSync(file + ".json", "utf8"));
    console.log(
      "Spine",
      version,
      data.version,
      atlas.regions.length,
      "regions",
      data.bones.length,
      "bones",
      data.skins.length,
      "skins",
      data.animations.length,
      "animations",
    );
  } catch (error) {
    console.error(version, error.stack);
    process.exitCode = 1;
  } finally {
    console.warn = warn;
  }
}
