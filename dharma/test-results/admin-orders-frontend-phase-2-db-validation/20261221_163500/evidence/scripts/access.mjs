// Who may see and change what: other shops, other roles, a former owner.
import { ADMIN, CUSTOMER, call, load, ok, phones, signIn } from "./lib.mjs";
import * as ui from "./ui.mjs";
const { check } = ui, s = load(), A = "access";
const t = {};
for (const k of ["admin", "owner1", "owner2", "owner3"]) t[k] = (await signIn(ADMIN, phones[k])).token;
const customer = (await signIn(CUSTOMER, phones.customer1)).token;
const foreign = s.orders.find((o) => o.shop === "owner2" && o.status === 1), own = s.orders.find((o) => o.shop === "owner1");
const [lotus, marigold, transfer] = ["owner1", "owner2", "owner3"].map((k) => s.shops[k].id), fresh = () => ({ "Idempotency-Key": crypto.randomUUID(), "If-Match": '"o1"' });
const state = async () => JSON.stringify((await ok(ADMIN, "GET", `/admin/orders/${foreign.id}`, t.admin)).json);
const untouched = await state(), refusals = [];
async function refused(name, token, path, statuses, method = "GET", body) {
  const r = await call(ADMIN, method, path, token, body, method === "POST" ? fresh() : {});
  refusals.push(r.text);
  check(A, name, statuses.includes(r.status) && ui.leaks(r.text).length === 0 && !r.text.includes(foreign.number), `${r.status} ${r.json?.code ?? ""}`);
}
const theirs = `/partner/shops/${marigold}/orders`, mixed = `/partner/shops/${lotus}/orders/${foreign.id}`;
await refused("API: owner, list of another shop", t.owner1, theirs, [404]);
await refused("API: owner, counts of another shop", t.owner1, `${theirs}/summary`, [404]);
await refused("API: owner, order of another shop", t.owner1, `${theirs}/${foreign.id}`, [404]);
await refused("API: owner, foreign order under the own shop", t.owner1, mixed, [404]);
await refused("API: owner, list of all shops", t.owner1, "/admin/orders", [403]);
await refused("API: owner, foreign order on the administrators' route", t.owner1, `/admin/orders/${foreign.id}`, [403]);
for (const a of ["confirm", "start-processing", "ready", "dispatch", "cancel"]) await refused(`API: owner, ${a} on a foreign order`, t.owner1, `${mixed}/${a}`, [404], "POST", a === "cancel" ? { reason: "other", note: "x" } : undefined);
await refused("API: owner, confirm through the other shop", t.owner1, `${theirs}/${foreign.id}/confirm`, [404], "POST");
await refused("API: administrator on the owners' route", t.admin, `${theirs}/${foreign.id}`, [403]);
await refused("API: customer's token, list", customer, "/admin/orders", [401]);
await refused("API: customer's token, details", customer, `/admin/orders/${foreign.id}`, [401]);
await refused("API: without signing in", null, `/admin/orders/${foreign.id}`, [401]);
await refused("API: forged token", t.owner1.slice(0, -6) + "AAAAAA", `/admin/orders/${foreign.id}`, [401]);
const search = (await ok(ADMIN, "GET", `/partner/shops/${lotus}/orders?search=${foreign.number}`, t.owner1)).json.totalCount, byShop = (await ok(ADMIN, "GET", `/partner/shops/${lotus}/orders?shopId=${marigold}&pageSize=100`, t.owner1)).json.items;
check(A, "API: owner cannot reach foreign orders by search or a shop filter", search === 0 && byShop.every((o) => o.shopId === lotus));
check(A, "the foreign order is unchanged after all attempts", (await state()) === untouched);

