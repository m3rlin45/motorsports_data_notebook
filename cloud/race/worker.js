// The build prepends the complete list of public assets. One cache per revision.
const cacheName = "race-shell-" + files.join(",");
self.addEventListener("install", (event) => {
  event.waitUntil(
    caches
      .open(cacheName)
      .then((cache) =>
        cache.addAll(files.map((f) => new Request(f, { cache: "reload" }))),
      ),
  );
});
self.addEventListener("activate", (event) => {
  event.waitUntil(
    caches
      .keys()
      .then((keys) =>
        Promise.all(
          keys
            .filter((k) => k.startsWith("race-shell-") && k !== cacheName)
            .map((k) => caches.delete(k)),
        ),
      ),
  );
});
self.addEventListener("fetch", (event) => {
  const url = new URL(event.request.url);
  if (
    event.request.method === "GET" &&
    url.origin === location.origin &&
    files.includes(url.pathname) &&
    !url.search
  ) {
    event.respondWith(
      caches
        .open(cacheName)
        .then(
          async (cache) =>
            (await cache.match(event.request)) ?? fetch(event.request),
        ),
    );
  }
});

// A wake-up carries no data. The session-checked outbox supplies all details.
self.addEventListener("push", (event) => {
  event.waitUntil(
    self.registration.showNotification("Race day", {
      body: "Open Unsaved changes to review a sync conflict.",
      tag: "race-conflict",
      icon: "/race/icon.png",
    }),
  );
});
self.addEventListener("notificationclick", (event) => {
  event.notification.close();
  event.waitUntil(self.clients.openWindow("/race/desk#outbox"));
});
