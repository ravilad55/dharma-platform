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
  image_unreadable: "This picture is damaged or cannot be read. Choose another file.",
  image_dimensions: "Use a picture of at least 200 × 200 and at most 40 million pixels.",
  image_animated: "Use a picture that does not move.",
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
  // Food businesses, outlets and memberships (Dharma.Admin.Api food endpoints, doc 29 §13).
  food_request_invalid: "Please check the highlighted fields and try again.",
  business_not_found: "The food business was not found, or you have no access to it.",
  outlet_not_found: "The outlet was not found, or you have no access to it.",
  member_not_found: "The member was not found in this business.",
  closure_not_found: "The closure was not found. Refresh and try again.",
  permission_denied: "Your role in this business does not allow this.",
  business_status_conflict:
    "The current status of the business does not allow this. Refresh and check it.",
  business_archived: "The business is archived, so it cannot be changed any more.",
  business_owner_required:
    "The business needs an owner with an active account before it can be approved.",
  business_has_outlets: "Archive all outlets of the business first.",
  business_has_open_orders:
    "The business still has food orders that have not ended, or that wait for their payment. Archive it when they have ended.",
  archive_reason_conflict: "This archive reason does not fit the current status of the business.",
  previous_application_not_rejected: "A new application can follow only a rejected one.",
  business_not_approved: "The business is not approved yet.",
  business_suspended: "The business is suspended.",
  outlet_status_conflict:
    "The current status of the outlet does not allow this. Refresh and check it.",
  outlet_archived: "The outlet is archived, so it cannot be changed any more.",
  outlet_has_open_orders:
    "The outlet still has food orders that have not ended, or that wait for their payment. Archive it when they have ended.",
  outlet_not_configured: "The outlet needs services and opening hours.",
  outlet_no_service: "Choose at least one service.",
  cloud_kitchen_dine_in: "A cloud kitchen cannot offer dine-in.",
  pin_code_invalid: "A PIN code has six digits and does not start with 0.",
  pin_code_repeated: "A PIN code is in the list twice.",
  delivery_area_too_large: "An outlet can deliver to at most 200 PIN codes.",
  minimum_order_invalid: "The minimum order must be from ₹0 to ₹10,000.",
  delivery_fee_invalid: "The delivery fee must be from ₹0 to ₹1,000.",
  cash_maximum_invalid: "The highest order value for cash must be from ₹0.01 to ₹50,000.",
  time_zone_unknown: "The time zone is unknown. Use a name such as Asia/Kolkata.",
  opening_period_invalid:
    "Opening and closing times must differ. Use 00:00 to 00:00 for a whole day.",
  opening_periods_overlap: "Two opening periods overlap. Check the times, also across midnight.",
  closure_invalid: "A closure must end after it starts.",
  closure_ended: "This closure is over already.",
  closure_cancelled: "This closure was cancelled already.",
  pause_end_invalid: "The pause must end in the future.",
  outlet_not_paused: "The outlet is not paused.",
  licence_number_invalid: "An FSSAI licence number has 14 digits.",
  licence_missing: "The outlet has no verified FSSAI licence.",
  licence_expired: "The FSSAI licence has expired.",
  licence_not_submitted: "No licence waits for a review.",
  internal_note_required: 'The reason "Other" needs a note.',
  internal_note_too_long: "The note can have at most 500 characters.",
  last_owner: "This is the last owner. Add another owner or transfer the ownership first.",
  member_exists: "This account is or was a member already. Change or restore that membership.",
  member_revoked: "This membership was revoked. Restore it first.",
  member_active: "This membership is active already.",
  member_role_conflict: "The current role of the member does not allow this. Refresh and check it.",
  owner_outlets_not_allowed: "An owner reaches every outlet and cannot be limited to some.",
  if_match_invalid: "This item could not be updated safely. Refresh and try again.",
  food_busy: "This is being changed by someone else right now. Try again in a moment.",
  food_outcome_unknown: "It is not known yet whether this change was saved. Refresh and check.",
  // Pandits, their verification and accounts (Dharma.Admin.Api Pandit endpoints).
  pandit_request_invalid: "Please check the highlighted fields and try again.",
  private_data_not_allowed:
    "Do not enter phone numbers, email addresses or numbers of identity documents.",
  pandit_not_found: "The Pandit was not found, or you have no access to it.",
  verification_status_conflict:
    "The current verification status does not allow this. Refresh and check it.",
  verification_checks_incomplete: "All four checks must be passed.",
  verification_checks_invalid: "Each check can be recorded only once.",
  verification_own_profile:
    "Your account is or was linked to this Pandit. Another administrator has to decide.",
  verification_required: "The Pandit must be verified first.",
  account_required: "Link an account that can sign in first.",
  provider_status_conflict: "The Pandit has this status already. Refresh and check it.",
  provider_is_active: "Deactivate the Pandit before its only account is taken away.",
  member_limit_reached: "This Pandit has an account already. Replace it instead.",
  account_has_pandit: "This account is linked to another Pandit.",
  account_is_verifier:
    "This account belongs to the administrator who verified the Pandit. Choose another account.",
  replacement_own_account:
    "You cannot move a verified Pandit to your own account. Another administrator has to do it.",
  pandit_is_verified:
    "This Pandit is verified. Revoke the verification before an account is linked or restored.",
  pandit_busy: "This is being changed by someone else right now. Try again in a moment.",
  pandit_outcome_unknown: "It is not known yet whether this change was saved. Refresh and check.",
  // Schedules of Pandits (Dharma.Admin.Api schedule endpoints). Area and PIN code texts are shared with food outlets.
  schedule_hours_invalid:
    "A period must end after it starts, on the same day, in steps of 15 minutes. A day has at most 6 periods.",
  schedule_hours_overlap: "Two periods of the same day overlap.",
  schedule_entry_invalid:
    "Choose days from today up to 400 days ahead, and for a part of a day an end after the start.",
  schedule_entry_limit:
    "There are as many exceptions of this kind as allowed. Remove one that is no longer needed, or enter several days as one.",
  schedule_entry_not_found: "This exception is over or was removed already.",
  schedule_time_reserved:
    "Nothing was saved, because a confirmed ceremony would lie outside the working time.",
  schedule_change_limit:
    "You have reached the number of changes for today. Try again tomorrow, or ask Dharma for the change.",
  schedule_change_not_found: "This change was not found in the history.",
  service_area_too_large: "A Pandit can serve at most 200 PIN codes.",
  schedule_poojas_invalid: "A Pooja is in the list twice, or there are more than 200.",
  // The Pooja catalogue (Dharma.Admin.Api Pooja endpoints).
  pooja_request_invalid: "Please check the highlighted fields and try again.",
  pooja_not_found: "The Pooja was not found.",
  pooja_category_not_found: "The category was not found.",
  pooja_category_name_taken: "Another category already uses this name.",
  pooja_category_inactive: "The category is inactive. Activate it before you publish.",
  pooja_step_not_possible:
    "The current status of the Pooja does not allow this. Refresh and check it.",
  pooja_archived: "The Pooja is archived, so it cannot be changed any more.",
  pooja_draft_exists:
    "A new version of this Pooja is already being worked on. Refresh and check it.",
  actor_inactive: "Your account is deactivated.",
  pooja_busy: "This is being changed by someone else right now. Try again in a moment.",
  pooja_outcome_unknown: "It is not known yet whether this change was saved. Refresh and check.",
  // Food orders (Dharma.Admin.Api food order endpoints, doc 38).
  food_order_not_found: "The order was not found, or you have no access to it.",
  food_order_step_not_possible:
    "This is not possible for the order as it is now. Look at it again.",
  food_order_accept_too_late:
    "The time to accept this order is over. The customer sees in the app that it was not accepted.",
  food_order_not_paid: "This order is not paid, so nobody may work on it.",
  outlet_not_operating:
    "This outlet cannot accept orders at the moment. You can still reject the order.",
  // Menus of food outlets (Dharma.Admin.Api menu endpoints, doc 30).
  menu_not_found: "This outlet has no menu yet.",
  menu_category_not_found: "The category was not found. It may have been deleted.",
  menu_item_not_found: "The dish was not found. It may have been deleted.",
  menu_part_not_found:
    "This size, group or add-on does not belong to the dish any more. Refresh and try again.",
  menu_exists: "This outlet has a menu already.",
  menu_not_empty: "This outlet has a menu with content already. A copy never replaces it.",
  menu_source_empty: "The menu to copy from is empty.",
  menu_changed:
    "The menu was changed in the meantime, so nothing was saved. Refresh and try again.",
  menu_name_taken: "This name is used already.",
  menu_limit_reached: "The menu has reached its limit, so nothing more can be added.",
  menu_status_conflict: "The menu has this status already. Refresh and check it.",
  menu_nothing_to_publish: "The menu needs at least one active dish in an active category.",
  menu_category_not_empty: "This category still has dishes. Move or delete them first.",
  menu_price_invalid: "A price must be more than zero and at most ₹1,00,000.",
  menu_variants_invalid: "Give the dish either one price or 1 to 10 sizes with a price each.",
  menu_add_ons_invalid: "Please check the add-ons: their names, prices and number of choices.",
  vegetarian_confirmation_required:
    "Confirm that everything is free of meat, fish and eggs before you save.",
  image_not_found: "This dish has no picture.",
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

  // This one is a limit per day, so waiting a moment does not help.
  const isDailyLimit = normalized.code === "schedule_change_limit";
  if (!isDailyLimit && (normalized.status === 429 || normalized.code === "rate_limited")) {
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
