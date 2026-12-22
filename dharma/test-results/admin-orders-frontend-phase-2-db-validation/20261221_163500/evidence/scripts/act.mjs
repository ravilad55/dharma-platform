// Actions, repeated clicks and lost answers. usage: node act.mjs admin|owner
import { ADMIN, call, load, ok, phones, signIn } from "./lib.mjs";
import * as ui from "./ui.mjs";
const { check, same } = ui, role = process.argv[2], isAdmin = role === "admin", s = load();
const A = isAdmin ? "actions, administrator" : "actions, shop owner", R = `recovery, ${isAdmin ? "administrator" : "shop owner"}`;
const lotus = s.orders.filter((o) => o.shop === "owner1"), pool = isAdmin ? lotus.slice(12, 18) : lotus.slice(18, 24);
const token = (await signIn(ADMIN, phones[isAdmin ? "admin" : "owner1"])).token;
const base = isAdmin ? "/admin/orders" : `/partner/shops/${s.shops.owner1.id}/orders`;
const actual = async (o) => (await ok(ADMIN, "GET", `${base}/${o.id}`, token)).json;
const u = await ui.open(phones[isAdmin ? "admin" : "owner1"]), { page } = u;
const posts = (o) => u.traffic.filter((t) => t.method === "POST" && t.path.includes(o.id));
const press = (name) => page.getByRole("region", { name: "Order actions" }).getByRole("button", { name }).click();
const says = async (text) => Boolean(await ui.until(() => page.getByText(text).count()));
const chip = () => page.locator("header .MuiChip-label").first().textContent();
await ui.goOrders(page, isAdmin ? "Orders" : "My shop orders");
const start = await ui.cards(page);

// 1. The whole way of one order.
const o = pool[0];
await ui.apply(page, { search: o.number }); await ui.openOrder(page, o.number);
const stages = [["Confirm order", "confirm", 2], ["Start processing", "start-processing", 3], ["Mark ready", "ready", 4], ["Dispatch order", "dispatch", 5]];
for (const [label, route, status] of stages) {
  const before = await actual(o), reads = u.traffic.filter((t) => t.method === "GET" && t.path.endsWith(o.id)).length;
  await press(label);
  if (route === "dispatch") {
    const dialog = page.getByRole("dialog"); await dialog.waitFor();
    check(A, "dispatching asks first and sends nothing yet", !posts(o).some((t) => t.path.endsWith("dispatch")));
    await dialog.getByRole("button", { name: "Not yet" }).click(); await dialog.waitFor({ state: "hidden" });
    check(A, "\"Not yet\" leaves the order alone", (await actual(o)).status === 4 && !posts(o).some((t) => t.path.endsWith("dispatch")));
    await press(label); await dialog.getByRole("button", { name: "Dispatch order" }).click();
  }
  const said = await says(`The order is now in status ${ui.statusNames[status]}.`), now = await actual(o), sent = posts(o).filter((t) => t.path.endsWith(`/${route}`));
  check(A, `${label}: saved by the server and shown`, said && now.status === status && (await chip()) === ui.statusNames[status]);
  check(A, `${label}: one correct request`, sent.length === 1 && sent[0].status === 200 && sent[0].path === `${base}/${o.id}/${route}` && sent[0].ifMatch === `"${before.version}"` && /^[0-9a-f-]{36}$/.test(sent[0].key) && !sent[0].request, `If-Match ${sent[0]?.ifMatch}, answer ${sent[0]?.status}`);
  check(A, `${label}: the order was read again`, u.traffic.filter((t) => t.method === "GET" && t.path.endsWith(o.id)).length > reads);
}
check(A, "a dispatched order offers no action", (await ui.buttons(page)).length === 0);
const history = (await actual(o)).history;
check(A, "history: each step once, by the right role", same(history.map((h) => h.toStatus), [1, 2, 3, 4, 5]) && history.slice(1).every((h) => h.actor === (isAdmin ? "admin" : "partner")), history.map((h) => h.actor).join());
check(A, "four requests with four different keys", new Set(posts(o).map((t) => t.key)).size === 4);
await ui.shot(page, `${role}-dispatched`);
await ui.back(page); await ui.clear(page);
let c = await ui.cards(page);
check(A, "counts follow the action", +c.Pending === +start.Pending - 1 && +c.Dispatched === +start.Dispatched + 1 && c["Total orders"] === start["Total orders"], `Pending ${start.Pending} to ${c.Pending}, Dispatched ${start.Dispatched} to ${c.Dispatched}`);

