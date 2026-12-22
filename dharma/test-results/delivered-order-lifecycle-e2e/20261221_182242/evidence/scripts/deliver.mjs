// Mark as Delivered through the real portal, APIs and database. usage: node deliver.mjs admin|owner
import { ADMIN, CUSTOMER, call, load, ok, phones, signIn } from "./lib.mjs";
import * as ui from "./ui.mjs";
import * as db from "./db.mjs";
const { check, same } = ui, role = process.argv[2], isAdmin = role === "admin", s = load(), who = isAdmin ? "administrator" : "shop owner";
const A = `delivery, ${who}`, R = `recovery, ${who}`, G = `other actions, ${who}`, I = `isolation, ${who}`;
const lotus = s.orders.filter((o) => o.shop === "owner1"), sent = lotus.slice(6, 20), pool = isAdmin ? sent.slice(0, 7) : sent.slice(7);
const token = (await signIn(ADMIN, phones[isAdmin ? "admin" : "owner1"])).token;
const base = isAdmin ? "/admin/orders" : `/partner/shops/${s.shops.owner1.id}/orders`;
const actual = async (o) => (await ok(ADMIN, "GET", `${base}/${o.id}`, token)).json;
const post = (o, route, headers, body, t = token, b = base) => call(ADMIN, "POST", `${b}/${o.id}/${route}`, t, body, headers);
const fresh = (v) => ({ "Idempotency-Key": crypto.randomUUID(), "If-Match": `"${v}"` });
const u = await ui.open(phones[isAdmin ? "admin" : "owner1"]), { page } = u;
const posts = (o) => u.traffic.filter((t) => t.method === "POST" && t.path.includes(o.id));
const region = () => page.getByRole("region", { name: "Order actions" });
const acts = async () => (await region().getByRole("button").allTextContents()).filter((t) => t && t !== "Check again");
const says = async (text, ms) => Boolean(await ui.until(() => page.getByText(text).count(), ms));
const chip = () => page.locator("header .MuiChip-label").first().textContent();
const dialog = page.getByRole("dialog");
const ask = async () => { await region().getByRole("button", { name: "Mark as Delivered" }).click(); await dialog.waitFor(); };
const yes = () => dialog.getByRole("button", { name: "Confirm Delivery" }).click();
const gone = () => dialog.waitFor({ state: "hidden" });
const DONE = "The order is now in status Delivered.";
const visit = async (o) => { await ui.apply(page, { search: o.number }); await ui.openOrder(page, o.number); };
const leave = async () => { await ui.back(page); await ui.clear(page); };
const card = async (name) => { await page.getByRole("button", { name: new RegExp(`^${name}`) }).click(); await ui.settled(page); };
const once = (o, n = 1) => same(db.records(o.id), { history: 1, actions: n, audits: 1, denied: 0 });
await ui.goOrders(page, isAdmin ? "Orders" : "My shop orders");

