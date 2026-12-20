import http from "node:http";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const repoRoot = path.resolve(__dirname, "..", "..");
const port = Number(process.env.PORT || 4173);
const preferredEbone = path.join(repoRoot, "workspace", "tasks", "gemini_chan_4pass_demo", "exports", "gemini_chan_live2d.ebone");
const fallbackEbone = path.join(repoRoot, "workspace", "tasks", "gemini_chan", "exports", "gemini_chan.ebone");
const ebonePath = process.env.EBONE_FILE || (fs.existsSync(preferredEbone) ? preferredEbone : fallbackEbone);

const MIME = {
  ".html": "text/html; charset=utf-8",
  ".js": "text/javascript; charset=utf-8",
  ".mjs": "text/javascript; charset=utf-8",
  ".css": "text/css; charset=utf-8",
  ".json": "application/json; charset=utf-8",
  ".png": "image/png",
  ".webp": "image/webp",
  ".svg": "image/svg+xml",
  ".ebone": "application/octet-stream",
};

const server = http.createServer((req, res) => {
  const urlPath = (req.url || "/").split("?")[0];

  if (urlPath === "/" || urlPath === "/index.html") {
    serveFile(path.join(__dirname, "demo", "index.html"), res);
    return;
  }

  if (urlPath === "/character.ebone") {
    serveFile(ebonePath, res);
    return;
  }

  const safeRel = path.normalize(urlPath).replace(/^([/\\])+/, "");
  const fullPath = path.resolve(__dirname, safeRel);
  const relCheck = path.relative(__dirname, fullPath);
  if (relCheck === ".." || relCheck.startsWith(`..${path.sep}`) || path.isAbsolute(relCheck)) {
    res.writeHead(403);
    res.end("Forbidden");
    return;
  }

  serveFile(fullPath, res);
});

function serveFile(filePath, res) {
  fs.readFile(filePath, (err, data) => {
    if (err) {
      res.writeHead(404, { "Content-Type": "text/plain; charset=utf-8" });
      res.end(`Not found: ${path.basename(filePath)}`);
      return;
    }
    const ext = path.extname(filePath).toLowerCase();
    res.writeHead(200, {
      "Content-Type": MIME[ext] || "application/octet-stream",
      "Cache-Control": "no-store",
    });
    res.end(data);
  });
}

server.listen(port, "127.0.0.1", () => {
  console.log(`EgoBone WebGL2 demo running at http://127.0.0.1:${port}/`);
  console.log(`Serving .ebone package: ${ebonePath}`);
});
