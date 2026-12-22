import { startOfDay } from "./format";
import { searchProblem } from "./rules";
import {
  type KnownOrderStatus,
  type OrderFilter,
  type OrderListQuery,
  orderStatuses,
} from "./types";

export const pageSizes = [10, 20, 50, 100];
const defaultPageSize = 20;

const guid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/** The filters as the user sees them. Days are whole days in the browser's time zone, both included. */
export interface OrderFilterValues {
  search: string;
  status: "" | `${KnownOrderStatus}`;
  from: string;
  to: string;
  shopId: string;
}

export interface OrderListState extends OrderFilterValues {
  page: number;
  pageSize: number;
}

export const emptyFilters: OrderFilterValues = {
  search: "",
  status: "",
  from: "",
  to: "",
  shopId: "",
};

/** Why the chosen days are refused, by field. */
export function dayProblems(from: string, to: string): { from?: string; to?: string } {
  const start = from ? startOfDay(from) : null;
  const end = to ? startOfDay(to, 1) : null;
  if ((from && !start) || (to && !end)) {
    const message = "Enter a valid date.";
    return { from: from && !start ? message : undefined, to: to && !end ? message : undefined };
  }
  if (start && end && new Date(start) >= new Date(end)) {
    return { to: "The end cannot be before the start." };
  }
  return {};
}

function wholeNumber(text: string | null, fallback: number): number {
  return text && /^[1-9]\d{0,6}$/.test(text) ? Number(text) : fallback;
}

/**
 * The list's state is kept in the page address, so that "Back", a reload and a link show the same list. What is not
 * valid there is ignored instead of sent. An owner's shop is chosen on the page, so `shopId` filters for administrators only.
 */
export function readListState(params: URLSearchParams, isAdmin: boolean): OrderListState {
  const search = params.get("search")?.trim() ?? "";
  const status = orderStatuses.find((code) => String(code) === params.get("status"));
  const from = params.get("from") ?? "";
  const to = params.get("to") ?? "";
  const days = dayProblems(from, to);
  const shopId = params.get("shopId") ?? "";
  const pageSize = wholeNumber(params.get("pageSize"), defaultPageSize);
  return {
    search: searchProblem(search) ? "" : search,
    status: status ? `${status}` : "",
    from: days.from ? "" : from,
    to: days.to ? "" : to,
    shopId: isAdmin && guid.test(shopId) ? shopId.toLowerCase() : "",
    page: wholeNumber(params.get("page"), 1),
    pageSize: pageSizes.includes(pageSize) ? pageSize : defaultPageSize,
  };
}

/** The address of a state. Only what differs from the default is written; other parameters are kept. */
export function writeListState(params: URLSearchParams, state: OrderListState, isAdmin: boolean) {
  const next = new URLSearchParams(params);
  const values: Record<string, string> = {
    search: state.search,
    status: state.status,
    from: state.from,
    to: state.to,
    page: state.page > 1 ? String(state.page) : "",
    pageSize: state.pageSize === defaultPageSize ? "" : String(state.pageSize),
    ...(isAdmin ? { shopId: state.shopId } : {}),
  };
  for (const [name, value] of Object.entries(values)) {
    if (value) next.set(name, value);
    else next.delete(name);
  }
  return next;
}

/** What the summary is asked for: the state without its status and page. */
export function toFilter(state: OrderFilterValues): OrderFilter {
  return {
    search: state.search || undefined,
    from: (state.from && startOfDay(state.from)) || undefined,
    // The server excludes the end, so the last chosen day ends where the next one starts.
    to: (state.to && startOfDay(state.to, 1)) || undefined,
    shopId: state.shopId || undefined,
  };
}

export function toListQuery(state: OrderListState): OrderListQuery {
  return {
    ...toFilter(state),
    status: orderStatuses.find((code) => `${code}` === state.status),
    page: state.page,
    pageSize: state.pageSize,
  };
}