// 2. Cancelling.
const x = pool[1];
await ui.apply(page, { search: x.number }); await ui.openOrder(page, x.number);
await press("Cancel order");
const dialog = page.getByRole("dialog"); await dialog.waitFor();
const cancel = () => dialog.getByRole("button", { name: "Cancel order" }).click();
const reason = async (name) => { await dialog.getByRole("combobox", { name: /Reason/ }).click(); await page.getByRole("option", { name, exact: true }).click(); };
await cancel();
check(A, "cancelling needs a reason", (await says("Choose a reason.")) && posts(x).length === 0);
await reason("Other"); await cancel();
check(A, "reason Other needs a note", (await says(/needs one/)) && posts(x).length === 0);
await dialog.getByRole("textbox", { name: /Note/ }).fill("Call 98111 55501"); await cancel();
check(A, "a phone number in the note is refused", (await says(/7 or more digits/)) && posts(x).length === 0);
await ui.shot(page, `${role}-cancel-dialog`, false);
await dialog.getByRole("button", { name: "Keep order" }).click(); await dialog.waitFor({ state: "hidden" });
check(A, "\"Keep order\" leaves the order alone", (await actual(x)).status === 1);
await press("Cancel order"); await dialog.waitFor(); await reason("Customer request");
await dialog.getByRole("textbox", { name: /Note/ }).fill("Asked at the counter"); await cancel();
const cancelled = await says("The order is now in status Cancelled."), cx = await actual(x);
check(A, "cancelling with a reason: saved by the server and shown", cancelled && cx.status === 7 && cx.history.at(-1).reason === "customer_request" && (await ui.section(page, "Status history")).includes("Customer request"));
check(A, "cancelling: one request with reason and note", posts(x).length === 1 && same(JSON.parse(posts(x)[0].request), { reason: "customer_request", note: "Asked at the counter" }));
check(A, "a cancelled order offers no action", (await ui.buttons(page)).length === 0);
await ui.back(page); await ui.clear(page);

// 3. Repeated clicks: three in the same moment, and a slow answer.
const d = pool[2];
await ui.apply(page, { search: d.number }); await ui.openOrder(page, d.number);
await page.route("**/confirm", async (r) => { await new Promise((k) => setTimeout(k, 1200)); await r.continue(); });
await page.evaluate(() => { const b = [...document.querySelectorAll("button")].find((e) => e.textContent === "Confirm order"); b.click(); b.click(); b.click(); });
await page.waitForTimeout(400);
check(R, "while waiting: progress shown, buttons disabled, no success claimed", (await page.getByText(/waiting for the server/).count()) === 1 && (await page.getByRole("button", { name: "Cancel order" }).isDisabled()) && (await page.getByText(/is now in status/).count()) === 0);
await says("The order is now in status Confirmed."); await page.unroute("**/confirm");
check(R, "three clicks at once: one request, one change", posts(d).length === 1 && (await actual(d)).history.length === 2);
await ui.back(page); await ui.clear(page);

// 4. The server saved the change, but its answer is lost on the way.
const lost = pool[3]; let sent = [];
await ui.apply(page, { search: lost.number }); await ui.openOrder(page, lost.number);
await page.route("**/confirm", async (r) => { sent.push(r.request().headers()["idempotency-key"]); const a = await r.fetch(); if (a.status() !== 200) throw new Error("not saved"); await r.abort("connectionreset"); });
await press("Confirm order");
check(R, "answer lost after saving: the page shows what the server has", (await says("The order is now in status Confirmed.")) && (await actual(lost)).status === 2 && sent.length === 1 && same(await ui.buttons(page), ["Start processing", "Cancel order"]));
await page.unroute("**/confirm");
const lostHistory = (await actual(lost)).history.length;
const replay = await call(ADMIN, "POST", `${base}/${lost.id}/confirm`, token, undefined, { "Idempotency-Key": sent[0], "If-Match": '"o1"' });
check(R, "the server answers a repetition of that request with the first result and changes nothing", replay.status === 200 && replay.json.status === 2 && (await actual(lost)).history.length === lostHistory && lostHistory === 2, `version sent o1, answer ${replay.status}`);

// 5. The request never arrives. The retry must be the same request.
sent = [];
await page.route("**/start-processing", async (r) => { sent.push([r.request().headers()["idempotency-key"], r.request().headers()["if-match"]]); if (sent.length === 1) await r.abort("connectionreset"); else await r.continue(); });
await press("Start processing");
check(R, "request lost: the page says so and still shows the old status", (await says(/has not been recorded so far/)) && (await actual(lost)).status === 2 && (await chip()) === "Confirmed" && (await page.getByText(/is now in status Processing/).count()) === 0);
await ui.shot(page, `${role}-lost-request`);
await press("Start processing");
check(R, "the retry has the same key and version, and is carried out once", (await says("The order is now in status Processing.")) && sent.length === 2 && same(sent[0], sent[1]) && (await actual(lost)).history.length === 3);
await page.unroute("**/start-processing");

