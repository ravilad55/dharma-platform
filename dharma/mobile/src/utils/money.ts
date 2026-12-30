const currencySymbols: Record<string, string> = {
  INR: "\u20B9",
};

/**
 * Formats a server-returned money amount for display.
 * Amounts always come from the API (order/cart DTOs); the client never recalculates order totals.
 */
export function formatMoney(amount: number, currency = "INR"): string {
  const value = Number.isFinite(amount) ? amount : 0;
  const formatted = value.toLocaleString("en-IN", {
    minimumFractionDigits: 2,
    maximumFractionDigits: 2,
  });
  const symbol = currencySymbols[currency.toUpperCase()];

  return symbol ? `${symbol}${formatted}` : `${currency} ${formatted}`;
}

/** Every amount of the shop, from the catalogue to an order: like {@link formatMoney}, but without ".00", so one price looks the same on every screen. */
export const formatPrice = (amount: number, currency = "INR") => formatMoney(amount, currency).replace(/\.00$/, "");

/** The whole paise of the food API, calculated without fractions: 24950 is "₹249.50", 10000000 is "₹1,00,000". */
export function formatMinor(minor: number, currency = "INR"): string {
  const paise = minor % 100;
  const amount = `${Math.trunc(minor / 100).toLocaleString("en-IN")}${paise ? `.${String(paise).padStart(2, "0")}` : ""}`;
  const symbol = currencySymbols[currency.toUpperCase()];
  return symbol ? `${symbol}${amount}` : `${currency} ${amount}`;
}
