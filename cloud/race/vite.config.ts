import { defineConfig } from "vite";
import { readFileSync, writeFileSync } from "node:fs";

const out = "../web/race";
export default defineConfig({
  base: "/race/",
  build: {
    rollupOptions: { input: "desk.html" },
    outDir: out,
    emptyOutDir: true,
    assetsInlineLimit: 0,
  },
  plugins: [
    {
      name: "offline-shell",
      closeBundle() {
        const page = readFileSync(out + "/desk.html", "utf8");
        const files = [
          "/race/desk",
          "/session.js",
          "/race/app.webmanifest",
          "/race/icon.png",
          ...Array.from(
            page.matchAll(/(?:href|src)="(\/race\/assets\/[^"]+)"/g),
            (m) => m[1],
          ),
        ];
        writeFileSync(
          out + "/worker.js",
          "const files=" +
            JSON.stringify(files) +
            ";\n" +
            readFileSync("worker.js", "utf8"),
        );
      },
    },
  ],
});
