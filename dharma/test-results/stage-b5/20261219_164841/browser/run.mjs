// Step B5: portal in real Chromium -> Vite -> Admin API (Test) -> temporary database on 127.0.0.1:3307.
import { spawnSync } from "node:child_process";
import { randomUUID as uuid } from "node:crypto";
import { mkdirSync, readFileSync, writeFileSync } from "node:fs";
import { createRequire } from "node:module";
import { homedir } from "node:os";
import { join } from "node:path";
const [, , db, apiLog, out] = process.argv;
const require = createRequire("C:/Users/RaviLad/AppData/Local/Temp/claude/s/083454923240/scratchpad/step7-e2e/tools/package.json");
const { chromium } = require("playwright-core");
if (!/^dharma_e2e_b5_\d+_\d+$/.test(db)) throw new Error("unexpected database name");
mkdirSync(out, { recursive: true });
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const log = [];
const say = (line) => { log.push(line); console.log(line); };
let failed = 0;
const check = (name, ok, detail = "") => { if (!ok) failed++; say(`${ok ? "  ok  " : " FAIL "} ${name}${ok ? "" : ` -> ${detail}`}`); };
function sql(text) {
  const r = spawnSync("docker", ["exec", "-i", "dharma-test-mysql-1", "mysql", "-uroot", "-pdharma_test_root", "--default-character-set=utf8mb4", "-N", db], { input: text, encoding: "utf8" });
  if (r.status !== 0) throw new Error(r.stderr);
  return r.stdout.trim();
}
const api = "http://127.0.0.1:5100/api/v1";
async function call(method, path, token, body, headers = {}) {
  const r = await fetch(api + path, { method, headers: { ...(body ? { "content-type": "application/json" } : {}), ...(token ? { authorization: `Bearer ${token}` } : {}), ...headers }, body: body ? JSON.stringify(body) : undefined });
  const text = await r.text();
  return { status: r.status, data: text ? JSON.parse(text) : null, text };
}
const must = async (...a) => { const r = await call(...a); if (r.status >= 300) throw new Error(`${a[0]} ${a[1]} ${r.status} ${r.text}`); return r.data; };
const codes = (phone) => [...readFileSync(apiLog, "utf8").matchAll(/Verification code for (\+\d+): (\d{6})/g)].filter((m) => m[1] === phone).map((m) => m[2]);
async function newCode(phone, before) { for (let i = 0; i < 80 && codes(phone).length === before; i++) await sleep(100); return codes(phone).at(-1); }

const ADMIN = "+919000000901", OWNER = "+919000000902", CUSTOMER = "+919000000903";
const secrets = ["Kavya", "Secretcustomer", "Ravindra", "Doorstep", "9812345678", "Hidden Lotus", "9000000903"];
const ownerId = uuid(), customerId = uuid();
secrets.push(customerId);
for (const [id, phone, name] of [[ownerId, OWNER, "Omkar Shopowner"], [customerId, CUSTOMER, "Kavya Secretcustomer"]])
  sql(`INSERT INTO users (Id,PhoneNormalized,PhoneLookupHash,DisplayName,IsActive,CreatedAt,UpdatedAt) VALUES ('${id}','${phone}','${phone}','${name}',1,UTC_TIMESTAMP(6),UTC_TIMESTAMP(6))`);
sql(`INSERT INTO roles (Id,Code,Description) SELECT UUID(),'POOJA_SHOP','Shop owner' WHERE NOT EXISTS (SELECT 1 FROM roles WHERE Code='POOJA_SHOP');
INSERT INTO user_roles (UserId,RoleId,AssignedAt) SELECT '${ownerId}',Id,UTC_TIMESTAMP(6) FROM roles WHERE Code='POOJA_SHOP'`);

