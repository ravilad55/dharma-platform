import type { FieldPath, FieldValues, UseFormSetError } from "react-hook-form";

import { getFieldErrors } from "@/api/errors";

/**
 * Puts the server's field messages (400/409 problem `errors`) on the matching form fields. Fields
 * the form does not have are ignored; the form-level alert still explains the failure.
 */
export function applyServerFieldErrors<TValues extends FieldValues>(
  error: unknown,
  setError: UseFormSetError<TValues>,
  fields: readonly FieldPath<TValues>[],
): void {
  const messages = getFieldErrors(error);
  for (const field of fields) {
    const message = messages[field];
    if (message) setError(field, { type: "server", message }, { shouldFocus: true });
  }
}
