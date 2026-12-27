/** Times of an outlet are times on its door: shown and entered in its own time zone, not the browser's. */

function partsAt(instant: Date, timeZone: string): Record<string, string> {
  const format = new Intl.DateTimeFormat("en-CA", {
    timeZone,
    hourCycle: "h23",
    year: "numeric",
    month: "2-digit",
    day: "2-digit",
    hour: "2-digit",
    minute: "2-digit",
    second: "2-digit",
  });
  return Object.fromEntries(format.formatToParts(instant).map((part) => [part.type, part.value]));
}

/** How far the clock at the outlet is ahead of UTC at that instant, in milliseconds. */
function offsetAt(instant: number, timeZone: string): number {
  const p = partsAt(new Date(instant), timeZone);
  const local = Date.UTC(+p.year!, +p.month! - 1, +p.day!, +p.hour!, +p.minute!, +p.second!);
  return local - Math.floor(instant / 1000) * 1000;
}

const localPattern = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}$/;

/**
 * The instant at which the clock of the outlet shows `local` (`yyyy-MM-ddTHH:mm`, as a date and time
 * field gives it), or null if there is none: unreadable, or skipped when the clocks go forward.
 */
export function instantAt(local: string, timeZone: string): string | null {
  const asUtc = localPattern.test(local) ? Date.parse(`${local}:00Z`) : NaN;
  if (Number.isNaN(asUtc)) return null;
  const day = 86_400_000;
  for (const near of [asUtc - day, asUtc + day]) {
    const instant = asUtc - offsetAt(near, timeZone);
    if (instant + offsetAt(instant, timeZone) === asUtc) return new Date(instant).toISOString();
  }
  return null;
}

export function formatInstant(value: string, timeZone: string): string {
  return new Intl.DateTimeFormat(undefined, {
    dateStyle: "medium",
    timeStyle: "short",
    timeZone,
  }).format(new Date(value));
}

/** A calendar date (`yyyy-MM-dd`). It has no time zone, so it must not move by a day in any. */
export function formatDay(value: string): string {
  return new Intl.DateTimeFormat(undefined, { dateStyle: "medium", timeZone: "UTC" }).format(
    new Date(`${value}T00:00:00Z`),
  );
}
