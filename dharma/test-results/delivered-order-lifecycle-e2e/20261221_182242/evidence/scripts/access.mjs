// Who may deliver what: other shops, other roles, a former owner.
import { ADMIN, CUSTOMER, call, load, ok, phones, signIn } from "./lib.mjs";
import * as ui from "./ui.mjs";
import * as db from "./db.mjs";
const { check } = ui, s = load(), A = "access", t = {};
for (const k of ["admin", "owner1", "owner2", "owner3"]) t[k] = (await signIn(ADMIN, phones[k])).token;
const customer = (await signIn(CUSTOMER, phones.customer1)).token;
const foreign = s.orders.find((o) => o.shop === "owner2" && o.status === 5), order = s.orders.find((o) => o.shop === "owner3" && o.status === 5);
const [lotus, marigold, transfer] = ["owner1", "owner2", "owner3"].map((k) => s.shops[k].id), theirs = `/partner/shops/${marigold}/orders/${foreign.id}`, mixed = `/partner/shops/${lotus}/orders/${foreign.id}`;
const state = async (o) => JSON.stringify((await ok(ADMIN, "GET", `/admin/orders/${o.id}`, t.admin)).json), untouched = await state(foreign), stock = db.stock(), refusals = [];
async function refused(name, token, path, statuses) {
  const r = await call(ADMIN, "POST", `${path}/deliver`, token, undefined, { "Idempotency-Key": crypto.randomUUID(), "If-Match": '"o5"' }); refusals.push(r.text);
  check(A, name, statuses.includes(r.status) && ui.leaks(r.text).length === 0 && !r.text.includes(foreign.number), `${r.status} ${r.json?.code ?? ""}`);
}
await refused("API: owner delivers through another shop", t.owner1, theirs, [404]);
await refused("API: owner delivers a foreign order under the own shop", t.owner1, mixed, [404]);
await refused("API: owner on the administrators' route", t.owner1, `/admin/orders/${foreign.id}`, [403]);
await refused("API: administrator on the owners' route", t.admin, theirs, [403]);
await refused("API: customer's token", customer, `/admin/orders/${foreign.id}`, [401]);
await refused("API: without signing in", null, `/admin/orders/${foreign.id}`, [401]);
await refused("API: forged token", t.owner2.slice(0, -6) + "AAAAAA", theirs, [401]);
await refused("API: an order that does not exist", t.admin, "/admin/orders/00000000-0000-4000-8000-000000000001", [404]);
check(A, "the foreign order, its history and all stock are unchanged", (await state(foreign)) === untouched && db.stock() === stock && db.records(foreign.id).history === 0);

const go = (page, path) => page.evaluate((p) => { history.pushState(null, "", p); dispatchEvent(new PopStateEvent("popstate")); }, path);
const u1 = await ui.open(phones.owner1); await ui.goOrders(u1.page, "My shop orders");
for (const [name, path] of [["by its shop and id", `/my-shop/orders/${marigold}/${foreign.id}`], ["under the own shop's id", `/my-shop/orders/${lotus}/${foreign.id}`]]) {
  await go(u1.page, path); await u1.page.getByText("Order not available").waitFor(); const x = await u1.page.locator("main").textContent();
  check(A, `portal: another shop's order ${name}`, ui.leaks(x).length === 0 && !x.includes(foreign.number) && (await u1.page.getByRole("button", { name: "Mark as Delivered" }).count()) === 0, "Order not available, no button");
}

// The shop changes hands while its old owner has the question open.
const u3 = await ui.open(phones.owner3); await ui.goOrders(u3.page, "My shop orders"); await ui.openOrder(u3.page, order.number);
await u3.page.getByRole("button", { name: "Mark as Delivered" }).click(); await u3.page.getByRole("dialog").waitFor();
const seen = ui.leaks(await u3.page.locator("main").textContent()).length, shop = await ok(ADMIN, "GET", `/admin/shops/${transfer}`, t.admin);
await ok(ADMIN, "PUT", `/admin/shops/${transfer}/ownership`, t.admin, { operatedBy: "partner", ownerUserId: s.users.owner2 }, { "If-Match": shop.headers.get("etag") });
await u3.page.getByRole("button", { name: "Confirm Delivery" }).click(); await u3.page.getByText("Order not available").waitFor();
const sent = u3.traffic.filter((x) => x.method === "POST"), rec = db.records(order.id);
check(A, "portal: a former owner's delivery is refused and the customer data disappears", seen >= 3 && sent.length === 1 && sent[0].status === 404 && ui.leaks(await u3.page.locator("body").textContent()).length === 0, `answer ${sent[0]?.status}`);
check(A, "nothing was delivered; the attempt is audited as denied", rec.history === 0 && rec.audits === 0 && rec.denied === 1 && JSON.parse(await state(order)).status === 5);
await ui.shot(u3.page, "former-owner-refused", false);
await refused("API: former owner", t.owner3, `/partner/shops/${transfer}/orders/${order.id}`, [404]);
const u2 = await ui.open(phones.owner2); await ui.goOrders(u2.page, "My shop orders");
await u2.page.getByRole("combobox", { name: "Shop" }).click(); await u2.page.getByRole("option", { name: "E2E Transfer Shop" }).click(); await ui.settled(u2.page);
await ui.openOrder(u2.page, order.number); await u2.page.getByRole("button", { name: "Mark as Delivered" }).click(); await u2.page.getByRole("button", { name: "Confirm Delivery" }).click();
const done = await ui.until(() => u2.page.getByText("The order is now in status Delivered.").count()), after = JSON.parse(await state(order));
check(A, "portal: the new owner delivers the order", Boolean(done) && after.status === 6 && after.history.at(-1).actor === "partner" && db.records(order.id).history === 1);

const user = await ok(ADMIN, "GET", `/admin/users/${s.users.owner2}`, t.admin);
await ok(ADMIN, "DELETE", `/admin/users/${s.users.owner2}/roles/POOJA_SHOP`, t.admin, undefined, { "If-Match": user.headers.get("etag") });
await refused("API: the owner role was removed, the token is still valid", t.owner2, theirs, [401, 403]);
check(A, "the order of that shop is still dispatched", (await state(foreign)) === untouched && db.stock() === stock);
check("privacy", `none of ${refusals.length} refusals names a customer or tells server internals`, refusals.every((x) => ui.leaks(x).length === 0 && !/Exception|\bat Dharma|SELECT /.test(x)));
const all = [u1, u2, u3];
check("privacy", "consoles hold no customer data", all.every((u) => u.consoleLines.every((x) => ui.leaks(x).length === 0)));
ui.finish("access", all); await ui.close();