// The same in the portal. A reload signs out, so the address is changed inside the running portal.
const u1 = await ui.open(phones.owner1), go = (page, path) => page.evaluate((p) => { history.pushState(null, "", p); dispatchEvent(new PopStateEvent("popstate")); }, path);
await ui.goOrders(u1.page, "My shop orders");
for (const [name, path] of [["another shop's order, by its shop and id", `/my-shop/orders/${marigold}/${foreign.id}`], ["another shop's order under the own shop's id", `/my-shop/orders/${lotus}/${foreign.id}`], ["an order that does not exist", `/my-shop/orders/${lotus}/00000000-0000-4000-8000-000000000001`]]) {
  await go(u1.page, path); await u1.page.getByText("Order not available").waitFor();
  const text = await u1.page.locator("main").textContent();
  check(A, `portal: ${name}`, ui.leaks(text).length === 0 && !text.includes(foreign.number) && (await ui.buttons(u1.page).catch(() => [])).length === 0, "Order not available");
}
await ui.shot(u1.page, "owner-order-not-available", false);
for (const path of ["/orders", `/orders/${own.id}`]) { await go(u1.page, path); check(A, `portal: owner opens ${path.replace(own.id, "{id}")}`, await ui.until(() => u1.page.getByRole("heading", { name: "Access denied" }).count()), "Access denied"); }
check(A, "portal: no answer to owner 1 held the foreign order", u1.traffic.every((x) => !x.body?.includes(foreign.id) || x.status === 404) && !u1.traffic.some((x) => x.status === 200 && x.body?.includes(foreign.number)));

// Former owner: the shop changes hands while the old owner has an order open.
const u3 = await ui.open(phones.owner3), order = s.orders.find((o) => o.shop === "owner3");
await ui.goOrders(u3.page, "My shop orders"); await ui.openOrder(u3.page, order.number);
check(A, "owner 3 sees the customer of an own order before the transfer", ui.leaks(await u3.page.locator("main").textContent()).length >= 3);
const shop = await ok(ADMIN, "GET", `/admin/shops/${transfer}`, t.admin);
await ok(ADMIN, "PUT", `/admin/shops/${transfer}/ownership`, t.admin, { operatedBy: "partner", ownerUserId: s.users.owner2 }, { "If-Match": shop.headers.get("etag") });
await u3.page.getByRole("button", { name: "Confirm order" }).click();
await u3.page.getByText("Order not available").waitFor();
check(A, "portal: a former owner's action is refused and the customer data disappears", ui.leaks(await u3.page.locator("main").textContent()).length === 0 && u3.traffic.find((x) => x.method === "POST")?.status === 404, `POST ${u3.traffic.find((x) => x.method === "POST")?.status}`);
for (const [n, p] of [["list", ""], ["counts", "/summary"], ["details", `/${order.id}`]]) await refused(`API: former owner, ${n}`, t.owner3, `/partner/shops/${transfer}/orders${p}`, [404]);
await u3.page.getByRole("link", { name: "My shop products", exact: true }).click(); await u3.page.getByRole("link", { name: "My shop orders", exact: true }).click(); await u3.page.waitForTimeout(800);
const after = await u3.page.locator("main").textContent();
check(A, "portal: a former owner sees no orders of the shop any more", !after.includes(order.number), after.slice(0, 160));
const now = (await ok(ADMIN, "GET", `/admin/orders/${order.id}`, t.admin)).json;
check(A, "the transferred order was not changed", now.status === 1 && now.history.length === 1);

const u2 = await ui.open(phones.owner2);
await ui.goOrders(u2.page, "My shop orders");
await u2.page.getByRole("combobox", { name: "Shop" }).click(); await u2.page.getByRole("option", { name: "E2E Transfer Shop" }).click(); await ui.settled(u2.page);
check(A, "portal: the new owner finds the orders and can open them", (await ui.total(u2.page)) === 2);
await ui.openOrder(u2.page, order.number); check(A, "portal: the new owner sees the customer", ui.leaks(await u2.page.locator("main").textContent()).length >= 3);
await ui.back(u2.page); check(A, "portal: with two shops, returning keeps the chosen shop", (await ui.total(u2.page)) === 2 && (await ui.rows(u2.page)).every((r) => r.text.includes("E2E Transfer Shop")));

// The role itself is taken away.
const user = await ok(ADMIN, "GET", `/admin/users/${s.users.owner3}`, t.admin);
await ok(ADMIN, "DELETE", `/admin/users/${s.users.owner3}/roles/POOJA_SHOP`, t.admin, undefined, { "If-Match": user.headers.get("etag") });
await refused("API: without the owner role, although the token is still valid", t.owner3, `/partner/shops/${transfer}/orders`, [401, 403]);
check("privacy", `none of ${refusals.length} refusals names a customer or tells server internals`, refusals.every((x) => ui.leaks(x).length === 0 && !/Exception|\bat Dharma|SELECT /.test(x)));
const all = [u1, u2, u3];
check("privacy", "consoles hold no customer data", all.every((u) => u.consoleLines.every((x) => ui.leaks(x).length === 0)));
ui.finish("access", all);
await ui.close();
