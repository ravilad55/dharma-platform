// Creates every record of the validation through the two real APIs. No SQL.
import { ADMIN, CUSTOMER, call, key, ok, phones, recipients, save, signIn } from "./lib.mjs";
const people = {};
for (const [k, name] of [["owner1", "Owner One"], ["owner2", "Owner Two"], ["owner3", "Owner Three"], ["customer1", "Cust One"], ["customer2", "Cust Two"]]) people[k] = await signIn(CUSTOMER, phones[k], name);
const admin = await signIn(ADMIN, phones.admin);
for (const k of ["owner1", "owner2", "owner3"]) {
  const user = await ok(ADMIN, "GET", `/admin/users/${people[k].id}`, admin.token);
  await call(ADMIN, "PUT", `/admin/users/${people[k].id}/roles/POOJA_SHOP`, admin.token, undefined, { "If-Match": user.headers.get("etag") });
}
let created = await call(ADMIN, "POST", "/admin/product-categories", admin.token, { name: "Diyas", slug: "diyas", description: "E2E", displayOrder: 1, sortOrder: 1, isActive: true });
if (created.status >= 300) throw new Error(created.status + created.text);
const category = created.json;
const shops = {}, products = {};
for (const [k, name] of [["owner1", "E2E Lotus Shop"], ["owner2", "E2E Marigold Shop"], ["owner3", "E2E Transfer Shop"]]) {
  const known = (await ok(ADMIN, "GET", `/admin/shops?search=${encodeURIComponent(name)}`, admin.token)).json.items[0];
  const shop = known ? await ok(ADMIN, "GET", `/admin/shops/${known.id}`, admin.token) : await ok(ADMIN, "POST", "/admin/shops", admin.token, { name, operatedBy: "partner", ownerUserId: people[k].id, city: "Pune" });
  if (!known) await ok(ADMIN, "POST", `/admin/shops/${shop.json.id}/activate`, admin.token, undefined, { "If-Match": shop.headers.get("etag") });
  shops[k] = { id: shop.json.id, name };
  const owner = await signIn(ADMIN, phones[k]);
  people[k].token = owner.token;
  products[k] = [];
  for (const [pn, price] of [["Brass diya", 249.5], ["Camphor 100 g", 120], ["Incense sticks", 33.33]]) {
    const p = (await ok(ADMIN, "POST", "/admin/products", admin.token, { categoryId: category.id, name: `${pn} ${name.split(" ")[1]}`, description: "E2E", sku: `E2E-${k}-${pn.slice(0, 3)}`.toUpperCase(), price, isAvailable: true, shopId: shop.json.id, isActive: true }));
    let v = p.headers.get("etag");
    if (p.json.approvalStatus !== "approved") v = (await ok(ADMIN, "POST", `/admin/products/${p.json.id}/approve`, admin.token, undefined, { "If-Match": v })).headers.get("etag");
    await ok(ADMIN, "POST", `/partner/shops/${shop.json.id}/inventory/${p.json.id}/opening-stock`, owner.token, { unit: "piece", quantity: 500, lowStockThreshold: 5, note: null }, key());
    products[k].push({ id: p.json.id, price });
  }
}
const addresses = [];
for (const [i, c] of [people.customer1, people.customer2].entries()) addresses.push((await ok(CUSTOMER, "POST", "/addresses", c.token, { label: "Home", ...recipients[i], country: "IN", latitude: null, longitude: null, isDefault: true })).json.id);
const orders = [];
async function order(shopKey, i) {
  const who = i % 2, c = [people.customer1, people.customer2][who], lines = products[shopKey].slice(0, (i % 3) + 1).map((p, n) => ({ productId: p.id, quantity: n + 1, price: p.price }));
  for (const l of lines) await ok(CUSTOMER, "POST", "/cart/items", c.token, { productId: l.productId, quantity: l.quantity });
  const o = (await ok(CUSTOMER, "POST", "/orders", c.token, { addressId: addresses[who] }, key())).json;
  orders.push({ id: o.id, number: o.orderNumber, shop: shopKey, recipient: who, createdAt: o.createdAtUtc, created: o, lines });
}
for (let i = 0; i < 24; i++) await order("owner1", i);
for (let i = 0; i < 4; i++) await order("owner2", i);
for (let i = 0; i < 2; i++) await order("owner3", i);
// Other statuses, reached only through the staff actions. Delivered is left to the checks.
const steps = ["confirm", "start-processing", "ready", "dispatch"];
async function advance(o, n, cancel) {
  const base = `/partner/shops/${shops[o.shop].id}/orders/${o.id}`;
  for (const s of [...steps.slice(0, n), ...(cancel ? ["cancel"] : [])]) {
    const d = await ok(ADMIN, "GET", base, people[o.shop].token);
    await ok(ADMIN, "POST", `${base}/${s}`, people[o.shop].token, s === "cancel" ? { reason: "out_of_stock", note: null } : undefined, { ...key(), "If-Match": d.headers.get("etag") });
  }
  o.status = cancel ? 7 : n + 1;
}
const lotus = orders.filter((o) => o.shop === "owner1");
for (const o of orders) o.status = 1;
for (const [i, n, c] of [[0, 0], [1, 1], [2, 2], [3, 3], [4, 0, true], ...Array.from({ length: 14 }, (_, k) => [6 + k, 4])]) await advance(lotus[i], n, c);
await advance(orders.find((o) => o.shop === "owner2"), 4);
await advance(orders.find((o) => o.shop === "owner3"), 4);
save({ shops, products, orders, users: Object.fromEntries(Object.entries(people).map(([k, v]) => [k, v.id])) });
const counts = {};
for (const o of orders) counts[o.status] = (counts[o.status] ?? 0) + 1;
console.log("orders", orders.length, "by status", counts, "first", orders[0].createdAt, "last", orders.at(-1).createdAt);
console.log("sample", JSON.stringify(orders[2].created));
