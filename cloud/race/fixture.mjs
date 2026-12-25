// Serve the Hosting build on loopback only. Playwright supplies each tab's API.
import { createServer } from "node:http";
import { readFile } from "node:fs/promises";
import { extname } from "node:path";
import { fileURLToPath } from "node:url";
const web = fileURLToPath(new URL("../web/", import.meta.url));
const rules = JSON.parse(
  await readFile(new URL("../firebase.json", import.meta.url), "utf8"),
).hosting[0].headers;
const types = {
  ".html": "text/html",
  ".js": "text/javascript",
  ".css": "text/css",
  ".webmanifest": "application/manifest+json",
  ".svg": "image/svg+xml",
  ".ico": "image/x-icon",
  ".png": "image/png",
};
createServer(async (req, res) => {
  try {
    const path = new URL(req.url, "http://localhost").pathname;
    if (
      !/^\/(?:race\/.*|(?:session|app|upload)\.js|app\.css|logo\.svg|favicon\.ico)?$/.test(
        path,
      )
    )
      throw Error();
    const file =
      path === "/"
        ? "/index.html"
        : path === "/race/desk"
          ? path + ".html"
          : path;
    const data = await readFile(web + file);
    for (const rule of rules) {
      if (
        rule.source === "**" ||
        rule.source === path ||
        (rule.source.startsWith("**/") && /\.(js|css)$/.test(file))
      ) {
        for (const { key, value } of rule.headers) res.setHeader(key, value);
      }
    }
    res.setHeader("Content-Type", types[extname(file)]);
    res.end(data);
  } catch {
    res.writeHead(404);
    res.end();
  }
}).listen(4197, "127.0.0.1");
