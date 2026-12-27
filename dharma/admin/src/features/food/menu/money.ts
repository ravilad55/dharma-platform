/** ₹1,00,000, the highest price of a dish, a size or an add-on. */
export const maxPriceMinor = 10_000_000;

const rupees = new Intl.NumberFormat("en-IN", { maximumFractionDigits: 0 });

/**
 * Rupees as typed, "240" or "1,240.50", in whole paise; null if it is no such amount. It is read digit
 * by digit: 100 * 1.15 is not 115 for a computer, and a price must never be off by a paisa.
 */
export function parseRupees(text: string): number | null {
  const match = /^₹?\s*(\d[\d,]{0,11})(?:\.(\d{1,2}))?$/.exec(text.trim());
  if (!match) return null;
  return Number(match[1]!.replaceAll(",", "") + (match[2] ?? "").padEnd(2, "0"));
}

/** For a text field: "240" or "240.50". */
export function toRupeesText(minor: number): string {
  const paise = minor % 100;
  const whole = String((minor - paise) / 100);
  return paise === 0 ? whole : `${whole}.${String(paise).padStart(2, "0")}`;
}

/** For reading: "₹1,240.50". */
export function formatPaise(minor: number): string {
  const paise = minor % 100;
  const whole = rupees.format((minor - paise) / 100);
  return paise === 0 ? `₹${whole}` : `₹${whole}.${String(paise).padStart(2, "0")}`;
}
