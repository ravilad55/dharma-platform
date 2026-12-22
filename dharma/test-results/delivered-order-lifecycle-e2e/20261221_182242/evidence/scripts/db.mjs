// Read-only questions to the disposable database.
import { execFileSync } from "node:child_process";
import { readFileSync } from "node:fs";
const read = (f) => readFileSync(new URL(f, import.meta.url), "utf8").trim(), name = read("dbname"), password = read("pw");
if (!/^dharma_it_e2e_\d{8}_[0-9a-f]{12}$/.test(name)) throw new Error("not the disposable database");
export const sql = (q) => execFileSync("docker", ["exec", "-i", "-e", `MYSQL_PWD=${password}`, "dharma-test-mysql-1", "mysql", "-uroot", "-N", "-B", name], { input: `SET SESSION TRANSACTION READ ONLY; ${q}`, encoding: "utf8" }).trim().split("\n").filter(Boolean).map((l) => l.split("\t"));
const tables = sql(`SELECT table_name FROM information_schema.tables WHERE table_schema='${name}' AND table_type='BASE TABLE'`).map((r) => r[0]);
export const tableNames = tables;
export const sums = () => Object.fromEntries(sql(`CHECKSUM TABLE ${tables.map((t) => `\`${t}\``).join(",")}`).map(([t, c]) => [t.split(".")[1], c]));
export const changed = (a, b) => Object.keys(a).filter((t) => a[t] !== b[t]).sort();
const stockTables = tables.filter((t) => t.startsWith("inventory") || /stock/.test(t));
export const stock = () => JSON.stringify(sql(`CHECKSUM TABLE ${stockTables.map((t) => `\`${t}\``).join(",")}`));
export const stockNames = stockTables;
export const records = (id) => {
  const [[history, actions, audits, denied]] = sql(`SELECT (SELECT COUNT(*) FROM order_status_history WHERE OrderId='${id}' AND ToStatus=6),(SELECT COUNT(*) FROM order_action_requests WHERE OrderId='${id}' AND Operation='deliver'),(SELECT COUNT(*) FROM admin_audit_events WHERE TargetId='${id}' AND Action='order.deliver' AND Outcome='Succeeded'),(SELECT COUNT(*) FROM admin_audit_events WHERE TargetId='${id}' AND Action='order.deliver' AND Outcome='Denied')`);
  return { history: +history, actions: +actions, audits: +audits, denied: +denied };
};