const browser = await chromium.launch({ executablePath: join(homedir(), "AppData/Local/ms-playwright/chromium_headless_shell-1255/chrome-headless-shell-win64/chrome-headless-shell.exe") });
const calls = [], problems = [];
async function open(phone, who) {
  const page = await (await browser.newContext({ viewport: { width: 1440, height: 1000 }, locale: "en-GB", reducedMotion: "reduce" })).newPage();
  page.on("response", async (r) => {
    const u = new URL(r.url()); if (!u.pathname.startsWith("/api/")) return;
    const c = { who, method: r.request().method(), url: u.pathname + u.search, status: r.status(), origin: u.origin, body: "" };
    calls.push(c); const t = r.request().headers().authorization; if (t) page.token = t.slice(7);
    if (u.pathname.endsWith("/movements")) c.body = await r.text().catch(() => "");
  });
  page.on("console", (m) => { if (["error", "warning"].includes(m.type())) problems.push(`${who} ${m.type()}: ${m.text()}`); });
  page.on("pageerror", (e) => problems.push(`${who} pageerror: ${e.message}`));
  await page.goto("http://localhost:5173/");
  const before = codes(phone).length;
  await page.getByRole("textbox", { name: /Phone number/ }).fill(phone);
  await page.getByRole("button", { name: "Send verification code" }).click();
  const box = page.getByRole("textbox", { name: /Verification code/ }); await box.waitFor();
  await box.fill(await newCode(phone, before));
  await page.getByRole("button", { name: "Verify and sign in" }).click();
  await page.getByRole("heading", { level: 1 }).filter({ hasNotText: "Admin sign in" }).waitFor();
  for (let i = 0; i < 50 && !page.token; i++) await sleep(100);
  return page;
}
const shot = async (page, name) => { await sleep(500); await page.screenshot({ path: join(out, `${name}.png`) }); };

const adminPage = await open(ADMIN, "admin"), ownerPage = await open(OWNER, "owner");
const A = adminPage.token, O = ownerPage.token;
check("the admin's session is in the temporary database", sql("SELECT COUNT(*) FROM sessions") !== "0");

