import { writeFileSync, readFileSync } from "node:fs";
import { createRequire } from "node:module";
import { codeFor, countCodes, recipients } from "./lib.mjs";
const require = createRequire(new URL("../shots/x.js", import.meta.url));
const { chromium } = require("playwright-core");
const axe = readFileSync(new URL("../shots/node_modules/axe-core/axe.min.js", import.meta.url), "utf8");
const exe = "C:/Users/RaviLad/AppData/Local/ms-playwright/chromium_headless_shell-1255/chrome-headless-shell-win64/chrome-headless-shell.exe";
export const PORTAL = "http://localhost:5199", OUT = process.env.OUT;
export const customerData = recipients.flatMap((r) => [r.contactName, r.contactName.split(" ")[1], r.contactPhone, r.contactPhone.slice(3), r.addressLine1]);
export const statusNames = { 1: "Pending", 2: "Confirmed", 3: "Processing", 4: "Ready", 5: "Dispatched", 6: "Delivered", 7: "Cancelled" };
export const results = [];
export function check(area, name, pass, detail = "") {
  results.push({ area, name, result: pass ? "PASS" : "FAIL", detail: String(detail) });
  console.log(`${pass ? "PASS" : "FAIL"} [${area}] ${name}${detail !== "" ? ` — ${detail}` : ""}`);
}
export const same = (a, b) => JSON.stringify(a) === JSON.stringify(b);
export async function until(fn, ms = 10000) {
  const end = Date.now() + ms;
  for (;;) {
    try { const v = await fn(); if (v) return v; } catch { /* again */ }
    if (Date.now() > end) return null;
    await new Promise((r) => setTimeout(r, 100));
  }
}
let browser;
export async function open(phone, options = {}) {
  browser ??= await chromium.launch({ executablePath: exe });
  const context = await browser.newContext({ viewport: { width: 1440, height: 900 }, locale: "en-IN", timezoneId: "Asia/Kolkata", reducedMotion: "reduce", ...options });
  const page = await context.newPage();
  page.setDefaultTimeout(15000);
  const traffic = [], consoleLines = [];
  page.on("console", (m) => consoleLines.push(`${m.type()}: ${m.text()}`));
  page.on("pageerror", (e) => consoleLines.push(`pageerror: ${e.message}`));
  page.on("response", async (r) => {
    const u = new URL(r.url());
    if (!u.pathname.includes("/orders")) return;
    const q = r.request(), h = q.headers();
    const e = { method: q.method(), path: u.pathname.replace("/api/v1", ""), query: u.search, status: r.status(), key: h["idempotency-key"], ifMatch: h["if-match"], request: q.postData(), cacheControl: r.headers()["cache-control"] ?? null, etag: r.headers()["etag"] ?? null };
    traffic.push(e);
    e.body = await r.text().catch(() => null);
  });
  await page.goto(PORTAL);
  await page.getByRole("textbox", { name: /phone/i }).fill(phone);
  const seen = countCodes("admin", phone);
  await page.keyboard.press("Enter");
  const box = page.getByRole("textbox", { name: "Verification code" });
  await box.waitFor();
  await box.fill(await codeFor("admin", phone, seen));
  await page.keyboard.press("Enter");
  await page.getByRole("heading", { level: 1, name: "Dashboard" }).waitFor();
  return { page, context, traffic, consoleLines };
}
export const close = () => browser?.close();
export const goOrders = async (page, name = "Orders") => { await page.getByRole("link", { name, exact: true }).click(); await page.getByRole("table", { name: "Orders" }).waitFor(); await settled(page); };
/** No request is running and the list is not being refreshed. */
export async function settled(page) {
  await page.waitForTimeout(80);
  await until(async () => (await page.getByRole("button", { name: "Refresh" }).isEnabled()) && (await page.getByRole("progressbar").count()) === 0 && (await page.locator('[role=status][aria-label^="Loading"]').count()) === 0);
}
export const rows = (page) => page.evaluate(() => [...document.querySelectorAll('table[aria-label="Orders"] tbody tr')].map((tr) => ({ number: tr.querySelector("a").textContent, status: tr.querySelector(".MuiChip-label").textContent, text: tr.textContent })));
export async function total(page) {
  if (await page.getByText(/No orders (match these filters|yet)/).count()) return 0;
  return Number((await page.locator(".MuiTablePagination-displayedRows").textContent()).split(" of ")[1]);
}
export const range = (page) => page.locator(".MuiTablePagination-displayedRows").textContent();
export const cards = (page) => page.evaluate(() => Object.fromEntries([...document.querySelectorAll('section[aria-label="Order summary"] button[aria-pressed]')].map((b) => { const [l, c] = b.querySelectorAll("span"); return [l.textContent, c.textContent]; })));
export async function apply(page, f) {
  const form = page.getByRole("search", { name: "Filter orders" });
  if ("search" in f) await form.getByLabel("Search by order number").fill(f.search);
  if ("from" in f) await form.getByLabel("Placed from").fill(f.from);
  if ("to" in f) await form.getByLabel("Placed until").fill(f.to);
  for (const [label, v] of [["Status", f.status], ["Shop", f.shop]]) if (v) { await form.getByRole("combobox", { name: label }).click(); await page.getByRole("option", { name: v, exact: true }).click(); }
  await form.getByRole("button", { name: "Apply filters" }).click();
  await settled(page);
}
export const clear = async (page) => { await page.getByRole("button", { name: "Clear" }).click(); await settled(page); };
export async function openOrder(page, number) { await page.getByRole("link", { name: number, exact: true }).click(); await page.getByRole("heading", { level: 1, name: `Order ${number}` }).waitFor(); }
export const back = async (page) => { await page.getByRole("link", { name: "Back to orders" }).click(); await page.getByRole("search", { name: "Filter orders" }).waitFor(); await settled(page); };
export const section = (page, name) => page.getByRole("region", { name, exact: true }).textContent();
export const buttons = async (page) => (await page.getByRole("region", { name: "Order actions" }).getByRole("button").allTextContents()).filter((t) => /order|processing|ready/i.test(t));
export async function shot(page, name, full = true) {
  await page.waitForTimeout(300);
  await page.screenshot({ path: `${OUT}/screenshots/${name}.png`, fullPage: full });
  await page.evaluate(axe);
  const v = await page.evaluate(() => window.axe.run(document, { runOnly: ["wcag2a", "wcag2aa", "wcag21aa", "wcag22aa"] }).then((r) => r.violations.map((x) => x.id)));
  check("accessibility", `automated check of ${name}`, v.length === 0, v.join(","));
}
export function finish(label, sessions) {
  const traffic = sessions.flatMap((s) => s.traffic);
  writeFileSync(`${OUT}/evidence/results-${label}.json`, JSON.stringify(results, null, 1));
  // Without tokens; the bodies of details hold only the invented recipients.
  writeFileSync(`${OUT}/evidence/traffic-${label}.json`, JSON.stringify(traffic.map((t) => ({ ...t, body: undefined, bodyBytes: t.body?.length })), null, 1));
  writeFileSync(new URL(`logs/bodies-${label}.json`, import.meta.url), JSON.stringify(traffic));
  writeFileSync(`${OUT}/evidence/browser-console-${label}.txt`, sessions.flatMap((s) => s.consoleLines).join("\n") + "\n");
  const f = results.filter((r) => r.result === "FAIL").length;
  console.log(`\n${label}: ${results.length - f} passed, ${f} failed`);
}
export const lists = (traffic) => traffic.filter((t) => t.method === "GET" && /\/orders(\/summary)?$/.test(t.path));
export const leaks = (text) => customerData.filter((d) => text?.includes(d));
