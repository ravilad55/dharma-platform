import { z } from "zod";

import { formatQuantity, reasonLabel } from "./format";
import {
  type AdjustmentReason,
  type AdjustmentRequest,
  decreaseReasons,
  increaseReasons,
  type OpeningStockRequest,
  type ReceiptRequest,
  type StockCountRequest,
  type WriteOffReason,
  type WriteOffRequest,
  type WriteOffType,
  writeOffReasons,
  writeOffTypes,
} from "./types";

/**
 * Client-side copies of the server's inventory rules (InventoryRules, InventoryAdministrationService and
 * ShopAdministrationService.ContainsContactDetails), so that most mistakes are caught before a request.
 * The server checks everything again and stays authoritative: its field messages land on the same fields.
 */
export const inventoryLimits = {
  maxQuantity: 1_000_000,
  /** The threshold's only limit is the column's (doc 28 §19.4). */
  maxThreshold: 2_147_483_647,
  note: 500,
  referenceNumber: 100,
  /** ShopRules.PhoneLikeDigitCount. */
  phoneLikeDigits: 7,
} as const;

export const wholeNumberMessage = "Enter a whole number of pieces or packs.";
export const openingQuantityMissingMessage =
  "Quantity is required. Enter 0 if there is no stock yet.";
export const receiptQuantityMissingMessage = "Quantity is required.";

/**
 * A whole number typed as plain ASCII digits, or null. Fractions, signs, exponents and digits of other
 * scripts are refused, so the body always carries an exact JSON integer, never a numeric string.
 */
export function parseWholeNumber(text: string): number | null {
  const trimmed = text.trim();
  if (!/^[0-9]+$/.test(trimmed)) return null;
  const value = Number(trimmed);
  return Number.isSafeInteger(value) ? value : null;
}

/** The server's range message (InventoryAdministrationService.Range). */
export function rangeMessage(min: number): string {
  return `Enter a number from ${min} to ${inventoryLimits.maxQuantity}.`;
}

const negativeWhole = /^\s*-\s*[0-9]+\s*$/;
const longWhole = /^\s*[0-9]{16,}\s*$/;

/**
 * Why a typed quantity is refused, or null if it is a whole number from `min` to the maximum. Missing is
 * never read as 0: the field must be filled in.
 */
export function quantityProblem(text: string, min: number, missingMessage: string): string | null {
  if (text.trim() === "") return missingMessage;
  if (negativeWhole.test(text) || longWhole.test(text)) return rangeMessage(min);
  const value = parseWholeNumber(text);
  if (value === null) return wholeNumberMessage;
  return value < min || value > inventoryLimits.maxQuantity ? rangeMessage(min) : null;
}

export const thresholdRangeMessage = `Enter a number from 0 to ${inventoryLimits.maxThreshold}, or leave it empty.`;

/** Why a typed low-stock threshold is refused, or null (blank is allowed: no threshold). */
export function thresholdProblem(text: string): string | null {
  if (text.trim() === "") return null;
  if (negativeWhole.test(text) || longWhole.test(text)) return thresholdRangeMessage;
  const value = parseWholeNumber(text);
  if (value === null) return wholeNumberMessage;
  return value > inventoryLimits.maxThreshold ? thresholdRangeMessage : null;
}

const decimalDigit = /\p{Nd}/u;

/**
 * The value of a decimal digit (one UTF-16 unit, as .NET's char.GetNumericValue reads it). Unicode encodes
 * every set of decimal digits as ten consecutive code points from 0 to 9, so the value is the number of
 * digit code points directly before it, modulo 10.
 */
function digitValue(code: number): number {
  let preceding = 0;
  while (preceding < 100 && decimalDigit.test(String.fromCharCode(code - preceding - 1)))
    preceding++;
  return preceding % 10;
}

/** char.IsDigit for one UTF-16 unit: category Nd. A lone surrogate is never a digit, as in .NET. */
function isDigitUnit(unit: string): boolean {
  const code = unit.charCodeAt(0);
  return !(code >= 0xd800 && code <= 0xdfff) && decimalDigit.test(unit);
}