// 1. From the list to the delivery and back.
const o = pool[0], start = await ui.cards(page);
await card("Dispatched");
const address = new URL(page.url()).search, listed = await ui.total(page);
check(A, "the Dispatched filter shows the server's number", listed === +start.Dispatched, listed);
await ui.openOrder(page, o.number);
check(A, "a dispatched order offers only Mark as Delivered, and no Cancel order", same(await acts(), ["Mark as Delivered"]));
await ui.shot(page, `${role}-dispatched`);
await ask(); await page.waitForTimeout(300);
const text = await dialog.textContent();
check(A, "the dialog names the order, asks about the handover and says it is final", text.includes(o.number) && text.includes("physically handed over to the customer?") && text.includes("cannot be reversed") && !/paid|payment|cash/i.test(text));
check(A, "the dialog starts on Go Back", (await page.evaluate(() => document.activeElement.textContent)) === "Go Back");
await ui.shot(page, `${role}-dialog`, false);
await page.keyboard.press("Enter"); await gone();
await ask(); await page.keyboard.press("Escape"); await gone();
await ask(); await dialog.getByRole("button", { name: "Go Back" }).click(); await gone();
check(A, "Enter on Go Back, Escape and Go Back send nothing", posts(o).length === 0 && (await actual(o)).status === 5);
const before = await actual(o), sumsBefore = db.sums(), stockBefore = db.stock();
await ask(); await yes();
const said = await says(DONE); await gone();
const now = await actual(o), changed = db.changed(sumsBefore, db.sums());
check(A, "delivered: saved by the server and then shown", said && now.status === 6 && (await chip()) === "Delivered");
const p = posts(o);
check(A, "one correct request", p.length === 1 && p[0].status === 200 && p[0].path === `${base}/${o.id}/deliver` && p[0].ifMatch === `"${before.version}"` && /^[0-9a-f-]{36}$/.test(p[0].key) && !p[0].request, `If-Match ${p[0]?.ifMatch}, answer ${p[0]?.status}`);
check(I, "only order, history, recorded action and audit changed in the whole database", same(changed, ["admin_audit_events", "order_action_requests", "order_status_history", "orders"]), changed.join(", "));
check(I, "no stock table changed", db.stock() === stockBefore, db.stockNames.join(", "));
const { status, version, updatedAtUtc, history, ...rest } = now, { status: s0, version: v0, updatedAtUtc: u0, history: h0, ...rest0 } = before;
check(I, "amounts, items, customer and everything else of the order are the same", same(rest, rest0) && same(history.slice(0, -1), h0));
const last = history.at(-1);
check(A, "history: one new entry, Dispatched to Delivered, by the right role", last.fromStatus === 5 && last.toStatus === 6 && last.actor === (isAdmin ? "admin" : "partner"), last.actor);
check(A, "one history row, one recorded action, one audit event", once(o));
check(A, "the page shows the entry and offers no action", (await ui.section(page, "Status history")).includes("Dispatched to Delivered") && (await acts()).filter((t) => /Mark|Cancel|order/.test(t)).length === 0);
check(A, "the page claims nothing about payment", !/payment|paid|collected/i.test(await page.locator("main").textContent()));
await ui.shot(page, `${role}-delivered`);
await page.getByRole("link", { name: "Back to orders" }).click(); await page.getByRole("search", { name: "Filter orders" }).waitFor(); await ui.settled(page);
let c = await ui.cards(page);
check(A, "going back keeps the filter, and the order has left it", new URL(page.url()).search === address && (await ui.total(page)) === listed - 1);
check(A, "counts come from the server again", +c.Dispatched === +start.Dispatched - 1 && +c.Delivered === +start.Delivered + 1 && c["Total orders"] === start["Total orders"], `Dispatched ${start.Dispatched} to ${c.Dispatched}, Delivered ${start.Delivered} to ${c.Delivered}`);
await ui.clear(page); await ui.apply(page, { search: o.number, status: "Delivered" });
check(A, "the order is under the Delivered filter", same((await ui.rows(page)).map((r) => [r.number, r.status]), [[o.number, "Delivered"]]));
await ui.shot(page, `${role}-list-delivered`); await ui.clear(page);

// 2. Three clicks at the same moment, with a slow answer.
const d = pool[1]; await visit(d);
await page.route("**/deliver", async (r) => { await new Promise((k) => setTimeout(k, 1200)); await r.continue(); });
await ask(); await page.evaluate(() => { const b = [...document.querySelectorAll("button")].find((e) => e.textContent === "Confirm Delivery"); b.click(); b.click(); b.click(); });
await page.waitForTimeout(400);
check(R, "while waiting: both buttons disabled, no success claimed", (await dialog.getByRole("button", { name: "Confirm Delivery" }).isDisabled()) && (await dialog.getByRole("button", { name: "Go Back" }).isDisabled()) && (await page.getByText(/is now in status/).count()) === 0);
await says(DONE); await gone(); await page.unroute("**/deliver");
check(R, "three clicks: one request, one delivery", posts(d).length === 1 && once(d)); await leave();

// 3. Saved, but the answer is lost.
const lost = pool[2]; let keys = []; await visit(lost);
const vLost = (await actual(lost)).version;
await page.route("**/deliver", async (r) => { keys.push(r.request().headers()["idempotency-key"]); const a = await r.fetch(); if (a.status() !== 200) throw new Error("not saved"); await r.abort("connectionreset"); });
await ask(); await yes();
check(R, "answer lost after saving: the page reads the order and shows Delivered", (await says(DONE)) && keys.length === 1 && (await actual(lost)).status === 6); await gone(); await page.unroute("**/deliver");
const replay = await post(lost, "deliver", { "Idempotency-Key": keys[0], "If-Match": `"${vLost}"` });
check(R, "the same request again: first answer, nothing recorded twice", replay.status === 200 && replay.json.changed === true && once(lost), `answer ${replay.status}`);
const other = await post(lost, "deliver", fresh(vLost));
check(R, "another request for a delivered order: 200, unchanged, no second history or audit entry", other.status === 200 && other.json.changed === false && once(lost, 2), `changed ${other.json?.changed}`); await leave();

