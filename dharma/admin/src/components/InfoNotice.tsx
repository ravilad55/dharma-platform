import Alert from "@mui/material/Alert";
import type { ReactNode } from "react";

/**
 * Static informational banner. MUI's Alert defaults to role="alert", which screen readers announce
 * as urgent; permanent page notes use role="note" instead. Use Alert directly for real errors.
 */
export function InfoNotice({ children }: { children: ReactNode }) {
  return (
    <Alert severity="info" role="note" sx={{ mb: 2 }}>
      {children}
    </Alert>
  );
}
