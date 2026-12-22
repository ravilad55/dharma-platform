// Reading only: list, filters, counts, details. usage: node read.mjs admin|owner
import { ADMIN, load, ok, call, phones, recipients, signIn } from "./lib.mjs";
import * as ui from "./ui.mjs";
const { check, same } = ui, role = process.argv[2], isAdmin = role === "admin", s = load();
const A = isAdmin ? "administrator" : "shop owner";
const mine = s.orders.filter((o) => isAdmin || o.shop === "owner1");
const newest = [...mine].sort((a, b) => (a.createdAt < b.createdAt ? 1 : -1));
const count = (list, st) => list.filter((o) => o.status === st).length;
const money = (n) => new Intl.NumberFormat("en-IN", { style: "currency", currency: "INR" }).format(n);
const day = (d) => { const x = new Date(Date.now() + d * 864e5 + 5.5 * 36e5); return x.toISOString().slice(0, 10); };
const token = (await signIn(ADMIN, phones[isAdmin ? "admin" : "owner1"])).token;
const base = isAdmin ? "/admin/orders" : `/partner/shops/${s.shops.owner1.id}/orders`;

const u = await ui.open(phones[isAdmin ? "admin" : "owner1"]), { page } = u;
await ui.goOrders(page, isAdmin ? "Orders" : "My shop orders");
let r = await ui.rows(page);
check(A, "list loads with the real number of orders", (await ui.total(page)) === mine.length, `${await ui.range(page)}`);
check(A, "newest first (against the times of creation)", same(r.map((x) => x.number), newest.slice(0, 20).map((o) => o.number)));
check(A, "status of every row is the real one", r.every((x) => x.status === ui.statusNames[s.orders.find((o) => o.number === x.number).status]));
check(A, "first visit sends one list and one summary request", ui.lists(u.traffic).length === 2, ui.lists(u.traffic).length);
if (!isAdmin) {
  check(A, "only orders of the own shop", r.every((x) => x.text.includes("E2E Lotus Shop")));
  check(A, "no shop filter is offered", (await page.getByRole("combobox", { name: "Shop" }).count()) === 0);
}
await ui.shot(page, `${role}-list`);
await page.getByRole("button", { name: /next page/i }).click(); await ui.settled(page);
check(A, "page 2 shows the remaining orders", same((await ui.rows(page)).map((x) => x.number), newest.slice(20).map((o) => o.number)), await ui.range(page));
check(A, "page 2 was asked from the server", u.traffic.some((t) => /page=2&pageSize=20/.test(t.query)));
await page.getByRole("combobox", { name: /rows per page/i }).click(); await page.getByRole("option", { name: "10", exact: true }).click(); await ui.settled(page);
check(A, "page size 10 starts at page 1 again", same((await ui.rows(page)).map((x) => x.number), newest.slice(0, 10).map((o) => o.number)), await ui.range(page));
const size10 = [];
for (let p = 1; ; p++) { size10.push(...(await ui.rows(page)).map((x) => x.number)); const next = page.getByRole("button", { name: /next page/i }); if (await next.isDisabled()) break; await next.click(); await ui.settled(page); }
check(A, "all pages together hold every order once", same(size10, newest.map((o) => o.number)));
await ui.goOrders(page, isAdmin ? "Orders" : "My shop orders");

const target = newest[7];
await ui.apply(page, { search: target.number });
check(A, "search by a whole order number", same((await ui.rows(page)).map((x) => x.number), [target.number]));
await ui.apply(page, { search: target.number.slice(4, 14).toUpperCase() });
check(A, "search by a part, in capitals", (await ui.rows(page)).some((x) => x.number === target.number) && (await ui.total(page)) === 1);
await ui.apply(page, { search: "DRM-nothing" });
check(A, "search without a match", (await ui.total(page)) === 0);
let before = u.traffic.length;
await ui.apply(page, { search: "9811155501" });
check(A, "a phone number as search text is refused and not sent", (await page.getByText(/looks like a phone number/).count()) === 1 && u.traffic.length === before);
await ui.clear(page);
check(A, "clearing restores all orders", (await ui.total(page)) === mine.length && new URL(page.url()).search === "");