// ---- data: real API where one exists ----
const category = await must("POST", "/admin/product-categories", A, { name: "E2E Lamps", description: "Synthetic", sortOrder: 1 });
const shop = await must("POST", "/admin/shops", A, { name: "E2E Partner Shop", description: "Synthetic", contactPhone: null, contactEmail: null, city: "Testville", operatedBy: "partner", ownerUserId: ownerId });
await must("POST", `/admin/shops/${shop.id}/activate`, A, undefined, { "If-Match": `"${shop.version}"` });
const product = await must("POST", "/admin/products", A, { shopId: shop.id, categoryId: category.id, name: "E2E Brass Diya", description: "Synthetic", sku: "E2E-DIYA", price: 99, isAvailable: true });
const key = () => ({ "Idempotency-Key": uuid() });
const own = `/partner/shops/${shop.id}/inventory/${product.id}`;
await must("POST", `${own}/opening-stock`, O, { unit: "piece", quantity: 50 }, key());
for (let i = 1; i <= 9; i++) await must("POST", `/admin/inventory/${product.id}/receipts`, A, { quantity: 1, referenceNumber: `BILL-${i}`, note: "Supplier delivery" }, key());
await must("POST", `${own}/adjustments`, O, { quantityChange: -2, reason: "lost" }, key());
// Fixture: checkout (stage C) does not reserve yet, so order, address, reservation and Reserved movement are written here.
function order(number, quantity, deadline) {
  const id = uuid(), line = uuid();
  sql(`START TRANSACTION;
INSERT INTO orders (Id,OrderNumber,CustomerId,ShopId,Status,Currency,Subtotal,TaxAmount,DiscountAmount,DeliveryFee,TotalAmount,CreatedAtUtc,UpdatedAtUtc,ReservationExpiresAtUtc) VALUES ('${id}','${number}','${customerId}','${shop.id}',1,'INR',99,0,0,0,99,UTC_TIMESTAMP(6),UTC_TIMESTAMP(6),${deadline});
INSERT INTO order_status_history (Id,OrderId,FromStatus,ToStatus,Actor,Reason,CreatedAtUtc) VALUES (UUID(),'${id}',NULL,1,'customer',NULL,UTC_TIMESTAMP(6));
INSERT INTO order_items (Id,OrderId,ProductId,ProductNameSnapshot,SkuSnapshot,Quantity,UnitPrice,TaxAmount,DiscountAmount,LineTotal,Currency) VALUES ('${line}','${id}','${product.id}','E2E Brass Diya','E2E-DIYA',${quantity},99,0,0,${99 * quantity},'INR');
INSERT INTO order_addresses (Id,OrderId,ContactName,ContactPhone,AddressLine1,City,State,PostalCode,Country) VALUES (UUID(),'${id}','Ravindra Doorstep','+919812345678','42 Hidden Lotus Lane','Pune','MH','411001','IN');
INSERT INTO inventory_reservations (OrderItemId,OrderId,ProductId,Quantity,CreatedAtUtc) VALUES ('${line}','${id}','${product.id}',${quantity},UTC_TIMESTAMP(6));
UPDATE inventory_items SET ReservedQuantity=ReservedQuantity+${quantity}, LastMovementNumber=LastMovementNumber+1 WHERE ProductId='${product.id}';
${movement("Reserved", id, quantity, quantity, null, "order:reserve:" + id)}
COMMIT;`);
  return id;
}
function movement(type, order, quantity, reservedDelta, reason, requestKey) {
  return `INSERT INTO inventory_movements (Id,ProductId,MovementNumber,ShopId,Type,ReasonCode,OnHandBefore,OnHandDelta,OnHandAfter,ReservedDelta,ReservedAfter,ActorType,ActorUserId,RequestKey,RequestLine,RequestFingerprint,CorrelationId,OccurredAtUtc,OrderId,OrderQuantity)
SELECT UUID(),ProductId,LastMovementNumber,'${shop.id}','${type}',${reason ? `'${reason}'` : "NULL"},OnHandQuantity,0,OnHandQuantity,${reservedDelta},ReservedQuantity,'Customer','${customerId}','${requestKey}',1,'f','e2e',UTC_TIMESTAMP(6),'${order}',${quantity} FROM inventory_items WHERE ProductId='${product.id}';`;
}
const later = "UTC_TIMESTAMP(6) + INTERVAL 2 HOUR", past = "UTC_TIMESTAMP(6) - INTERVAL 1 SECOND";
const act = (id, action, v, expected = 200) => call("POST", `/partner/shops/${shop.id}/orders/${id}/${action}`, O, undefined, { ...key(), "If-Match": `"${v}"` }).then((r) => { if (r.status !== expected) throw new Error(`${action} ${r.status} ${r.text}`); });
const o1 = order("DH-E2E-1001", 2, later); // 12 reserved, 13 released by the customer (fixture: the customer API is not started)
sql(`START TRANSACTION; UPDATE orders SET Status=7, ReservationExpiresAtUtc=NULL WHERE Id='${o1}'; UPDATE inventory_items SET ReservedQuantity=ReservedQuantity-2, LastMovementNumber=LastMovementNumber+1 WHERE ProductId='${product.id}'; ${movement("Released", o1, 2, -2, "order_cancelled", "e2e:cancel")} COMMIT;`);
const o2 = order("DH-E2E-1002", 3, later); // 14 reserved, 15 dispatched by the owner, real API
for (const [a, v] of [["confirm", "o1"], ["start-processing", "o2"], ["ready", "o3"], ["dispatch", "o4"]]) await act(o2, a, v);
const o3 = order("DH-E2E-1003", 1, past); // 16 reserved, 17 released by the system, real API
await act(o3, "confirm", "o1", 409);
order("DH-E2E-1004", 4, later); // 18 reserved, still held