// 4. The request never arrives. The retry must be the same request.
const never = pool[3]; keys = []; await visit(never);
await page.route("**/deliver", async (r) => { const h = r.request().headers(); keys.push([h["idempotency-key"], h["if-match"]]); if (keys.length === 1) await r.abort("connectionreset"); else await r.continue(); });
await ask(); await yes();
check(R, "request lost: the page says it is not recorded and still shows Dispatched", (await says(/still in status Dispatched/)) && (await chip()) === "Dispatched" && (await actual(never)).status === 5 && (await page.getByText(DONE).count()) === 0); await gone();
await ui.shot(page, `${role}-lost-request`);
await ask(); check(R, "the retry asks again before it sends", keys.length === 1); await yes();
check(R, "the retry has the same key and version, and counts once", (await says(DONE)) && keys.length === 2 && same(keys[0], keys[1]) && once(never)); await gone(); await page.unroute("**/deliver"); await leave();

// 5. The answer is lost and the order cannot be read.
const blind = pool[4]; await visit(blind);
await page.route("**/deliver", async (r) => { await r.fetch(); await r.abort("connectionreset"); }); await page.route(`**/orders/${blind.id}`, (r) => r.abort("connectionreset"));
await ask(); await yes();
check(R, "order not readable: outcome called unknown, action blocked, no success claimed", (await says(/It is not known whether/)) && (await region().getByRole("button", { name: "Mark as Delivered" }).isDisabled()) && (await page.getByText(DONE).count()) === 0); await gone();
await ui.shot(page, `${role}-unknown`);
await page.unroute("**/deliver"); await page.unroute(`**/orders/${blind.id}`); await page.getByRole("button", { name: "Check again" }).click();
check(R, "\"Check again\" finds the delivery", (await says(DONE)) && once(blind)); await leave();

// 6. No answer within the portal's time limit (15 s), although it was saved.
const slow = pool[5], held = []; await visit(slow);
await page.route("**/deliver", async (r) => { await r.fetch(); held.push(r); });
const t0 = Date.now(); await ask(); await yes(); await page.waitForTimeout(4000);
const waiting = (await dialog.getByRole("button", { name: "Confirm Delivery" }).isDisabled()) && (await page.getByText(DONE).count()) === 0;
check(R, "time limit: nothing claimed while waiting, then the server's status", waiting && (await says(DONE, 20000)) && held.length === 1 && once(slow), `${((Date.now() - t0) / 1000).toFixed(1)} s`);
await page.unroute("**/deliver"); for (const r of held) await r.abort().catch(() => {}); await leave();

// 7. Somebody else delivers while the question is open.
const race = pool[6]; await visit(race); await ask();
await post(race, "deliver", fresh((await actual(race)).version)); await yes();
check(R, "delivered by someone else meanwhile: \"already\", no second record", (await says(/already in status Delivered/)) && once(race, 2)); await leave();

// 8. What the API refuses.
const refusals = [];
for (const [i, name] of [[0, "Pending"], [1, "Confirmed"], [2, "Processing"], [3, "ReadyForDelivery"], [4, "Cancelled"]]) {
  const cur = await actual(lotus[i]), st = db.stock(), r = await post(lotus[i], "deliver", fresh(cur.version)); refusals.push(r.text);
  check(A, `API: a ${name} order cannot be delivered`, r.status === 409 && r.json.code === "order_state_conflict" && same(await actual(lotus[i]), cur) && db.stock() === st, `${r.status} ${r.json?.code}`);
  await ui.apply(page, { search: lotus[i].number }); await ui.openOrder(page, lotus[i].number); const a = await acts();
  check(A, `portal: a ${name} order offers no delivery`, !a.includes("Mark as Delivered") && a.includes("Cancel order") === (i !== 4), a.join(", ") || "no action"); await leave();
}
const v = (await actual(o)).version;
for (const [route, body] of [["cancel", { reason: "out_of_stock", note: null }], ["dispatch"], ["ready"], ["confirm"]]) { const r = await post(o, route, fresh(v), body); refusals.push(r.text); check(A, `API: ${route} on a delivered order`, r.status === 409 && (await actual(o)).status === 6, `${r.status} ${r.json?.code}`); }
const customer = (await signIn(CUSTOMER, phones[o.recipient ? "customer2" : "customer1"])).token;
const cc = await call(CUSTOMER, "POST", `/orders/${o.id}/cancel`, customer, undefined, { "Idempotency-Key": crypto.randomUUID() }); refusals.push(cc.text);
check(A, "the customer cannot cancel a delivered order, and sees it as delivered", cc.status === 409 && (await ok(CUSTOMER, "GET", `/orders/${o.id}`, customer)).json.status === 6, `${cc.status} ${cc.json?.code}`);

