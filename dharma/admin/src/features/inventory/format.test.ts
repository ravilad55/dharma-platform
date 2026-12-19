import {
  actorLabel,
  directionOf,
  formatSignedQuantity,
  movementTypeLabel,
  reasonLabel,
  stockStatusLabel,
  toOffsetDateTime,
  visibleActorName,
} from "./format";
import { knownMovementTypes } from "./types";

describe("toOffsetDateTime", () => {
  it("adds the browser's offset, so the server receives an exact moment", () => {
    const result = toOffsetDateTime("2026-12-16T09:30");
    expect(result).toMatch(/^2026-12-16T09:30:00[+-]\d{2}:\d{2}$/);
    // The same moment as the browser's local time.
    expect(new Date(result!).getTime()).toBe(new Date(2026, 11, 16, 9, 30).getTime());
  });

  it("refuses empty, malformed and impossible values", () => {
    expect(toOffsetDateTime("")).toBeNull();
    expect(toOffsetDateTime("2026-12-16")).toBeNull();
    expect(toOffsetDateTime("2026-12-16T09:30:00Z")).toBeNull();
    expect(toOffsetDateTime("2026-02-31T09:30")).toBeNull();
  });
});

describe("labels", () => {
  it("shows the known codes in words and an unknown status as it is", () => {
    expect(stockStatusLabel("low_stock")).toBe("Low stock");
    expect(stockStatusLabel("future_status")).toBe("future_status");
    expect(movementTypeLabel("opening_stock")).toBe("Opening stock");
  });

  it("has a label of its own for every movement type and every reason of the server", () => {
    const types = knownMovementTypes.map(movementTypeLabel);
    expect(types).toEqual([
      "Opening stock",
      "Receipt",
      "Adjustment",
      "Damage",
      "Wastage",
      "Reserved",
      "Released",
      "Dispatched",
    ]);
    // InventoryReasons.cs, every constant.
    const reasons = [
      ...["found", "lost", "returned_to_supplier", "entry_error", "other", "stock_count"],
      ...["damaged", "broken", "contaminated", "wilted", "spoiled", "unsold_discarded"],
      ...["order_cancelled", "reservation_expired"],
    ].map(reasonLabel);
    expect(new Set(reasons).size).toBe(14);
    expect(reasons.filter((label) => label.startsWith("Unknown"))).toEqual([]);
    expect(reasonLabel("order_cancelled")).toBe("Order cancelled");
    expect(reasonLabel("reservation_expired")).toBe("Reservation expired");
  });

  it("says that an unknown type or reason is unknown, also for names every object has", () => {
    expect(movementTypeLabel("unknown")).toBe("Unknown type");
    expect(movementTypeLabel("customer_return")).toBe("Unknown type (customer_return)");
    expect(movementTypeLabel("constructor")).toBe("Unknown type (constructor)");
    expect(reasonLabel("toString")).toBe("Unknown reason (toString)");
    expect(actorLabel("courier", "admin")).toBe("Unknown");
  });

  it("names only staff, and only to administrators", () => {
    const named = (actor: string, viewer: "admin" | "shop") =>
      visibleActorName({ actor, actorName: "Asha" }, viewer);
    expect(named("admin", "admin")).toBe("Asha");
    expect(named("partner", "admin")).toBe("Asha");
    for (const actor of ["customer", "system", "unknown", "courier"])
      expect(named(actor, "admin")).toBeNull();
    for (const actor of ["admin", "partner", "customer"]) expect(named(actor, "shop")).toBeNull();
  });

  it("names an administrator to owners only by role", () => {
    expect(actorLabel("admin", "admin")).toBe("Administrator");
    expect(actorLabel("admin", "shop")).toBe("Dharma administrator");
    expect(actorLabel("partner", "shop")).toBe("Shop owner");
  });

  it("signs quantities and reads the direction from the sign only", () => {
    expect(formatSignedQuantity(50)).toBe("+50");
    expect(formatSignedQuantity(-3)).toBe("\u22123");
    expect(formatSignedQuantity(0)).toBe("0");
    expect(directionOf(5)).toBe("increase");
    expect(directionOf(-5)).toBe("decrease");
    expect(directionOf(0)).toBe("none");
  });
});