// ---- API evidence ----
const evidence = [];
const scopes = [["admin", `/admin/inventory/${product.id}/movements`, A], ["partner", `${own}/movements`, O]];
for (const [who, path, token] of scopes) {
  for (const q of ["", "?includeReservations=true&pageSize=50", "?includeReservations=true&type=reserved", "?includeReservations=true&type=released", "?type=dispatched", "?type=reserved", "?type=released", "?type=reserved&includeReservations=false"]) {
    const r = await call("GET", path + q, token);
    evidence.push({ who, request: `GET /api/v1${path}${q}`, status: r.status, response: r.data });
    const numbers = r.data.items?.map((m) => m.number).join(",");
    const expected = { "": "15,11,10,9,8,7,6,5,4,3,2,1", "?includeReservations=true&pageSize=50": Array.from({ length: 18 }, (_, i) => 18 - i).join(","), "?includeReservations=true&type=reserved": "18,16,14,12", "?includeReservations=true&type=released": "17,13", "?type=dispatched": "15" }[q];
    check(`API ${who} ${q || "(default)"}: ${expected ?? "400 inventory_query_invalid"}`, expected ? r.status === 200 && numbers === expected : r.status === 400 && r.data.code === "inventory_query_invalid", `${r.status} ${numbers} ${r.data.code}`);
    check(`API ${who} ${q || "(default)"}: nothing about the customer`, !secrets.some((s) => r.text.includes(s)));
  }
}
for (const [name, path, token, status] of [
  ["owner on the admin route", `/admin/inventory/${product.id}/movements?includeReservations=true`, O, 403],
  ["owner with an unknown shop", `/partner/shops/${uuid()}/inventory/${product.id}/movements?includeReservations=true`, O, 404],
  ["no token", `${own}/movements`, null, 401]]) {
  const r = await call("GET", path, token); evidence.push({ who: name, request: `GET /api/v1${path}`, status: r.status, response: r.data }); check(`API ${name}: ${status}`, r.status === status, r.status);
}
writeFileSync(join(out, "api-requests-responses.json"), JSON.stringify(evidence, null, 2));

