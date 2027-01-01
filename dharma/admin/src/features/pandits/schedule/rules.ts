import { isAxiosError } from "axios";

import { type ApiProblem, getErrorCode } from "@/api/errors";
import { dayLabels, days, labelOf } from "@/features/food/labels";

import { entryKindLabels } from "./labels";
import type {
  CalendarEntryInput,
  EntryKind,
  PanditSchedule,
  ScheduleAction,
  ScheduleChange,
  Weekday,
  WorkingPeriod,
} from "./types";

/**
 * Client-side copies of the server's rules (ScheduleLimits, ServiceArea and PerformedPoojas), so that most mistakes
 * are caught before a request. They were decided for phases 4A and 4B. The server checks everything again.
 */
export const limits = {
  stepMinutes: 15,
  periodsPerDay: 6,
  daysAhead: 400,
  travelBufferMinutes: 240,
  wholeDays: 60,
  unavailable: 200,
  specialHours: 200,
  postalCodes: 200,
  poojas: 200,
};

const minutesPerDay = 24 * 60;

export const minutesOf = (time: string) => Number(time.slice(0, 2)) * 60 + Number(time.slice(3));
export const timeOf = (minutes: number) =>
  `${String(Math.floor(minutes / 60)).padStart(2, "0")}:${String(minutes % 60).padStart(2, "0")}`;

const steps = Array.from({ length: minutesPerDay / limits.stepMinutes + 1 }, (_, index) =>
  timeOf(index * limits.stepMinutes),
);
export const startTimes = steps.slice(0, -1);
export const endTimes = steps.slice(1);
export const travelBuffers = Array.from(
  { length: limits.travelBufferMinutes / limits.stepMinutes + 1 },
  (_, index) => index * limits.stepMinutes,
);

export function describeDuration(minutes: number): string {
  if (minutes === 0) return "None";
  const [hours, rest] = [Math.floor(minutes / 60), minutes % 60];
  return [
    hours > 0 ? `${hours} ${hours === 1 ? "hour" : "hours"}` : "",
    rest > 0 ? `${rest} minutes` : "",
  ]
    .filter(Boolean)
    .join(" ");
}

export const counted = (count: number, one: string, many = `${one}s`) =>
  `${count} ${count === 1 ? one : many}`;

// ---- dates: plain calendar dates, which no time zone may move ----

const dayLength = 86_400_000;
const parse = (date: string) => Date.parse(`${date}T00:00:00Z`);
export const addDays = (date: string, count: number) =>
  new Date(parse(date) + count * dayLength).toISOString().slice(0, 10);
export const isDate = (value: string) =>
  /^\d{4}-\d{2}-\d{2}$/.test(value) && !Number.isNaN(parse(value));
export const weekdayOf = (date: string): Weekday =>
  days[(new Date(parse(date)).getUTCDay() + 6) % 7]!;

/** The date on the clock of the schedule, not the one of this computer. */
export function todayIn(timeZone: string, now = new Date()): string {
  try {
    return new Intl.DateTimeFormat("en-CA", { timeZone }).format(now);
  } catch {
    // The server knows a zone that this browser does not. It checks the date anyway.
    return now.toISOString().slice(0, 10);
  }
}

const dateFormat = new Intl.DateTimeFormat(undefined, {
  weekday: "short",
  day: "numeric",
  month: "short",
  year: "numeric",
  timeZone: "UTC",
});
export const formatDate = (date: string) => dateFormat.format(parse(date));

// ---- one day: the order of the server's calculation ----

interface Span {
  from: number;
  until: number;
}
export interface DayPlan {
  regular: Span[];
  special: Span[];
  unavailable: Span[];
  /** The whole-day exception that applies. */
  off: EntryKind | null;
  /** What is left: weekly hours, plus special hours, minus everything unavailable. */
  working: Span[];
}

const spanOf = ({ from, until }: { from: string | null; until: string | null }): Span => ({
  from: minutesOf(from ?? "00:00"),
  until: minutesOf(until ?? "24:00"),
});

function join(spans: Span[]): Span[] {
  const joined: Span[] = [];
  for (const span of spans.toSorted((a, b) => a.from - b.from)) {
    const last = joined.at(-1);
    if (last && span.from <= last.until) last.until = Math.max(last.until, span.until);
    else joined.push({ ...span });
  }
  return joined;
}

