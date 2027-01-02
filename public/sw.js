// Only the static offline screen and its icon are cached. The application, APIs,
// documents and writes always go to the network, with no background sync.
const SHELL = "neststay-offline-v1";
self.addEventListener("install", event => {
  event.waitUntil((async () => {
    const cache = await caches.open(SHELL);
    await cache.addAll(["/offline.html", "/neststay-192.png"].map(path =>
      new Request(path, { cache: "reload", credentials: "omit", redirect: "error" })));
    await self.skipWaiting();
  })());
});
self.addEventListener("activate", event => {
  event.waitUntil((async () => {
    for (const name of await caches.keys()) {
      if (name.startsWith("neststay-offline-") && name !== SHELL) await caches.delete(name);
    }
    await self.clients.claim();
  })());
});
self.addEventListener("fetch", event => {
  const request = event.request;
  const url = new URL(request.url);
  if (request.method !== "GET" || url.origin !== self.location.origin || request.headers.has("authorization")) return;
  const navigation = request.mode === "navigate" && (url.pathname === "/" || url.pathname === "/index.html");
  if (navigation || url.pathname === "/neststay-192.png") {
    event.respondWith(fetch(request).catch(async () =>
      (await caches.open(SHELL)).match(navigation ? "/offline.html" : "/neststay-192.png")));
  }
});
self.addEventListener("push", event => {
  event.waitUntil(self.registration.showNotification("NestStay", {
    body: "Open NestStay to see your updates.", icon: "/neststay-192.png", tag: "neststay-updates"
  }));
});
self.addEventListener("notificationclick", event => {
  event.notification.close();
  event.waitUntil((async () => {
    const tabs = await self.clients.matchAll({ type: "window" });
    const app = tabs.find(tab => new URL(tab.url).pathname === "/" && !new URL(tab.url).hash);
    if (app) { await app.focus(); app.postMessage("neststay:updates"); }
    else await self.clients.openWindow("/");
  })());
});
