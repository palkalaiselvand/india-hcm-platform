// App-shell cache; API responses are never cached (tenant data).
const CACHE = "india-hcm-v1";
self.addEventListener("install", (e) => {
  e.waitUntil(caches.open(CACHE).then((c) => c.addAll(["/", "/manifest.json", "/icon.svg"])));
  self.skipWaiting();
});
self.addEventListener("fetch", (e) => {
  const url = new URL(e.request.url);
  if (url.pathname.startsWith("/api/")) return; // network only for data
  e.respondWith(fetch(e.request).catch(() => caches.match(e.request)));
});
