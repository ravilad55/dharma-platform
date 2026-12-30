import { z } from "zod";

import { getErrorCode, getErrorMessage, normalizeApiError } from "@/api/errors";

import { options } from "../labels";
import { isOutcomeUnknown, isStale } from "../rules";
import { cancellationReasonLabels, rejectionReasonLabels, statusText } from "./labels";
import type { FoodFulfilment, FoodOrderStatus, FoodOrderStep } from "./types";

/** The states in which somebody still has work with an order, in the order of the work. */
export const openStatuses: FoodOrderStatus[] = [
  "placed",
  "accepted",
  "preparing",
  "ready_for_pickup",
  "ready_for_dispatch",
  "dispatched",
];
const endedStatuses: FoodOrderStatus[] = ["completed", "rejected", "expired", "cancelled"];
export const orderStatuses = [...openStatuses, ...endedStatuses];

/** What the list can be narrowed to. */
export type FoodOrderView = "open" | FoodOrderStatus | "all";
export const orderViews: { value: FoodOrderView; label: string }[] = [
  { value: "open", label: "Open" },
  ...orderStatuses.map((status) => ({ value: status, label: statusText(status) })),
  { value: "all", label: "All" },
];

export function statusesOf(view: FoodOrderView): FoodOrderStatus[] {
  if (view === "all") return orderStatuses;
  return view === "open" ? openStatuses : [view];
}

/** The columns of the kitchen board. */
export const kitchenColumns: { title: string; statuses: FoodOrderStatus[] }[] = [
  { title: "New and accepted", statuses: ["placed", "accepted"] },
  { title: "Preparing", statuses: ["preparing"] },
  { title: "Ready", statuses: ["ready_for_pickup", "ready_for_dispatch"] },
];

/** Steps that a tap on the board carries out. The others need a reason or a question first. */
export const kitchenSteps: FoodOrderStep[] = [
  "accept",
  "start_preparing",
  "ready_for_pickup",
  "ready_for_dispatch",
];

/** The time that is left, as short as it can be read from across a kitchen. */
export function timeLeft(milliseconds: number): string {
  if (milliseconds <= 0) return "Time is over";
  const seconds = Math.ceil(milliseconds / 1000);
  return seconds < 60 ? `${seconds} s left` : `${Math.floor(seconds / 60)} min left`;
}

export function elapsed(milliseconds: number): string {
  const minutes = Math.max(0, Math.floor(milliseconds / 60_000));
  if (minutes < 60) return `${minutes} min`;
  const hours = Math.floor(minutes / 60);
  return hours < 24 ? `${hours} h ${minutes % 60} min` : `${Math.floor(hours / 24)} d`;
}

export function rejectionReasons(fulfilment: FoodFulfilment) {
  return options(rejectionReasonLabels).filter(
    ({ value }) => value !== "cannot_deliver" || fulfilment === "delivery",
  );
}

export function cancellationReasons(fulfilment: FoodFulfilment) {
  return options(cancellationReasonLabels).filter(
    ({ value }) => value !== "not_collected" || fulfilment === "takeaway",
  );
}

export const orderNoteLimit = 300;

const note = z.string().trim().max(orderNoteLimit, `Use ${orderNoteLimit} characters or fewer.`);
export const orderNoteSchema = z.object({ reason: z.string(), note });
export const orderEndSchema = z
  .object({ reason: z.string().min(1, "Choose a reason."), note })
  .refine((values) => values.reason !== "other" || values.note !== "", {
    path: ["note"],
    message: 'The reason "Other" needs a note.',
  });
export type OrderNoteValues = z.infer<typeof orderNoteSchema>;

/** `FOOD-7K3M` or only `7K3M`, as the server reads it. */
export function referenceProblem(text: string): string | undefined {
  return /^(?:FOOD-)?[0-9A-HJKMNP-TV-Z]{0,10}$/i.test(text.trim())
    ? undefined
    : "Enter the reference or its beginning, for example FOOD-7K3M.";
}

/** Why a step was not carried out, and what is known about the order now. */
export function stepFailure(error: unknown): string {
  if (isStale(error)) {
    return "Somebody else changed this order first, so your step was not carried out. Look at the order as it is now, then decide again.";
  }
  const status = normalizeApiError(error).status;
  if (isOutcomeUnknown(error) || (status !== undefined && status >= 500 && !getErrorCode(error))) {
    return "No answer arrived, so it is not known whether this was saved. The order is read again: check its state before you go on.";
  }
  return getErrorMessage(error);
}

/** Steps that need a note or a second look. The others are carried out at once. */
const dialogSteps = ["reject", "cancel", "dispatch", "complete"] as const;
export type DialogStep = (typeof dialogSteps)[number];

export function isDialogStep(step: string): step is DialogStep {
  return (dialogSteps as readonly string[]).includes(step);
}
