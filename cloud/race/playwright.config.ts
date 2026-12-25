import { defineConfig } from "@playwright/test";
export default defineConfig({
  webServer: {
    command: "node fixture.mjs",
    port: 4197,
    reuseExistingServer: false,
  },
  use: {
    launchOptions: { executablePath: process.env.RACE_BROWSER },
    baseURL: "http://127.0.0.1:4197",
  },
  projects: [
    { name: "desktop", use: { viewport: { width: 1440, height: 900 } } },
    {
      name: "phone",
      use: {
        viewport: { width: 390, height: 844 },
        isMobile: true,
        hasTouch: true,
      },
    },
  ],
});