/** The server's HyphenatedDate pattern: Y-M-D, D-M-Y or M-D-Y in ASCII digits, years 1900–2099. */
const hyphenatedDate =
  /(?<![0-9])(?:(?:19|20)[0-9]{2}-(?:0?[1-9]|1[0-2])-(?:0?[1-9]|[12][0-9]|3[01])|(?:0?[1-9]|[12][0-9]|3[01])-(?:0?[1-9]|1[0-2])-(?:19|20)[0-9]{2}|(?:0?[1-9]|1[0-2])-(?:0?[1-9]|[12][0-9]|3[01])-(?:19|20)[0-9]{2})(?![0-9])/g;

/** The server's EmailLike pattern. */
const emailLike = /[^\s@]@[^\s@]+\.[^\s@]/;

/** Separators that do not end a run of digits: space, no-break space, hyphen, brackets, plus. */
const separators = new Set([" ", "\u00a0", "-", "(", ")", "+"]);

/**
 * Whether free text may hold a phone number: seven or more digits (any script) in a row, ignoring spaces,
 * hyphens, brackets and plus signs. A hyphenated calendar date adds no digits and does not end a run.
 * Works on UTF-16 units, one for one, exactly as the server does.
 */
export function containsPhoneLikeNumber(text: string): boolean {
  const units = Array.from({ length: text.length }, (_, index) => {
    const unit = text.charAt(index);
    return isDigitUnit(unit) ? String(digitValue(unit.charCodeAt(0))) : unit;
  });
  for (const date of units.join("").matchAll(hyphenatedDate)) {
    units.fill(" ", date.index, date.index + date[0].length);
  }

  let digits = 0;
  for (const unit of units) {
    if (/^[0-9]$/.test(unit)) {
      if (++digits >= inventoryLimits.phoneLikeDigits) return true;
    } else if (!separators.has(unit)) {
      digits = 0;
    }
  }
  return false;
}

export function containsContactDetails(text: string): boolean {
  return containsPhoneLikeNumber(text) || emailLike.test(text);
}

export const contactDetailsMessage = `Leave out phone numbers and email addresses: the note is kept permanently. ${inventoryLimits.phoneLikeDigits} or more digits in a row, even with spaces, hyphens or brackets between them, count as a phone number.`;

export const noteRequiredMessage = "Explain this change in a note. The shop owner can read it.";

/**
 * Why a note is refused, or null. `required` is the administrator-in-a-partner-shop rule (doc 28 §6.3), or a
 * reason that needs one, with its own `requiredMessage`.
 */
export function noteProblem(
  text: string,
  required: boolean,
  requiredMessage = noteRequiredMessage,
): string | null {
  const trimmed = text.trim();
  if (trimmed === "") return required ? requiredMessage : null;
  if (trimmed.length > inventoryLimits.note)
    return `Note must be at most ${inventoryLimits.note} characters.`;
  return containsContactDetails(trimmed) ? contactDetailsMessage : null;
}

/** Why a supplier bill number is refused, or null. The server does not check it for contact details. */
export function referenceNumberProblem(text: string): string | null {
  return text.trim().length > inventoryLimits.referenceNumber
    ? `Reference number must be at most ${inventoryLimits.referenceNumber} characters.`
    : null;
}

/** A blank optional text is sent as null; anything else exactly as typed (the server trims). */
export function optionalText(text: string): string | null {
  return text.trim() === "" ? null : text;
}

/** A text field checked by one of the rules above; the rule's message becomes the field's message. */
function checkedText(problem: (text: string) => string | null) {
  return z.string().superRefine((text, context) => {
    const message = problem(text);
    if (message !== null) context.addIssue({ code: "custom", message });
  });
}

/** Opening stock as typed. Nothing is preselected: the unit must be chosen, the quantity entered. */
export function openingStockSchema(noteRequired: boolean) {
  return z.object({
    unit: checkedText((text) =>
      text === "piece" || text === "pack" ? null : "Choose piece or pack.",
    ),
    quantity: checkedText((text) => quantityProblem(text, 0, openingQuantityMissingMessage)),
    lowStockThreshold: checkedText(thresholdProblem),
    note: checkedText((text) => noteProblem(text, noteRequired)),
  });
}
export type OpeningStockValues = z.infer<ReturnType<typeof openingStockSchema>>;

