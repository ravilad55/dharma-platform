import { isAxiosError } from "axios";

/** RFC 7807 problem returned by the Dharma API (see Dharma.Api controllers). */
export interface ApiProblem {
  type?: string;
  title?: string;
  status?: number;
  detail?: string;
  code?: string;
  traceId?: string;
  /** Field validation messages keyed by camelCase field name (catalog administration). */
  errors?: Record<string, string[]>;
}

export interface NormalizedApiError {
  kind: "network" | "http" | "unknown";
  status?: number;
  code?: string;
  retryAfterSeconds?: number;
  traceId?: string;
}

export const genericErrorMessage = "Something went wrong. Please try again.";

const codeMessages: Record<string, string> = {
  validation_error: "Please check the details you entered and try again.",
  otp_invalid: "The verification code is incorrect.",
  otp_expired: "The verification code has expired. Request a new code.",
  otp_superseded: "A newer verification code was sent. Enter the latest code.",
  otp_attempts_exceeded: "Too many incorrect attempts. Request a new code.",
  otp_provider_unavailable:
    "We could not send a verification code right now. Please try again later.",
  // Concurrency and role management (Dharma.Admin.Api AdminUsersController).
  version_mismatch: "This item was changed by someone else. Refresh and try again.",
  precondition_required: "This item could not be updated safely. Refresh and try again.",
  last_admin: "At least one active administrator must remain.",
  self_grant_forbidden: "You cannot grant roles to yourself. Ask another administrator.",
  actor_not_admin: "You no longer have administrator access.",
  user_inactive: "Roles cannot be granted to an inactive account.",
  user_not_found: "The user was not found.",
  role_not_manageable: "This role cannot be managed from the portal.",
  users_query_invalid: "Please check the search and filters and try again.",
  owns_shops: "This user still owns a shop. Reassign or transfer the shop first.",
  // Catalog administration (Dharma.Admin.Api product, category and partner endpoints).
  category_invalid: "Please check the highlighted fields and try again.",
  product_invalid: "Please check the highlighted fields and try again.",
  category_name_taken: "Another category already uses this name.",
  sku_taken: "Another product of this shop already uses this SKU.",
  category_not_found: "The category was not found. It may have been removed.",
  product_not_found: "The product was not found. It may have been removed.",
  shop_not_found: "The shop was not found or you do not manage it.",
  review_forbidden: "Only Dharma administrators can approve or reject products.",
  categories_query_invalid: "Please check the search and filters and try again.",
  products_query_invalid: "Please check the search and filters and try again.",
  shops_query_invalid: "Please check the search and filters and try again.",
  shop_invalid: "Please check the highlighted fields and try again.",
  owner_not_eligible:
    "The owner cannot own this shop: they need an active account and the Pooja shop owner role.",
  shop_conflict: "The shop could not be saved because of a conflict. Please try again.",
  image_required: "Choose an image file.",
  image_too_large: "Images can be at most 5 MB.",
  image_type_unsupported: "Use a JPEG, PNG or WebP image.",
  image_storage_unavailable: "Image uploads are not available right now. Please try again later.",
  // Inventory reads (Dharma.Admin.Api inventory endpoints, doc 28 §10.5).
  inventory_query_invalid: "Please check the movement filters and try again.",
  // Stock changes (doc 28 §10.4, §19.4, §19.5). Busy and unknown outcome never say what was saved.
  inventory_invalid: "Please check the highlighted fields and try again.",
  inventory_already_configured:
    "Opening stock has already been set for this product. It is set only once; record a receipt to add stock.",
  inventory_not_configured: "This product has no opening stock yet. Set the opening stock first.",
  // Adjustments and write-offs (doc 28 §10.5, §19.6, §19.7): reserved units are never removed.
  quantity_exceeds_stock:
    "Not enough stock for this change, so nothing was changed. Units reserved for orders cannot be removed: at most the available quantity can be. The stock was read again; check the current figures.",
  idempotency_conflict:
    "This request does not match the one first sent under the same request key, so nothing was changed.",
  idempotency_key_invalid: "The request could not be sent safely. Please try again.",
  inventory_busy:
    "This stock is being changed by someone else right now. Send the same request again in a moment.",
  inventory_outcome_unknown:
    "It is not known yet whether this change was saved. Send the same request again to find out.",
  // Staff orders (Dharma.Admin.Api order endpoints).
  orders_query_invalid: "Please check the search and filters and try again.",
  order_invalid: "Please check the highlighted fields and try again.",
  order_not_found: "The order was not found, or you have no access to it.",
  order_state_conflict: "The order's current status does not allow this. Check the order.",
  order_expired: "The time to confirm this order has passed, so the order was cancelled.",
  reservation_missing:
    "No stock is reserved for this order any more, so it cannot move on. Check the order.",
  shop_inactive: "The shop is inactive, so this order cannot move on.",
  order_busy: "This order is being changed by someone else right now. Try again in a moment.",
  order_outcome_unknown: "It is not known yet whether this change was saved. Check the order.",
};