// 9. The other actions, through the portal, on one order; then its delivery.
const way = lotus[isAdmin ? 20 : 21]; await visit(way);
for (const [label, st, confirm] of [["Confirm order", "Confirmed"], ["Start processing", "Processing"], ["Mark ready", "Ready"], ["Dispatch order", "Dispatched", true]]) {
  const cancelShown = (await acts()).includes("Cancel order"); await region().getByRole("button", { name: label }).click();
  if (confirm) { await dialog.waitFor(); await dialog.getByRole("button", { name: label }).click(); }
  check(G, label, cancelShown && (await says(`The order is now in status ${st}.`)) && (await chip()) === st); if (confirm) await gone();
}
const nl = await post(way, "deliver", { "Idempotency-Key": crypto.randomUUID() }), nk = await post(way, "deliver", { "If-Match": '"o5"' }), old = await post(way, "deliver", fresh("o4")); refusals.push(nl.text, nk.text, old.text);
check(A, "API: missing version, missing key and an old version are refused", nl.status === 428 && nk.status === 400 && old.status === 412 && (await actual(way)).status === 5, `${nl.status}, ${nk.status}, ${old.status}`);
if (isAdmin) {
  const ownerToken = (await signIn(ADMIN, phones.owner1)).token, partner = `/partner/shops/${s.shops.owner1.id}/orders`, st = db.stock();
  const all = await Promise.all(Array.from({ length: 10 }, (_, i) => i % 2 ? post(way, "deliver", fresh("o5")) : post(way, "deliver", fresh("o5"), undefined, ownerToken, partner)));
  const rec = db.records(way.id), good = all.filter((r) => r.status === 200), busy = all.filter((r) => r.status !== 200);
  check(R, "ten simultaneous requests of administrator and owner: one delivery", good.filter((r) => r.json.changed).length === 1 && busy.every((r) => r.json.code === "order_busy") && rec.history === 1 && rec.audits === 1 && db.stock() === st, `${good.length} answered 200, ${busy.length} busy, 1 changed`);
} else { await ask(); await yes(); check(A, "the whole way of one order ends with the delivery", (await says(DONE)) && same((await actual(way)).history.map((h) => h.toStatus), [1, 2, 3, 4, 5, 6])); await gone(); }
await leave();
const x = isAdmin ? lotus[5] : lotus[23]; await visit(x);
await region().getByRole("button", { name: "Cancel order" }).click(); await dialog.waitFor(); await dialog.getByRole("combobox", { name: /Reason/ }).click(); await page.getByRole("option", { name: "Customer request", exact: true }).click(); await dialog.getByRole("button", { name: "Cancel order" }).click();
check(G, "Cancel order, with a reason, before dispatch", (await says("The order is now in status Cancelled.")) && (await actual(x)).status === 7); await gone(); await leave();

const P = "privacy", notes = u.consoleLines.filter((t) => !/Failed to load resource/.test(t));
check(P, `${who}: action answers and refusals hold no customer data or server internals`, [...u.traffic.filter((t) => t.method === "POST").map((t) => t.body), ...refusals].every((t) => ui.leaks(t).length === 0 && !/Exception|\bat Dharma|SELECT /.test(t ?? "")), `${refusals.length} refusals`);
check(P, `${who}: no customer data in list and summary answers`, ui.lists(u.traffic).every((t) => ui.leaks(t.body).length === 0), `${ui.lists(u.traffic).length} answers`);
check(P, `${who}: the console holds only notes about failed requests`, notes.length === 0 && u.consoleLines.every((t) => ui.leaks(t).length === 0), notes.join(" | ").slice(0, 200));
ui.finish(`deliver-${role}`, [u]); await ui.close();