// 6. The answer is lost and the order cannot be read either.
await page.route("**/ready", async (r) => { await r.fetch(); await r.abort("connectionreset"); });
await page.route(`**/orders/${lost.id}`, (r) => r.abort("connectionreset"));
await press("Mark ready");
const blocked = (await says(/It is not known whether/)) && (await page.getByRole("button", { name: "Mark ready" }).isDisabled()) && (await page.getByRole("button", { name: "Cancel order" }).isDisabled());
check(R, "order not readable: outcome called unknown, every action blocked", blocked && (await page.getByText(/is now in status Ready/).count()) === 0);
await page.unroute("**/ready"); await page.unroute(`**/orders/${lost.id}`);
await page.getByRole("button", { name: "Check again" }).click();
check(R, "\"Check again\" finds the real status", (await says("The order is now in status Ready.")) && (await actual(lost)).status === 4 && (await actual(lost)).history.length === 4 && same(await ui.buttons(page), ["Dispatch order", "Cancel order"]));
await ui.back(page); await ui.clear(page);

// 7. No answer within the portal's own time limit (15 s), although the server saved the change.
const slow = pool[4];
await ui.apply(page, { search: slow.number }); await ui.openOrder(page, slow.number);
const held = [];
await page.route("**/confirm", async (r) => { await r.fetch(); held.push(r); });
const t0 = Date.now(); await press("Confirm order"); await page.waitForTimeout(5000);
const waiting = (await page.getByRole("button", { name: "Confirm order" }).isDisabled()) && (await page.getByText(/is now in status/).count()) === 0;
const shown = await ui.until(() => page.getByText("The order is now in status Confirmed.").count(), 20000);
check(R, "time limit: nothing claimed while waiting, then the server's status", waiting && Boolean(shown) && (await actual(slow)).history.length === 2 && held.length === 1, `${((Date.now() - t0) / 1000).toFixed(1)} s`);
await page.unroute("**/confirm"); for (const r of held) await r.abort().catch(() => {});

// 8. The order was changed elsewhere while the page was open.
const v = (await actual(slow)).version;
await ok(ADMIN, "POST", `${base}/${slow.id}/cancel`, token, { reason: "out_of_stock", note: null }, { "Idempotency-Key": crypto.randomUUID(), "If-Match": `"${v}"` });
await press("Start processing");
const refused = await says(/was not carried out/), ps = posts(slow).at(-1);
check(A, "a page that is out of date: refused, explained, real status shown", refused && [409, 412].includes(ps.status) && (await chip()) === "Cancelled" && (await ui.buttons(page)).length === 0 && (await actual(slow)).status === 7, `answer ${ps.status} ${JSON.parse(ps.body).code}`);
// 9. Steps that the status does not allow, sent to the API directly.
const p = pool[5], pv = (await actual(p)).version, bad = [];
for (const [route, target] of [["dispatch", p], ["ready", p], ["start-processing", p], ["cancel", o], ["confirm", x]]) {
  const cur = (await actual(target)), r = await call(ADMIN, "POST", `${base}/${target.id}/${route}`, token, route === "cancel" ? { reason: "out_of_stock", note: null } : undefined, { "Idempotency-Key": crypto.randomUUID(), "If-Match": `"${cur.version}"` });
  bad.push(r.status === 409 && r.json.code === "order_state_conflict" && ui.leaks(r.text).length === 0 && (await actual(target)).status === cur.status);
}
check(A, "five steps that the status does not allow are refused by the API and change nothing", bad.every(Boolean) && (await actual(p)).version === pv, "409 order_state_conflict");
const noKey = await call(ADMIN, "POST", `${base}/${p.id}/confirm`, token, undefined, { "If-Match": `"${pv}"` }), noMatch = await call(ADMIN, "POST", `${base}/${p.id}/confirm`, token, undefined, { "Idempotency-Key": crypto.randomUUID() });
check(A, "requests without key or version are refused", noKey.status === 400 && noMatch.status === 428, `${noKey.status} ${noKey.json?.code}, ${noMatch.status} ${noMatch.json?.code}`);
const unexpected = u.consoleLines.filter((t) => !/Failed to load resource/.test(t));
check("privacy", `${A}: the console holds only the browser's notes about failed requests, without customer data`, unexpected.length === 0 && u.consoleLines.every((t) => ui.leaks(t).length === 0), `${u.consoleLines.length} notes`);
check("privacy", `${A}: action answers hold no customer data`, u.traffic.filter((t) => t.method === "POST").every((t) => ui.leaks(t.body).length === 0));
check("privacy", `${A}: no customer data in list and summary answers`, ui.lists(u.traffic).every((t) => ui.leaks(t.body).length === 0), `${ui.lists(u.traffic).length} answers`);
ui.finish(`act-${role}`, [u]);
await ui.close();