for (const st of [1, 2, 3, 4, 5, 6, 7]) {
  await ui.apply(page, { status: ui.statusNames[st] });
  const n = await ui.total(page), shown = n ? await ui.rows(page) : [];
  check(A, `filter by status ${ui.statusNames[st]}`, n === count(mine, st) && shown.every((x) => x.status === ui.statusNames[st]), `${n} of ${count(mine, st)}`);
}
await ui.clear(page);
for (const [f, n, name] of [[{ from: day(0), to: day(0) }, mine.length, "today only"], [{ from: day(1), to: "" }, 0, "from tomorrow"], [{ from: "", to: day(-1) }, 0, "until yesterday"], [{ from: day(-1), to: day(1) }, mine.length, "yesterday to tomorrow"]]) {
  await ui.apply(page, f);
  check(A, `filter by date: ${name}`, (await ui.total(page)) === n, `${await ui.total(page)}; sent ${decodeURIComponent(ui.lists(u.traffic).at(-1).query)}`);
}
before = u.traffic.length;
await ui.apply(page, { from: day(1), to: day(0) });
check(A, "a period that ends before it starts is refused and not sent", (await page.getByText(/end cannot be before the start/).count()) === 1 && u.traffic.length === before);
await ui.clear(page);
if (isAdmin) {
  await ui.apply(page, { shop: "E2E Marigold Shop" });
  check(A, "filter by shop", (await ui.total(page)) === 4 && (await ui.rows(page)).every((x) => x.text.includes("E2E Marigold Shop")));
  const c = await ui.cards(page);
  check(A, "counts follow the shop filter", same(Object.values(c), ["4", "3", "1", "0", "0", "0", "0", "0"]), JSON.stringify(c));
  await ui.clear(page);
}
await ui.apply(page, { search: "DRM-", status: "Confirmed", from: day(0), to: day(0), ...(isAdmin && { shop: "E2E Lotus Shop" }) });
const lotusConfirmed = s.orders.filter((o) => o.shop === "owner1" && o.status === 2);
check(A, "all filters together", same((await ui.rows(page)).map((x) => x.number).sort(), lotusConfirmed.map((o) => o.number).sort()), await ui.range(page));
const query = new URL(page.url()).search;
await ui.openOrder(page, lotusConfirmed[0].number);
check(A, "address of the order holds no filters or customer data", new URL(page.url()).search === "" && ui.leaks(decodeURIComponent(page.url())).length === 0, new URL(page.url()).pathname.replace(/[0-9a-f-]{36}/g, "{id}"));
await ui.back(page);
check(A, "returning from an order keeps the filters", new URL(page.url()).search === query && (await ui.total(page)) === lotusConfirmed.length && (await page.getByLabel("Search by order number").inputValue()) === "DRM-");
await ui.clear(page);

const c = await ui.cards(page), names = ["Total orders", ...Object.values(ui.statusNames)];
const expected = [mine.length, ...[1, 2, 3, 4, 5, 6, 7].map((x) => count(mine, x))].map(String);
const api = (await ok(ADMIN, "GET", `${base}/summary`, token)).json;
check(A, "eight cards with the real counts", same(Object.keys(c), names) && same(Object.values(c), expected), JSON.stringify(c));
check(A, "cards equal the server's summary", same(Object.values(c), [api.totalCount, ...api.statuses.map((x) => x.count)].map(String)));
for (const st of [1, 2, 3, 4, 5, 6, 7]) {
  await page.getByRole("button", { name: new RegExp(`^${ui.statusNames[st]} \\d`) }).click(); await ui.settled(page);
  check(A, `card ${ui.statusNames[st]} filters the list`, (await ui.total(page)) === count(mine, st) && ui.lists(u.traffic).some((t) => t.query.includes(`status=${st}`)), await ui.total(page));
}
await page.getByRole("button", { name: /^Total orders \d/ }).click(); await ui.settled(page);
check(A, "card Total orders shows all again", (await ui.total(page)) === mine.length);

