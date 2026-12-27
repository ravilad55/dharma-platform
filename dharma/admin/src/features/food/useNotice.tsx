import Alert from "@mui/material/Alert";
import Snackbar from "@mui/material/Snackbar";
import { type ReactNode, useCallback, useState } from "react";

/** The short confirmation after a change. Failures stay in the dialog in which they happened. */
export function useNotice(): { notice: ReactNode; notify: (message?: string) => void } {
  const [message, setMessage] = useState<string | null>(null);
  const notify = useCallback((next?: string) => {
    if (next) setMessage(next);
  }, []);
  const close = () => setMessage(null);
  return {
    notify,
    notice: (
      <Snackbar
        key={message}
        open={message !== null}
        autoHideDuration={6000}
        onClose={(_, reason) => {
          if (reason !== "clickaway") close();
        }}
        anchorOrigin={{ vertical: "bottom", horizontal: "center" }}
      >
        <Alert severity="success" role="status" onClose={close} sx={{ overflowWrap: "anywhere" }}>
          {message}
        </Alert>
      </Snackbar>
    ),
  };
}