export function receiptSchema(noteRequired: boolean) {
  return z.object({
    quantity: checkedText((text) => quantityProblem(text, 1, receiptQuantityMissingMessage)),
    referenceNumber: checkedText(referenceNumberProblem),
    note: checkedText((text) => noteProblem(text, noteRequired)),
  });
}
export type ReceiptValues = z.infer<ReturnType<typeof receiptSchema>>;

// ---- Adjustments (doc 28 §6.2, §6.3, §19.6) ----------------------------------------------------------------

export const adjustmentMissingMessage = "Quantity change is required.";
/** The server's message (InventoryAdministrationService.Validate(StockAdjustmentInput)). */
export const adjustmentRangeMessage = `Enter a number from -${inventoryLimits.maxQuantity} to ${inventoryLimits.maxQuantity}, but not 0.`;
export const adjustmentFormatMessage =
  "Enter a whole number: 5 adds 5 units, -5 removes 5 units. No fractions, spaces or other characters.";
export const reasonMissingMessage = "Choose a reason.";

/**
 * A signed whole number typed as an optional ASCII `+` or `-` directly followed by ASCII digits, or null.
 * "-0" is 0 (refused as zero, never turned into a removal); fractions, exponents and other characters are refused.
 */
export function parseSignedWholeNumber(text: string): number | null {
  const trimmed = text.trim();
  if (!/^[+-]?[0-9]+$/.test(trimmed)) return null;
  const value = Number(trimmed);
  if (!Number.isSafeInteger(value)) return null;
  return value === 0 ? 0 : value;
}

const longSignedWhole = /^\s*[+-]?[0-9]{16,}\s*$/;

/** Why a typed quantity change is refused, or null. Missing is never read as 0. */
export function adjustmentChangeProblem(text: string): string | null {
  if (text.trim() === "") return adjustmentMissingMessage;
  if (longSignedWhole.test(text)) return adjustmentRangeMessage;
  const value = parseSignedWholeNumber(text);
  if (value === null) return adjustmentFormatMessage;
  return value === 0 || Math.abs(value) > inventoryLimits.maxQuantity
    ? adjustmentRangeMessage
    : null;
}

export type AdjustmentDirection = "increase" | "decrease";

/** The direction of a valid quantity change; null while the change is missing or invalid. */
export function adjustmentDirection(text: string): AdjustmentDirection | null {
  if (adjustmentChangeProblem(text) !== null) return null;
  return (parseSignedWholeNumber(text) ?? 0) > 0 ? "increase" : "decrease";
}

/** The reasons a person may choose for a direction. `stock_count` is never one: only a count records it. */
export function adjustmentReasonsFor(direction: AdjustmentDirection): readonly AdjustmentReason[] {
  return direction === "increase" ? increaseReasons : decreaseReasons;
}

function isAdjustmentReason(reason: string): reason is AdjustmentReason {
  return (increaseReasons as readonly string[]).concat(decreaseReasons).includes(reason);
}

/** `other` and `entry_error` must be explained (doc 28 §6.3, StockChange.RequiresNote). */
export function reasonNeedsNote(reason: string): boolean {
  return reason === "other" || reason === "entry_error";
}

/**
 * Why a chosen reason is refused, or null. Without a valid direction every adjustment reason is accepted, as on
 * the server, so that the quantity is the only field named.
 */
export function adjustmentReasonProblem(
  reason: string,
  direction: AdjustmentDirection | null,
): string | null {
  if (reason === "") return reasonMissingMessage;
  if (!isAdjustmentReason(reason)) return reasonMissingMessage;
  if (direction === null) return null;
  return adjustmentReasonsFor(direction).includes(reason)
    ? null
    : `This reason does not fit ${direction === "increase" ? "an increase" : "a decrease"}. Choose another.`;
}

export interface AdjustmentValues {
  quantityChange: string;
  reason: string;
  note: string;
}

/**
 * An adjustment as typed. The reason depends on the direction, and the note on the reason, so the schema is built
 * from the values being checked.
 */
