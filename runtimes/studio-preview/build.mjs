import { build } from "esbuild";
import { copyFile } from "node:fs/promises";
const outdir = "../web/demo/vendor";
await build({
  entryPoints: ["studio-preview.ts"],
  outdir,
  bundle: true,
  format: "esm",
  target: "es2022",
  minify: true,
  legalComments: "inline",
  logLevel: "info",
});
await copyFile(
  "node_modules/@esotericsoftware/spine-player-43/dist/spine-player.css",
  outdir + "/spine-player.css",
);
