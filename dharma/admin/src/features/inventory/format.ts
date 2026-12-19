import type {
  InventoryMovement,
  InventoryUnit,
  KnownMovementType,
  MovementActor,
  MovementType,
  StockStatus,
} from "./types";

/**
 * Display labels only. The server decides every status and quantity; an unknown code is never guessed
 * into a known one.
 */
const stockStatusLabels: Record<string, string> = {
  not_configured: "Not configured",
  shortage: "Shortage",
  out_of_stock: "Out of stock",
  low_stock: "Low stock",
  in_stock: "In stock",
};

export function stockStatusLabel(status: StockStatus): string {
  return stockStatusLabels[status] ?? status;
}

const unitLabels: Record<string, { one: string; many: string }> = {
  piece: { one: "Piece", many: "Pieces" },
  pack: { one: "Pack", many: "Packs" },
};

export function unitLabel(unit: InventoryUnit): string {
  return unitLabels[unit]?.one ?? unit;
}

export function unitPlural(unit: InventoryUnit | null): string {
  if (unit === null) return "units";
  return unitLabels[unit]?.many.toLowerCase() ?? unit;
}

export const movementTypeLabels: Record<KnownMovementType, string> = {
  opening_stock: "Opening stock",
  receipt: "Receipt",
  adjustment: "Adjustment",
  damage: "Damage",
  wastage: "Wastage",
  reserved: "Reserved",
  released: "Released",
  dispatched: "Dispatched",
};

/**
 * The label of a code, or one that says it is unknown and, if that tells more, shows the code. Only own
 * properties count, so a code such as "constructor" is unknown too.
 */
function labelOf(labels: Record<string, string>, code: string, unknown: string): string {
  const label = Object.hasOwn(labels, code) ? labels[code] : undefined;
  return label ?? (code === "" || code === "unknown" ? unknown : `${unknown} (${code})`);
}

export function movementTypeLabel(type: MovementType): string {
  return labelOf(movementTypeLabels, type, "Unknown type");
}

/** Reason codes of doc 28 §6.2, and the two that follow from an order (InventoryReasons.ForRelease). */
const reasonLabels: Record<string, string> = {
  found: "Found",
  lost: "Lost",
  returned_to_supplier: "Returned to supplier",
  stock_count: "Stock count",
  entry_error: "Entry error",
  other: "Other",
  damaged: "Damaged",
  broken: "Broken",
  contaminated: "Contaminated",
  wilted: "Wilted",
  spoiled: "Spoiled",
  unsold_discarded: "Unsold, discarded",
  order_cancelled: "Order cancelled",
  reservation_expired: "Reservation expired",
};

export function reasonLabel(reason: string): string {
  return labelOf(reasonLabels, reason, "Unknown reason");
}

/**
 * Who made a change. A shop owner never learns which administrator it was (doc 28 §12, D5), so the
 * owner's view names the role only. Customers, the system and unknown actors only ever have these words.
 */
export function actorLabel(actor: MovementActor, viewer: "admin" | "shop"): string {
  switch (actor) {
    case "admin":
      return viewer === "admin" ? "Administrator" : "Dharma administrator";
    case "partner":
      return "Shop owner";
    case "customer":
      return "Customer";
    case "system":
      return "System";
    default:
      return "Unknown";
  }
}

/**
 * The name to show for a movement, if any: administrators see who of the staff made a change (doc 28 D5). The
 * server sends no other name; if one arrived, it would not be shown.
 */
export function visibleActorName(
  movement: Pick<InventoryMovement, "actor" | "actorName">,
  viewer: "admin" | "shop",
): string | null {
  const isStaff = movement.actor === "admin" || movement.actor === "partner";
  return viewer === "admin" && isStaff ? movement.actorName : null;
}

const quantityFormat = new Intl.NumberFormat("en-IN");

export function formatQuantity(value: number): string {
  return quantityFormat.format(value);
}

/** A change with its sign: "+50", "−3" (minus sign), "0". */
export function formatSignedQuantity(value: number): string {
  if (value > 0) return `+${quantityFormat.format(value)}`;
  if (value < 0) return `\u2212${quantityFormat.format(-value)}`;
  return "0";
}

export const expectedQuantityExplanation =
  "The expected quantity is the current quantity recorded in Dharma. Enter the quantity physically counted in the shop.";

/** What a count would change, in words, so that the direction never depends on a colour or a sign. */
export function countOutcomeText(difference: number, units: string): string {
  if (difference > 0) return `Stock will increase by ${formatQuantity(difference)} ${units}.`;
  if (difference < 0) return `Stock will decrease by ${formatQuantity(-difference)} ${units}.`;
  return "No stock adjustment is required. The physical count will still be recorded.";
}

export type Direction = "increase" | "decrease" | "none";

/** Direction of a change of the on-hand quantity, from its sign only. */
export function directionOf(delta: number): Direction {
  return delta > 0 ? "increase" : delta < 0 ? "decrease" : "none";
}

const dateTimeFormat = new Intl.DateTimeFormat(undefined, {
  dateStyle: "medium",
  timeStyle: "short",
});

export function formatDateTime(value: string): string {
  return dateTimeFormat.format(new Date(value));
}

const localDateTime = /^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2})$/;
const pad = (value: number) => String(value).padStart(2, "0");

/**
 * Converts the value of a `datetime-local` field ("2026-12-16T09:30", the browser's local time) into
 * an exact moment with the local offset, e.g. "2026-12-16T09:30:00+05:30". The server refuses times
 * without an offset. Null for an empty or malformed value, or a time that does not exist locally.
 */
export function toOffsetDateTime(local: string): string | null {
  const match = localDateTime.exec(local);
  if (!match) return null;
  const [year, month, day, hour, minute] = match.slice(1).map(Number) as [
    number,
    number,
    number,
    number,
    number,
  ];
  const date = new Date(year, month - 1, day, hour, minute);
  // A time skipped by a daylight-saving change, or an impossible date such as 31 February, moves.
  if (
    date.getFullYear() !== year ||
    date.getMonth() !== month - 1 ||
    date.getDate() !== day ||
    date.getHours() !== hour ||
    date.getMinutes() !== minute
  ) {
    return null;
  }
  const offsetMinutes = -date.getTimezoneOffset();
  const sign = offsetMinutes >= 0 ? "+" : "-";
  const absolute = Math.abs(offsetMinutes);
  return `${local}:00${sign}${pad(Math.floor(absolute / 60))}:${pad(absolute % 60)}`;
}

/**
 * The figures before and after a change of on hand by `change` units, as estimates from the stock as last read:
 * on hand, the units reserved for orders (never changed by a stock change) and what is available.
 */
export function estimateRows(
  stock: { onHand: number; reserved: number | null; available: number | null },
  change: number,
  units: string,
): { label: string; value: string }[] {
  const reserved = stock.reserved ?? 0;
  const available = stock.available ?? stock.onHand - reserved;
  return [
    {
      label: "On hand",
      value: `${formatQuantity(stock.onHand)} → ${formatQuantity(stock.onHand + change)} ${units} (estimate)`,
    },
    { label: "Reserved for orders", value: `${formatQuantity(reserved)} ${units} (not changed)` },
    {
      label: "Available",
      value: `${formatQuantity(available)} → ${formatQuantity(available + change)} ${units} (estimate)`,
    },
  ];
}