// Details: a pending one with three products, one without the second address line, and one of each later status.
const samples = [mine.find((o) => o.status === 1 && o.lines.length === 3), mine.find((o) => o.status === 1 && o.recipient === 1), ...[2, 3, 4, 5, 7].map((st) => mine.find((o) => o.status === st))];
for (const [i, o] of samples.entries()) {
  await ui.apply(page, { search: o.number }); await ui.openOrder(page, o.number);
  const d = (await ok(ADMIN, "GET", `${base}/${o.id}`, token)).json, who = recipients[o.recipient], problems = [];
  const want = (where, text, value) => { if (!text.includes(value)) problems.push(`${where}: ${value}`); };
  const time = (t) => new Intl.DateTimeFormat("en-IN", { dateStyle: "medium", timeStyle: "short", timeZone: "Asia/Kolkata" }).format(new Date(t));
  const head = await page.locator("header", { has: page.getByRole("heading", { level: 1 }) }).last().textContent();
  want("status", head, ui.statusNames[o.status]);
  const order = await ui.section(page, "Order"); want("number", order, o.number); want("placed", order, time(o.createdAt));
  if (o.status === 1) want("deadline", order, time(d.confirmBeforeUtc)); else if (order.includes("Confirm by")) problems.push("deadline shown after confirmation");
  if (o.status === 1 && Math.abs(new Date(d.confirmBeforeUtc) - new Date(o.createdAt) - 864e5) > 5000) problems.push("deadline is not 24 h");
  const cust = await ui.section(page, "Customer and delivery");
  for (const v of [who.contactName, who.contactPhone, who.addressLine1, who.city, who.state, who.postalCode, "IN"]) want("customer", cust, v);
  if (who.addressLine2) want("customer", cust, who.addressLine2); else if (/null|undefined/.test(cust)) problems.push("missing line shown as text");
  want("shop", await ui.section(page, "Shop"), s.shops[o.shop].name);
  const items = await page.getByRole("table", { name: "Ordered items" }).locator("tbody tr").allTextContents();
  if (items.length !== o.lines.length) problems.push("number of items");
  for (const l of o.lines) if (!items.some((t) => t.endsWith(`${l.quantity}${money(l.price)}${money(Math.round(l.price * l.quantity * 100) / 100)}`))) problems.push(`line ${l.quantity} x ${l.price}`);
  const sum = Math.round(o.lines.reduce((x, l) => x + l.price * l.quantity, 0) * 100) / 100;
  const price = await ui.section(page, "Price"), exp = `PriceSubtotal${money(sum)}Tax${money(0)}Discount${money(0)}Delivery charge${money(0)}Total${money(sum)}`;
  if (price !== exp || o.created.total !== sum) problems.push(`price ${price}`);
  const hist = await page.getByRole("list", { name: "Status changes" }).getByRole("listitem").count();
  if (hist !== d.history.length || hist !== (o.status === 7 ? 2 + (o === s.orders[11] ? 2 : 0) : o.status)) problems.push(`history ${hist}`);
  if (/undefined|null|NaN/.test(await page.locator("main").textContent())) problems.push("technical text on the page");
  check(A, `details of a ${ui.statusNames[o.status]} order (${o.lines.length} products${who.addressLine2 ? "" : ", no second address line"})`, problems.length === 0, problems.join("; "));
  const allowed = { 1: ["Confirm order", "Cancel order"], 2: ["Start processing", "Cancel order"], 3: ["Mark ready", "Cancel order"], 4: ["Dispatch order", "Cancel order"] }[o.status] ?? [];
  check(A, `actions offered in status ${ui.statusNames[o.status]}`, same(await ui.buttons(page), allowed), allowed.join(", ") || "none");
  if (i === 0) await ui.shot(page, `${role}-details`);
  await ui.back(page);
}
const reopened = u.traffic.filter((t) => t.path.endsWith(samples[0].id)).length;
await ui.apply(page, { search: samples[0].number }); await ui.openOrder(page, samples[0].number);
check("privacy", `${A}: opening an order again reads it from the server, not from a cache`, u.traffic.filter((t) => t.path.endsWith(samples[0].id)).length === reopened + 1);
const details = u.traffic.filter((t) => /orders\/[0-9a-f-]{36}$/.test(t.path));
check("privacy", `${A}: every details answer says no-store`, details.length > 6 && details.every((t) => /no-store/.test(t.cacheControl)), [...new Set(details.map((t) => t.cacheControl))].join());
const l = ui.lists(u.traffic);
check("privacy", `${A}: no customer data in ${l.length} list and summary answers`, l.every((t) => ui.leaks(t.body).length === 0));
const fields = new Set(l.filter((t) => !t.path.endsWith("summary")).flatMap((t) => JSON.parse(t.body).items.flatMap(Object.keys)));
check("privacy", `${A}: fields of a list row`, ![...fields].some((f) => /customer|contact|phone|address|delivery/i.test(f)), [...fields].join(", "));
const stored = await page.evaluate(() => JSON.stringify([Object.entries(localStorage), Object.entries(sessionStorage), document.cookie]));
check("privacy", `${A}: browser storage holds neither customer data nor tokens`, ui.leaks(stored).length === 0 && !/eyJ|adm\./.test(stored), `${stored.length} characters`);
check("privacy", `${A}: nothing in the browser console`, u.consoleLines.length === 0, u.consoleLines.slice(0, 3).join(" | "));
check(A, "no unexpected error answers", u.traffic.every((t) => t.status === 200), [...new Set(u.traffic.map((t) => t.status))].join());

if (isAdmin) {
  // In Auckland (UTC+13) all orders were placed on the next day, just after midnight.
  const nz = await ui.open(phones.admin, { timezoneId: "Pacific/Auckland" });
  await ui.goOrders(nz.page);
  await ui.apply(nz.page, { from: "", to: "2026-12-21" }); const a = await ui.total(nz.page);
  await ui.apply(nz.page, { from: "2026-12-22", to: "" }); const b = await ui.total(nz.page);
  check(A, "days follow the browser's time zone (Auckland: all orders on 22 December)", a === 0 && b === mine.length, `until 21st: ${a}, from 22nd: ${b}`);
  // The exact edges of a period, on the API: start included, end excluded.
  const edge = newest[10], iso = encodeURIComponent((await ok(ADMIN, "GET", `${base}/${edge.id}`, token)).json.createdAtUtc);
  const from = (await ok(ADMIN, "GET", `${base}?from=${iso}`, token)).json.totalCount, to = (await ok(ADMIN, "GET", `${base}?to=${iso}`, token)).json.totalCount;
  check(A, "a period in the middle of the orders splits them exactly (API)", from === 11 && to === 19, `${from} + ${to}`);
  const bad = await call(ADMIN, "GET", `${base}?search=${encodeURIComponent("Quillfeather +919811155501")}`, token);
  check("privacy", "an invalid search is refused without repeating it", bad.status === 400 && ui.leaks(bad.text).length === 0, bad.json?.code);
  ui.finish("read-admin", [u, nz]);
} else ui.finish("read-owner", [u]);
await ui.close();
