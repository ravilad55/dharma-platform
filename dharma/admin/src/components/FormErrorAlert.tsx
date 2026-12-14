import Alert from "@mui/material/Alert";

import { getErrorMessage } from "@/api/errors";

/**
 * Form- or action-level error (the request failed, not a single field). Shows only the safe,
 * user-facing message from getErrorMessage; server detail text is never displayed.
 */
export function FormErrorAlert({ error, title }: { error: unknown; title?: string }) {
  if (!error) return null;
  return (
    <Alert severity="error" role="alert" sx={{ mb: 2 }}>
      {title ? <strong>{title} </strong> : null}
      {getErrorMessage(error)}
    </Alert>
  );
}