function without(open: Span[], closed: Span[]): Span[] {
  return closed.reduce<Span[]>(
    (rest, gap) =>
      rest.flatMap(({ from, until }) =>
        [
          { from, until: Math.min(until, gap.from) },
          { from: Math.max(from, gap.until), until },
        ].filter((part) => part.from < part.until),
      ),
    open,
  );
}

export const hasTimes = (kind: EntryKind) => kind === "unavailable" || kind === "special_hours";

/** What applies on one date. It explains the schedule; free times are only ever calculated by the server. */
export function planOf(
  { periods, entries }: { periods: WorkingPeriod[]; entries: CalendarEntryInput[] },
  date: string,
): DayPlan {
  const weekday = weekdayOf(date);
  const regular = periods.filter(({ day }) => day === weekday).map(spanOf);
  const onDay = entries.filter((entry) => entry.firstDate <= date && date <= entry.lastDate);
  const special = onDay.filter(({ kind }) => kind === "special_hours").map(spanOf);
  const unavailable = onDay.filter(({ kind }) => kind === "unavailable").map(spanOf);
  const off = onDay.find(({ kind }) => !hasTimes(kind))?.kind ?? null;
  return {
    regular,
    special,
    unavailable,
    off,
    working: off ? [] : without(join([...regular, ...special]), unavailable),
  };
}

export const describeSpans = (spans: Span[], none = "Not working") =>
  spans.map(({ from, until }) => `${timeOf(from)}–${timeOf(until)}`).join(", ") || none;

export function describeEntry(entry: CalendarEntryInput): string {
  const dates =
    entry.firstDate === entry.lastDate
      ? formatDate(entry.firstDate)
      : `${formatDate(entry.firstDate)} to ${formatDate(entry.lastDate)}`;
  return entry.from && entry.until ? `${dates}, ${entry.from}–${entry.until}` : dates;
}

// ---- input ----

export interface DraftPeriod {
  key: string;
  day: Weekday;
  from: string;
  until: string;
}

/** Per period, by its key. Empty if the week can be sent. */
export function problemsOfWeek(periods: DraftPeriod[]): Map<string, string> {
  const problems = new Map<string, string>();
  for (const day of days) {
    const ofDay = periods
      .filter((period) => period.day === day)
      .toSorted((a, b) => a.from.localeCompare(b.from));
    let latest = "";
    for (const { key, from, until } of ofDay) {
      if (!from || !until) problems.set(key, "Choose both times.");
      else if (from >= until) problems.set(key, "The end must be after the start.");
      // Periods may touch each other.
      else if (from < latest) problems.set(key, "This overlaps another period of the day.");
      if (from && until > latest) latest = until;
    }
  }
  return problems;
}

export type EntryProblems = Partial<Record<"firstDate" | "lastDate" | "from" | "until", string>>;

export function problemsOfEntry(entry: CalendarEntryInput, today: string): EntryProblems {
  const problems: EntryProblems = {};
  const last = addDays(today, limits.daysAhead);
  const outside = `Choose a day from today up to ${limits.daysAhead} days ahead.`;
  const isOutside = (date: string) => date < today || date > last;
  if (!isDate(entry.firstDate)) problems.firstDate = "Choose a day.";
  else if (isOutside(entry.firstDate)) problems.firstDate = outside;
  if (hasTimes(entry.kind)) {
    if (!entry.from) problems.from = "Choose a time.";
    if (!entry.until) problems.until = "Choose a time.";
    else if (entry.from && entry.from >= entry.until)
      problems.until = "The end must be after the start.";
  } else if (!isDate(entry.lastDate)) problems.lastDate = "Choose a day.";
  else if (entry.lastDate < entry.firstDate)
    problems.lastDate = "The last day must not be before the first.";
  else if (isOutside(entry.lastDate)) problems.lastDate = outside;
  return problems;
}

