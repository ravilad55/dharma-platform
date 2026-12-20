// What the emulator talks to. /auth/* goes to the real Dharma.Api (session rules are the backend's own). Catalogue, cart, addresses and
// orders need MySQL, so they are answered here: shapes as in the API contracts, orders with the real idempotency rule (same key, same order).
// Faults are switched on with /__...; nothing secret is logged.
import http from "node:http"; import fs from "node:fs";
const REAL = { host: "127.0.0.1", port: 5095 }; let faults = [], lose = null, last = null; const dead = new Set(); let lines = []; const orders = [], byKey = {};
const cat = { id: "c1", name: "Diyas", description: null, sortOrder: 1 };
const products = [["p1", "Brass Diya Set", 399], ["p2", "Sandalwood Incense", 199]].map(([id, name, price]) => ({ id, name, shortDescription: "For daily pooja.", price, currency: "INR", imageUrl: null, category: cat, isAvailable: true, shopName: "Dharma Store" }));
const address = { id: "a1", label: "Home", contactName: "Asha", contactPhone: "+910000000000", addressLine1: "12 Temple Road", addressLine2: null, city: "Pune", state: "Maharashtra", postalCode: "411001", country: "IN", isDefault: true, createdAtUtc: "2026-12-20T09:30:00Z", updatedAtUtc: "2026-12-20T09:30:00Z" };
const cart = () => { const items = lines.map((l) => { const p = products.find((x) => x.id === l.p), t = p.price * l.q; return { id: "l-" + l.p, productId: l.p, name: p.name, imageUrl: null, quantity: l.q, unitPrice: p.price, subtotal: t, available: true, priceChanged: false, currentUnitPrice: p.price, unitPriceDifference: 0, currentSubtotal: t }; }), t = items.reduce((a, i) => a + i.subtotal, 0);
  return { id: "c", shopId: lines.length ? "s" : null, shopName: lines.length ? "Dharma Store" : null, currency: "INR", items, subtotal: t, deliveryCharge: 0, serviceCharge: 0, total: t, itemCount: items.reduce((a, i) => a + i.quantity, 0), hasPriceChanges: false, currentSubtotal: t, currentTotal: t }; };
const real = (method, url, headers, body) => new Promise((ok, no) => { const r = http.request({ ...REAL, method, path: url, headers: { ...headers, host: "127.0.0.1:5095" } }, (a) => { const d = []; a.on("data", (x) => d.push(x)); a.on("end", () => ok({ status: a.statusCode, headers: a.headers, body: Buffer.concat(d) })); }); r.on("error", no); r.end(body); });
function shop(m, p, u, body, key) {
  if (p === "/product-categories") return [200, [cat]];
  if (p === "/products") return [200, { items: products, page: 1, pageSize: 20, totalCount: 2, totalPages: 1 }];
  const one = /^\/products\/([^/]+)$/.exec(p); if (one) { const x = products.find((y) => y.id === one[1]); return x ? [200, { ...x, description: x.shortDescription }] : [404, { title: "x" }]; }
  if (p === "/addresses") return [200, [address]];
  if (p === "/cart/items" && m === "POST") { const l = lines.find((x) => x.p === body.productId); l ? (l.q += body.quantity) : lines.push({ p: body.productId, q: body.quantity }); return [200, cart()]; }
  if (p === "/cart") return [200, cart()];
  if (p === "/orders" && m === "POST") { if (!byKey[key]) { const c = cart(); if (!c.items.length) return [409, { title: "x", code: "cart_empty" }]; const n = orders.length + 1, o = { id: "00000000-0000-4000-8000-00000000000" + n, orderNumber: "DRM-TEST-" + n, status: 1, subtotal: c.subtotal, deliveryFee: 0, serviceCharge: 0, total: c.total, currency: "INR", createdAtUtc: new Date().toISOString() }; orders.push({ ...o, deliveryCharge: 0, updatedAtUtc: o.createdAtUtc, address, items: c.items.map((i) => ({ productId: i.productId, productName: i.name, sku: i.productId, quantity: i.quantity, unitPrice: i.unitPrice, taxAmount: 0, discountAmount: 0, lineTotal: i.subtotal, currency: "INR" })) }); byKey[key] = o; lines = []; } return [201, byKey[key]]; }
  if (p === "/orders") return [200, { items: [...orders].reverse().map(({ items, address, updatedAtUtc, ...x }) => x), page: 1, pageSize: 20, totalCount: orders.length }];
  const o = /^\/orders\/([^/]+)$/.exec(p); if (o) { const x = orders.find((y) => y.id === o[1]); return x ? [200, x] : [404, { title: "x" }]; }
  return [404, { title: "not stubbed" }];
}
http.createServer((q, s) => {
  const u = new URL(q.url, "http://x"), g = (k) => u.searchParams.get(k);
  if (u.pathname.startsWith("/__")) return (async () => { const c = u.pathname.slice(3); let out = "ok";
    if (c === "fault") faults.push({ m: g("m"), kind: g("kind"), n: +(g("n") ?? 1e9) }); if (c === "ok") { faults = []; lose = null; } if (c === "lose") lose = g("m");
    if (c === "expire" && last) dead.add(last.accessToken);
    if (c === "revoke") out = String((await real("POST", "/api/v1/auth/logout", { authorization: "Bearer " + last.accessToken, "content-type": "application/json" }, JSON.stringify({ sessionId: last.sessionId, allSessions: false }))).status);
    if (c === "me") out = String((await real("GET", "/api/v1/auth/me", { authorization: "Bearer " + last.accessToken })).status);
    if (c === "orders") out = String(orders.length); s.end(out); })();
  const p = u.pathname.replace("/api/v1", ""), name = q.method + " " + p, d = []; q.on("data", (x) => d.push(x)); q.on("end", async () => {
    const raw = Buffer.concat(d), key = q.headers["idempotency-key"], write = (r) => fs.appendFileSync("server.log", `${new Date().toISOString()} ${r} ${name}${key ? " key=" + key : ""}\n`);
    const f = faults.find((x) => name.startsWith(x.m) && x.n > 0);
    if (f) { f.n--; write("FAULT-" + f.kind); if (f.kind === "drop") return q.socket.destroy(); if (f.kind === "hang") return; s.writeHead(+f.kind, { "content-type": "text/html" }); return s.end("<html>unavailable</html>"); }
    const bearer = (q.headers.authorization ?? "").replace("Bearer ", "");
    if (dead.has(bearer)) { write("401"); s.writeHead(401); return s.end(); } // what the API answers to an expired access token: no body
    let status, headers = { "content-type": "application/json" }, body;
    try {
      if (p.startsWith("/auth/")) { const a = await real(q.method, q.url, q.headers, raw); ({ status, headers, body } = a); if (status === 200 && /refresh|verify/.test(p)) last = JSON.parse(body); }
      else { if (!p.startsWith("/product")) status = (await real("GET", "/api/v1/auth/me", { authorization: q.headers.authorization ?? "" })).status;
        if (status === 401) body = ""; else { let b; [status, b] = shop(q.method, p, u, raw.length ? JSON.parse(raw) : null, key); body = JSON.stringify(b); } }
    } catch { write("API-DOWN"); return q.socket.destroy(); }
    if (lose && name.startsWith(lose)) { lose = null; write(status + "-ANSWER-LOST"); return q.socket.destroy(); }
    write(status); delete headers["transfer-encoding"]; s.writeHead(status, headers); s.end(body); }); }).listen(5097, "127.0.0.1");
