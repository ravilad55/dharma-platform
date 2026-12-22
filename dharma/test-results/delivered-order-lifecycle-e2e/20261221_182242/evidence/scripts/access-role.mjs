// The rest of the access checks: a removed role, and what refusals and consoles tell.
import { ADMIN, call, load, ok, phones, signIn } from "./lib.mjs";
import * as ui from "./ui.mjs";
import * as db from "./db.mjs";
const { check } = ui, s = load(), A = "access", admin = (await signIn(ADMIN, phones.admin)).token, former = (await signIn(ADMIN, phones.owner3)).token, owner1 = (await signIn(ADMIN, phones.owner1)).token;
const foreign = s.orders.find((o) => o.shop === "owner2" && o.status === 5), path = `/partner/shops/${s.shops.owner2.id}/orders/${foreign.id}`, texts = [];
const send = async (p, token) => { const r = await call(ADMIN, "POST", `${p}/deliver`, token, undefined, { "Idempotency-Key": crypto.randomUUID(), "If-Match": '"o5"' }); texts.push(r.text); return r; };
const user = await ok(ADMIN, "GET", `/admin/users/${s.users.owner3}`, admin);
await ok(ADMIN, "DELETE", `/admin/users/${s.users.owner3}/roles/POOJA_SHOP`, admin, undefined, { "If-Match": user.headers.get("etag") });
const r = await send(path, former);
check(A, "API: the owner role was removed, the token is still valid", [401, 403].includes(r.status), r.status);
for (const [p, tok] of [[path, owner1], [`/partner/shops/${s.shops.owner1.id}/orders/${foreign.id}`, owner1], [`/admin/orders/${foreign.id}`, owner1], [path, admin], [`/admin/orders/${foreign.id}`, null]]) await send(p, tok);
const now = (await ok(ADMIN, "GET", `/admin/orders/${foreign.id}`, admin)).json;
check(A, "the order is still dispatched after every attempt", now.status === 5 && db.records(foreign.id).history === 0);
check("privacy", `none of ${texts.length} refusals names a customer, an order number or server internals`, texts.every((x) => ui.leaks(x).length === 0 && !x.includes(foreign.number) && !/Exception|\bat Dharma|SELECT /.test(x)));
const u = await ui.open(phones.owner1); await ui.goOrders(u.page, "My shop orders");
await u.page.evaluate((p) => { history.pushState(null, "", p); dispatchEvent(new PopStateEvent("popstate")); }, `/my-shop/orders/${s.shops.owner1.id}/${foreign.id}`); await u.page.getByText("Order not available").waitFor();
check("privacy", "the console tells nothing about a refused order", u.consoleLines.every((x) => ui.leaks(x).length === 0 && !x.includes(foreign.number)), `${u.consoleLines.length} notes`);
ui.finish("access-role", [u]); await ui.close();