export function adjustmentSchema(noteRequired: boolean, current: AdjustmentValues) {
  const direction = adjustmentDirection(current.quantityChange);
  const reasonRequiresNote = reasonNeedsNote(current.reason);
  return z.object({
    quantityChange: checkedText(adjustmentChangeProblem),
    reason: checkedText((reason) => adjustmentReasonProblem(reason, direction)),
    note: checkedText((note) =>
      noteProblem(
        note,
        noteRequired || reasonRequiresNote,
        noteRequired
          ? noteRequiredMessage
          : `Explain this change in a note: the reason "${reasonLabel(current.reason)}" needs one.`,
      ),
    ),
  });
}

/** The exact body of a validated adjustment form. */
export function toAdjustmentRequest(values: AdjustmentValues): AdjustmentRequest {
  if (!isAdjustmentReason(values.reason)) throw new Error("The reason was not validated.");
  return {
    quantityChange: parseSignedWholeNumber(values.quantityChange) ?? 0,
    reason: values.reason,
    note: optionalText(values.note),
  };
}

// ---- Write-offs (doc 28 §6.2, §6.3, §19.7) -----------------------------------------------------------------

export const writeOffQuantityMissingMessage = "Quantity is required.";

function isWriteOffType(type: string): type is WriteOffType {
  return (writeOffTypes as readonly string[]).includes(type);
}

/** The reasons of a write-off type. Expired stock is not one: expiry belongs to batches (step 7). */
export function writeOffReasonsFor(type: WriteOffType): readonly WriteOffReason[] {
  return writeOffReasons[type];
}

function isWriteOffReason(reason: string): reason is WriteOffReason {
  return writeOffTypes.some((type) =>
    (writeOffReasons[type] as readonly string[]).includes(reason),
  );
}

/** Why a chosen reason is refused, or null. Without a valid type every write-off reason is accepted, as on the server. */
export function writeOffReasonProblem(reason: string, type: string): string | null {
  if (reason === "" || !isWriteOffReason(reason)) return reasonMissingMessage;
  if (!isWriteOffType(type)) return null;
  return (writeOffReasons[type] as readonly string[]).includes(reason)
    ? null
    : `This reason does not fit ${type}. Choose another.`;
}

export interface WriteOffValues {
  type: string;
  quantity: string;
  reason: string;
  note: string;
}

/** A write-off as typed. Nothing is preselected; the reason depends on the type. */
export function writeOffSchema(noteRequired: boolean, current: WriteOffValues) {
  return z.object({
    type: checkedText((type) => (isWriteOffType(type) ? null : "Choose damage or wastage.")),
    quantity: checkedText((text) => quantityProblem(text, 1, writeOffQuantityMissingMessage)),
    reason: checkedText((reason) => writeOffReasonProblem(reason, current.type)),
    note: checkedText((note) => noteProblem(note, noteRequired)),
  });
}

/** The exact body of a validated write-off form. */
export function toWriteOffRequest(values: WriteOffValues): WriteOffRequest {
  if (!isWriteOffType(values.type) || !isWriteOffReason(values.reason)) {
    throw new Error("The write-off was not validated.");
  }
  return {
    type: values.type,
    quantity: parseWholeNumber(values.quantity) ?? 0,
    reason: values.reason,
    note: optionalText(values.note),
  };
}

// ---- Physical stock count (doc 28 §6.5, §19.8) -------------------------------------------------------------

/** The server's message (InventoryAdministrationService.Validate(StockCountInput)): missing is never 0. */
export const countMissingMessage = "Counted quantity is required. Enter 0 if the shelf is empty.";

/** Why a typed count is refused, or null. 0 is a count (an empty shelf), but only when typed. */
export function countedQuantityProblem(text: string): string | null {
  return quantityProblem(text, 0, countMissingMessage);
}

/** The counted quantity of a valid entry; null while it is missing or invalid. */
export function countedQuantityOf(text: string): number | null {
  return countedQuantityProblem(text) === null ? parseWholeNumber(text) : null;
}

/** The server's note message for a count with a difference (InventoryAdministrationService.RequireNote). */
export function countDifferenceNoteMessage(expected: number, counted: number): string {
  return `Explain the difference in a note: ${expected} units were expected and ${counted} were counted.`;
}

