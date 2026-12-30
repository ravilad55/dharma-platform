import { type FoodOrderView, orderViews, referenceProblem, statusesOf } from "./rules";
import type { FoodOrderListQuery } from "./types";

export const pageSizes = [20, 50, 100];
const defaultPageSize = 20;
const guid = /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i;

/** The filters as the user sees them. Times are those of the browser. */
export interface FoodOrderFilterValues {
  outletId: string;
  fulfilment: string;
  paymentMethod: string;
  reference: string;
  /** `yyyy-MM-ddTHH:mm`, both included. */
  from: string;
  to: string;
}

export interface FoodOrderListState extends FoodOrderFilterValues {
  view: FoodOrderView;
  page: number;
  pageSize: number;
}

export const emptyFilters: FoodOrderFilterValues = {
  outletId: "",
  fulfilment: "",
  paymentMethod: "",
  reference: "",
  from: "",
  to: "",
};

/** Null for what is no date and time, such as 31 February. */
function toInstant(local: string, addMinutes = 0): string | null {
  const match = /^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2})$/.exec(local);
  if (!match) return null;
  const [year, month, day, hour, minute] = match.slice(1).map(Number) as [
    number,
    number,
    number,
    number,
    number,
  ];
  const date = new Date(year, month - 1, day, hour, minute);
  if (date.getMonth() !== month - 1 || date.getDate() !== day) return null;
  return new Date(date.getTime() + addMinutes * 60_000).toISOString();
}

export function timeProblems(from: string, to: string): { from?: string; to?: string } {
  const [start, end] = [toInstant(from), toInstant(to, 1)];
  const invalid = "Enter a date and a time.";
  if ((from && !start) || (to && !end)) {
    return { from: from && !start ? invalid : undefined, to: to && !end ? invalid : undefined };
  }
  return start && end && start >= end ? { to: "The end cannot be before the start." } : {};
}

function wholeNumber(text: string | null, fallback: number): number {
  return text && /^[1-9]\d{0,6}$/.test(text) ? Number(text) : fallback;
}

const oneOf = (value: string | null, allowed: string[]) =>
  value && allowed.includes(value) ? value : "";

/** The state of the list is in the page address. What is not valid there is ignored instead of sent. */
export function readListState(params: URLSearchParams): FoodOrderListState {
  const [from, to] = [params.get("from") ?? "", params.get("to") ?? ""];
  const times = timeProblems(from, to);
  const reference = params.get("reference")?.trim() ?? "";
  const outletId = params.get("outlet") ?? "";
  const pageSize = wholeNumber(params.get("pageSize"), defaultPageSize);
  return {
    view: orderViews.find(({ value }) => value === params.get("view"))?.value ?? "open",
    outletId: guid.test(outletId) ? outletId : "",
    fulfilment: oneOf(params.get("fulfilment"), ["delivery", "takeaway"]),
    paymentMethod: oneOf(params.get("payment"), ["cod", "online"]),
    reference: referenceProblem(reference) ? "" : reference,
    from: times.from ? "" : from,
    to: times.to ? "" : to,
    page: wholeNumber(params.get("page"), 1),
    pageSize: pageSizes.includes(pageSize) ? pageSize : defaultPageSize,
  };
}

/** Only what differs from the default is written; the business and anything else are kept. */
export function writeListState(params: URLSearchParams, state: FoodOrderListState) {
  const next = new URLSearchParams(params);
  const values: Record<string, string> = {
    view: state.view === "open" ? "" : state.view,
    outlet: state.outletId,
    fulfilment: state.fulfilment,
    payment: state.paymentMethod,
    reference: state.reference,
    from: state.from,
    to: state.to,
    page: state.page > 1 ? String(state.page) : "",
    pageSize: state.pageSize === defaultPageSize ? "" : String(state.pageSize),
  };
  for (const [name, value] of Object.entries(values)) {
    if (value) next.set(name, value);
    else next.delete(name);
  }
  return next;
}

export function toListQuery(state: FoodOrderListState): FoodOrderListQuery {
  return {
    outletId: state.outletId || undefined,
    status: state.view === "all" ? undefined : statusesOf(state.view).join(","),
    fulfilment: state.fulfilment || undefined,
    paymentMethod: state.paymentMethod || undefined,
    reference: state.reference || undefined,
    from: toInstant(state.from) ?? undefined,
    // The server leaves the end out, so the last chosen minute ends where the next one starts.
    to: toInstant(state.to, 1) ?? undefined,
    page: state.page,
    pageSize: state.pageSize,
  };
}
