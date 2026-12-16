import type { FieldPath, FieldValues, UseFormSetError } from "react-hook-form";

import { getFieldErrors } from "@/api/errors";
import { applyServerFieldErrors } from "@/components/serverFieldErrors";

/**
 * Puts the server's field messages on the form. The owner picker is called `owner` in the forms but
 * `ownerUserId` on the server, so that one is mapped by name.
 */
export function applyShopFieldErrors<TValues extends FieldValues>(
  error: unknown,
  setError: UseFormSetError<TValues>,
  fields: readonly FieldPath<TValues>[],
  ownerField?: FieldPath<TValues>,
): void {
  applyServerFieldErrors(error, setError, fields);
  const ownerMessage = getFieldErrors(error).ownerUserId;
  if (ownerField && ownerMessage) {
    setError(ownerField, { type: "server", message: ownerMessage }, { shouldFocus: true });
  }
}