// ---- portal ----
for (const [who, page, link] of [["admin", adminPage, "Products"], ["owner", ownerPage, "My shop products"]]) {
  say(`== portal, ${who}`);
  const history = () => calls.filter((c) => c.who === who && c.url.includes("/movements"));
  const query = () => new URL("http://x" + history().at(-1).url).searchParams;
  const numbers = async () => (await page.locator("table[aria-label='Stock movements'] tbody tr td:first-child, [aria-label='Stock movements'] tbody tr td:first-child").allInnerTexts()).map((t) => t.replace("#", "")).join(",");
  const until = async (name, expected) => { let n; for (let i = 0; i < 60; i++) { n = await numbers(); if (n === expected) break; await sleep(100); } check(`${who}: ${name}`, n === expected, n); };
  const row = (n) => page.getByRole("row").filter({ hasText: `#${n}` }).first();
  await page.getByRole("link", { name: link, exact: true }).click();
  await page.getByRole("button", { name: "Stock of E2E Brass Diya" }).click();
  await page.getByRole("tab", { name: "Movement history" }).click();
  const toggle = page.getByRole("switch", { name: "Show reservations" });
  await until("reservations hidden at first, dispatch visible", "15,11,10,9,8,7,6,5,4,3,2,1");
  check(`${who}: switch off, one request, no parameter`, !(await toggle.isChecked()) && history().length === 1 && !query().has("includeReservations"), history().length);
  check(`${who}: the dispatch names its order`, (await row(15).innerText()).includes("DH-E2E-1002") && (await row(15).innerText()).includes("Dispatched"));
  await shot(page, `${who}-1-default`);
  await toggle.click();
  await until("all 18 after switching on", Array.from({ length: 18 }, (_, i) => 18 - i).join(","));
  check(`${who}: exactly one more request, includeReservations=true`, history().length === 2 && query().get("includeReservations") === "true", history().length);
  check(`${who}: labels`, (await row(13).innerText()).includes("Order cancelled") && (await row(13).innerText()).includes("Customer") && (await row(17).innerText()).includes("Reservation expired") && (await row(17).innerText()).includes("System") && (await row(18).innerText()).includes("Reserved +4"));
  check(`${who}: names of staff ${who === "admin" ? "shown" : "not shown"}`, (await row(15).innerText()).includes("Omkar Shopowner") === (who === "admin") && (await row(11).innerText()).includes("Omkar Shopowner") === (who === "admin"));
  const text = await page.locator("body").innerText();
  check(`${who}: no customer data on the page`, !secrets.some((s) => text.includes(s)));
  await shot(page, `${who}-2-with-reservations`);
  await page.getByRole("combobox", { name: /Rows per page/ }).click(); await page.getByRole("option", { name: "10", exact: true }).click();
  await until("10 per page", "18,17,16,15,14,13,12,11,10,9");
  await page.getByRole("button", { name: "Go to next page" }).click();
  await until("page 2 keeps reservations, no overlap", "8,7,6,5,4,3,2,1");
  await toggle.click();
  await until("switching off goes to page 1 of the default", "15,11,10,9,8,7,6,5,4,3");
  const type = async (name) => { await page.getByRole("combobox", { name: "Movement type" }).click(); await page.getByRole("option", { name, exact: true }).click(); await page.getByRole("button", { name: "Apply filters" }).click(); };
  await type("Released");
  await until("type Released", "17,13");
  check(`${who}: choosing it switched reservations on`, (await toggle.isChecked()) && query().get("type") === "released" && query().get("includeReservations") === "true");
  await shot(page, `${who}-3-released-filter`);
  await toggle.click();
  await until("switching off gives the type up", "15,11,10,9,8,7,6,5,4,3");
  await type("Dispatched");
  await until("type Dispatched without reservations", "15");
  check(`${who}: filter sent without the parameter`, query().get("type") === "dispatched" && !query().has("includeReservations"));
  if (who === "admin") {
    await page.getByRole("button", { name: "Clear" }).click();
    sql(`INSERT INTO inventory_movements (Id,ProductId,MovementNumber,ShopId,Type,ReasonCode,OnHandBefore,OnHandDelta,OnHandAfter,ReservedDelta,ReservedAfter,ActorType,ActorUserId,RequestKey,RequestLine,RequestFingerprint,CorrelationId,OccurredAtUtc) SELECT UUID(),ProductId,19,'${shop.id}','CustomerReturn','unopened_return',OnHandQuantity,1,OnHandQuantity+1,0,ReservedQuantity,'Courier','${customerId}','future',1,'f','e2e',UTC_TIMESTAMP(6) FROM inventory_items WHERE ProductId='${product.id}'`);
    // 50 per page was not read before, so the portal's 30-second query cache cannot answer.
    await page.getByRole("combobox", { name: /Rows per page/ }).click(); await page.getByRole("option", { name: "50", exact: true }).click();
    await until("a movement type of a later version, shown by default", "19,15,11,10,9,8,7,6,5,4,3,2,1");
    const unknown = await row(19).innerText();
    check("admin: unknown type, reason and actor are labelled", unknown.includes("Unknown type") && unknown.includes("Unknown reason (unopened_return)") && !unknown.includes("Kavya"), unknown);
    await shot(page, "admin-4-unknown-type");
    sql(`DELETE FROM inventory_movements WHERE ProductId='${product.id}' AND MovementNumber=19`);
  }
  check(`${who}: no refused history request`, history().every((c) => c.status === 200));
  check(`${who}: no customer data in any history answer`, history().every((c) => c.body && !secrets.some((s) => c.body.includes(s))));
}
check("every browser request went to the portal's own origin", calls.every((c) => c.origin === "http://localhost:5173"));
check("no console error, warning or page error", problems.filter((p) => !/401|React DevTools/.test(p)).length === 0, problems.join(" | "));
await browser.close();
writeFileSync(join(out, "network-history.json"), JSON.stringify(calls.filter((c) => c.url.includes("/movements")).map(({ body, ...c }) => c), null, 2));
writeFileSync(join(out, "console-messages.txt"), problems.join("\n") || "none");
say(`\n${log.filter((l) => l.startsWith("  ok")).length} passed, ${failed} failed`);
writeFileSync(join(out, "browser-results.txt"), log.join("\n"));
process.exitCode = failed ? 1 : 0;
