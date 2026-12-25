import { createHash } from "node:crypto";
import { defineConfig } from "vite";
import { copyFileSync, readFileSync, writeFileSync } from "node:fs";

const out = "../web/race";
export default defineConfig({
  base: "/race/",
  build: {
    rollupOptions: {
      input: "main.tsx",
      output: {
        entryFileNames: "assets/home.js",
        assetFileNames: "assets/home[extname]",
      },
    },
    cssCodeSplit: false,
    outDir: out,
    emptyOutDir: true,
    assetsInlineLimit: 0,
  },
  plugins: [
    {
      name: "offline-shell",
      closeBundle() {
        copyFileSync("../web/index.html", out + "/desk.html");
        const files = [
          "/race/desk",
          "/session.js",
          "/app.js",
          "/app.css",
          "/upload.js",
          "/logo.svg",
          "/favicon.ico",
          "/race/app.webmanifest",
          "/race/icon.png",
          "/race/assets/home.js",
          "/race/assets/home.css",
        ];
        const revision = createHash("sha256");
        for (const path of files.slice(1))
          revision.update(readFileSync("../web" + path));
        revision.update(readFileSync(out + "/desk.html"));
        writeFileSync(
          out + "/worker.js",
          `const revision="${revision.digest("hex")}", files=` +
            JSON.stringify(files) +
            ";\n" +
            readFileSync("worker.js", "utf8"),
        );
      },
    },
  ],
});