/** How many of each kind there are, against the limits of the server. */
export function usageOf({ entries }: PanditSchedule) {
  const count = (matches: (kind: EntryKind) => boolean) =>
    entries.filter(({ kind }) => matches(kind)).length;
  return [
    `${count((kind) => !hasTimes(kind))} of ${limits.wholeDays} days off and holidays`,
    `${count((kind) => kind === "unavailable")} of ${limits.unavailable} unavailable times`,
    `${count((kind) => kind === "special_hours")} of ${limits.specialHours} special hours`,
  ].join(", ");
}

const named = (values: string[]) => {
  const listed = values.slice(0, 5).map((value) => value.slice(0, 20));
  return (
    listed.join(", ") +
    (values.length > listed.length ? ` and ${values.length - listed.length} more` : "")
  );
};

export const isPostalCode = (value: string) => /^[1-9][0-9]{5}$/.test(value);

/** PIN codes as people type or paste them. Nothing is dropped silently: a wrong or repeated one refuses the input. */
export function readPostalCodes(
  text: string,
  present: string[],
): { codes: string[]; problem: string | null } {
  const entries = text.split(/[\s,;]+/).filter(Boolean);
  const invalid = entries.filter((entry) => !isPostalCode(entry));
  const seen = new Set(present);
  const repeated: string[] = [];
  for (const entry of entries) {
    if (seen.has(entry) && !repeated.includes(entry)) repeated.push(entry);
    seen.add(entry);
  }
  const problem =
    entries.length === 0
      ? "Enter at least one PIN code."
      : invalid.length > 0
        ? `Not a PIN code: ${named(invalid)}. A PIN code has six digits and does not start with 0.`
        : repeated.length > 0
          ? `In the list already, or entered twice: ${named(repeated)}.`
          : seen.size > limits.postalCodes
            ? `Use at most ${limits.postalCodes} PIN codes. There would be ${seen.size}.`
            : null;
  return { codes: problem ? [] : entries, problem };
}

// ---- answers ----

/**
 * The ceremonies that stand in the way of a change (409 `schedule_time_reserved`). Only dates and times are taken from
 * the server's text; nothing else of it is shown.
 */
export function reservedTimesOf(error: unknown): string[] {
  if (getErrorCode(error) !== "schedule_time_reserved" || !isAxiosError<ApiProblem>(error))
    return [];
  return (
    error.response?.data?.detail?.match(
      /\d{4}-\d{2}-\d{2} \d{2}:\d{2}–(?:\d{4}-\d{2}-\d{2} )?\d{2}:\d{2}/g,
    ) ?? []
  );
}

/** `09:00` of an instant with an offset, as the clock at the place of the ceremony shows it. */
export const clockOf = (instant: string) => instant.slice(11, 16);

/** The short text of the history in words. What is not understood is shown as it is, never hidden. */
export function describeSummary(action: ScheduleAction, summary: string): string {
  if (action === "hours_changed") {
    if (summary === "none") return "No working hours";
    const lines = summary.split("; ").map((part) => {
      const day = days.find((name) => part.startsWith(`${name.slice(0, 3)} `));
      return (
        day && `${dayLabels[day]}: ${part.slice(4).replaceAll(" ", ", ").replaceAll("-", "–")}`
      );
    });
    return lines.every(Boolean) ? lines.join("\n") : summary;
  }
  if (action === "entry_added" || action === "entry_cancelled") {
    const match =
      /^(\w+) (\d{4}-\d{2}-\d{2})(?: to (\d{4}-\d{2}-\d{2}))?(?: (\d{2}:\d{2})-(\d{2}:\d{2}))?$/.exec(
        summary,
      );
    if (!match) return summary;
    const [, kind, firstDate, lastDate, from, until] = match;
    return `${labelOf(entryKindLabels, kind as EntryKind)}: ${describeEntry({
      kind: kind as EntryKind,
      firstDate: firstDate!,
      lastDate: lastDate ?? firstDate!,
      from: from ?? null,
      until: until ?? null,
    })}`;
  }
  return summary;
}

/** What applied before, from the history itself. Null where a change has no state before it. */
export function stateBefore(changes: ScheduleChange[], index: number): string | null {
  const { action } = changes[index]!;
  if (action !== "hours_changed" && action !== "settings_changed") return null;
  const previous = changes.slice(index + 1).find((change) => change.action === action);
  if (previous) return describeSummary(action, previous.summary);
  return action === "hours_changed" ? "No working hours" : "As it was set up at the beginning";
}
