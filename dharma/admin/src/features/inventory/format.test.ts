import {
  actorLabel,
  directionOf,
  formatSignedQuantity,
  movementTypeLabel,
  stockStatusLabel,
  toOffsetDateTime,
} from "./format";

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
  it("shows the known codes in words and an unknown code as it is", () => {
    expect(stockStatusLabel("low_stock")).toBe("Low stock");
    expect(stockStatusLabel("future_status")).toBe("future_status");
    expect(movementTypeLabel("opening_stock")).toBe("Opening stock");
    expect(movementTypeLabel("dispatched")).toBe("dispatched");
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