/**
 * Why the note of a count is refused, or null. A difference must be explained, and an administrator in a
 * partner-operated shop explains every count, even one without a difference (doc 28 §6.3, §6.5).
 * `expected` is the on-hand quantity as last read; the server decides with the quantity under its lock.
 */
export function countNoteProblem(
  note: string,
  countedText: string,
  expected: number,
  noteRequired: boolean,
): string | null {
  const counted = countedQuantityOf(countedText);
  const differs = counted !== null && counted !== expected;
  return noteProblem(
    note,
    noteRequired || differs,
    noteRequired || counted === null
      ? noteRequiredMessage
      : countDifferenceNoteMessage(expected, counted),
  );
}

export interface StockCountValues {
  countedQuantity: string;
  note: string;
}

/** A count as typed, checked against the expected quantity as last read. */
export function stockCountSchema(
  noteRequired: boolean,
  expected: number,
  current: StockCountValues,
) {
  return z.object({
    countedQuantity: checkedText(countedQuantityProblem),
    note: checkedText((note) =>
      countNoteProblem(note, current.countedQuantity, expected, noteRequired),
    ),
  });
}

/** The exact body of a validated count form. Nothing else is sent: the server knows the unit and the expected quantity. */
export function toStockCountRequest(values: StockCountValues): StockCountRequest {
  const countedQuantity = countedQuantityOf(values.countedQuantity);
  if (countedQuantity === null) throw new Error("The count was not validated.");
  return { countedQuantity, note: optionalText(values.note) };
}

/**
 * Why the stock as last read cannot take this count, or null: units reserved for orders cannot be counted away
 * (`409 quantity_exceeds_stock`). Counting exactly the reserved units is allowed. The server decides under its lock.
 */
export function countReservedProblem(
  counted: number,
  reserved: number,
  units: string,
): string | null {
  return counted < reserved
    ? `The count cannot be lower than the ${formatQuantity(reserved)} ${units} reserved for orders. Check the count, or the orders that hold these units.`
    : null;
}

// ---- What the stock as last read allows (InventoryStock.Change) --------------------------------------------

/** The quantities of a configured product. */
export interface ConfiguredStock {
  onHand: number;
  reserved: number;
}

/**
 * Why the stock cannot take a change of `delta` units, or null. A copy of the server's refusals: units reserved
 * for orders are never removed (`409 quantity_exceeds_stock`), and at most 1,000,000 units can be on hand. The
 * check uses the stock as last read; the server decides on the stock under its lock.
 */
export function stockChangeProblem(
  delta: number,
  stock: ConfiguredStock,
  units: string,
): string | null {
  const { onHand, reserved } = stock;
  const available = onHand - reserved;
  if (delta < 0 && -delta > available) {
    return reserved === 0
      ? `Only ${formatQuantity(onHand)} ${units} are on hand, so at most ${formatQuantity(onHand)} can be removed.`
      : `At most ${formatQuantity(available)} ${units} can be removed: ${formatQuantity(onHand)} are on hand, and ${formatQuantity(reserved)} of them are reserved for orders.`;
  }
  if (delta > 0 && onHand + delta > inventoryLimits.maxQuantity) {
    return `At most ${formatQuantity(inventoryLimits.maxQuantity)} ${units} can be on hand, and ${formatQuantity(onHand)} already are.`;
  }
  return null;
}

/** The exact body of a validated opening-stock form. */
export function toOpeningStockRequest(values: OpeningStockValues): OpeningStockRequest {
  return {
    unit: values.unit === "pack" ? "pack" : "piece",
    quantity: parseWholeNumber(values.quantity) ?? 0,
    lowStockThreshold:
      values.lowStockThreshold.trim() === "" ? null : parseWholeNumber(values.lowStockThreshold),
    note: optionalText(values.note),
  };
}

/** The exact body of a validated receipt form. The bill number is sent as typed. */
export function toReceiptRequest(values: ReceiptValues): ReceiptRequest {
  return {
    quantity: parseWholeNumber(values.quantity) ?? 0,
    referenceNumber: optionalText(values.referenceNumber),
    note: optionalText(values.note),
  };
}
