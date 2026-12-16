import Alert from "@mui/material/Alert";
import Button from "@mui/material/Button";

import { getErrorMessage } from "@/api/errors";

/**
 * Shown when the server refused a change because the shop changed after it was shown (412). Nothing
 * was saved; reloading fetches the latest shop, whose version the next attempt then sends.
 */
export function VersionConflictAlert({
  onReload,
  reloading,
  reloadError,
}: {
  onReload: () => void;
  reloading: boolean;
  reloadError?: unknown;
}) {
  return (
    <Alert
      severity="warning"
      role="alert"
      sx={{ mb: 2 }}
      action={
        <Button color="inherit" size="small" onClick={onReload} disabled={reloading}>
          {reloading ? "Reloading…" : "Reload"}
        </Button>
      }
    >
      Another administrator changed this shop after you opened it, so your change was not saved.
      Reload to see the latest details, then try again.
      {reloadError ? ` Could not reload: ${getErrorMessage(reloadError)}` : ""}
    </Alert>
  );
}