const statusMessages: Record<number, string> = {
  400: "Please check the details you entered and try again.",
  401: "Your session has expired. Please sign in again.",
  403: "You do not have permission to perform this action.",
  404: "The requested item was not found.",
  409: "This item was changed by someone else. Refresh and try again.",
  412: "This item was changed by someone else. Refresh and try again.",
  413: "The file is too large.",
  415: "This file type is not supported.",
  422: "Please check the details you entered and try again.",
  428: "This item could not be updated safely. Refresh and try again.",
};

export function normalizeApiError(error: unknown): NormalizedApiError {
  if (!isAxiosError<ApiProblem>(error)) return { kind: "unknown" };
  if (!error.response) return { kind: "network" };

  const retryAfter = Number(error.response.headers["retry-after"]);
  return {
    kind: "http",
    status: error.response.status,
    code: error.response.data?.code,
    traceId: error.response.data?.traceId,
    retryAfterSeconds: Number.isFinite(retryAfter) && retryAfter > 0 ? retryAfter : undefined,
  };
}

/**
 * Converts any failure into a message that is safe to show. Server-side details (stack traces,
 * exception text, 5xx problem details) are never surfaced.
 */
/**
 * Field messages from a 400/409 problem's `errors` extension (catalog administration), first message
 * per field. The server writes these as user-facing validation text, so they can be shown as-is.
 */
export function getFieldErrors(error: unknown): Record<string, string> {
  if (!isAxiosError<ApiProblem>(error) || !error.response) return {};
  const { status, data } = error.response;
  if ((status !== 400 && status !== 409) || !data?.errors || typeof data.errors !== "object") {
    return {};
  }
  const fields: Record<string, string> = {};
  for (const [field, messages] of Object.entries(data.errors)) {
    const first = Array.isArray(messages) ? messages[0] : undefined;
    if (typeof first === "string" && first.length > 0) fields[field] = first;
  }
  return fields;
}

/** `code` of an API problem, if the failure was one. */
export function getErrorCode(error: unknown): string | undefined {
  return normalizeApiError(error).code;
}

export function getErrorMessage(error: unknown, fallback = genericErrorMessage): string {
  const normalized = normalizeApiError(error);

  if (normalized.kind === "network") {
    return "Unable to reach the Dharma server. Check your connection and try again.";
  }
  if (normalized.kind !== "http" || normalized.status === undefined) return fallback;
  // 5xx stays generic, except a 503 with a known code (e.g. image storage temporarily unavailable).
  const knownUnavailable =
    normalized.status === 503 && normalized.code !== undefined && normalized.code in codeMessages;
  if (normalized.status >= 500 && !knownUnavailable) return fallback;

  if (normalized.status === 429 || normalized.code === "rate_limited") {
    return normalized.retryAfterSeconds
      ? `Too many attempts. Please wait ${normalized.retryAfterSeconds} seconds and try again.`
      : "Too many attempts. Please wait a moment and try again.";
  }
  if (normalized.code && codeMessages[normalized.code]) return codeMessages[normalized.code]!;
  return statusMessages[normalized.status] ?? fallback;
}

export function isClientError(error: unknown): boolean {
  const { status } = normalizeApiError(error);
  return status !== undefined && status >= 400 && status < 500;
}
