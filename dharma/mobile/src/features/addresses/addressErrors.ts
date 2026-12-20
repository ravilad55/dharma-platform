import { getErrorCode, getErrorStatus } from "../../api/errors";

/** There was no clear answer, so the server may have saved the change. */
export const isUnclear = (error: unknown) => (getErrorStatus(error) ?? 500) >= 500;

/** The server's title is the same for every reason, so the code decides. */
export function getAddressErrorMessage(error: unknown, action: "save" | "delete"): string {
  const code = getErrorCode(error);
  if (code === "address_concurrent") return "Your addresses are being changed right now. Please try again in a moment.";
  if (code === "address_not_found") return "This address no longer exists.";
  const status = getErrorStatus(error);
  if (status === 401) return "Your session has expired. Please sign in again.";
  if (status === 429) return "Too many requests. Please wait before trying again.";
  if (action === "save" && status !== undefined && status < 500) return "Please check the address and try again.";
  return action === "save"
    ? "We couldn't save this address. Please check your connection and try again."
    : "We couldn't delete this address. Please check your connection and try again.";
}
