// Himnario MEIC – funcionamiento sin internet.
// Siempre intenta traer la versión más nueva. Si no hay internet, usa la guardada.
// Si la señal es mala y la versión nueva no llega en 3 segundos, abre la guardada
// y termina de bajar la nueva por detrás (se verá la próxima vez que se abra).
const CACHE = 'himnario-meic-v1';
const ESPERA = 3000; // milisegundos
const FILES = ['./', './index.html', './manifest.webmanifest', './icon-192.png', './icon-512.png', './icon-maskable-512.png', './apple-touch-icon.png'];

self.addEventListener('install', e => {
  e.waitUntil(caches.open(CACHE).then(c => c.addAll(FILES)).then(() => self.skipWaiting()));
});

self.addEventListener('activate', e => {
  e.waitUntil(caches.keys().then(k => Promise.all(k.filter(x => x !== CACHE).map(x => caches.delete(x)))).then(() => self.clients.claim()));
});

self.addEventListener('fetch', e => {
  const r = e.request;
  if (r.method !== 'GET' || new URL(r.url).origin !== location.origin) return;
  const nav = r.mode === 'navigate';
  const key = nav ? './index.html' : r;

  // 1) Pedir la versión nueva y, si llega bien, guardarla.
  const red = fetch(r, { cache: 'no-cache' }).then(res => {
    if (res.ok) { const cp = res.clone(); caches.open(CACHE).then(c => c.put(key, cp)); }
    return res;
  });
  // 2) La versión guardada en el equipo.
  const guardada = () => caches.match(key, { ignoreSearch: true }).then(m => m || (nav ? caches.match('./index.html') : undefined));

  e.respondWith(new Promise(resolve => {
    let listo = false;
    const fin = res => { if (!listo && res) { listo = true; resolve(res); } };
    // Señal mala: pasados 3 s, mostrar lo guardado (si existe) mientras sigue bajando lo nuevo.
    const t = setTimeout(() => guardada().then(fin), ESPERA);
    // Si GitHub responde con error (404, 503…), mejor abrir la copia guardada.
    red.then(res => { clearTimeout(t); if (res.ok || !nav) fin(res); else guardada().then(m => fin(m || res)); })
       .catch(() => { clearTimeout(t); guardada().then(m => fin(m || Response.error())); });
  }));
  // Mantener vivo el trabajador hasta que termine de guardar la versión nueva.
  e.waitUntil(red.catch(() => {}));
});
