import Button from "@mui/material/Button";
import CircularProgress from "@mui/material/CircularProgress";
import Dialog from "@mui/material/Dialog";
import DialogActions from "@mui/material/DialogActions";
import DialogContent from "@mui/material/DialogContent";
import DialogTitle from "@mui/material/DialogTitle";
import Stack from "@mui/material/Stack";
import { useId, type FormEventHandler, type ReactNode } from "react";

import { FormErrorAlert } from "./FormErrorAlert";

/**
 * Dialog around a create/edit form. While saving it cannot be dismissed and the submit button shows
 * progress; a request failure is shown above the fields (field messages belong on the fields).
 */
export function FormDialog({
  open,
  title,
  submitLabel,
  cancelLabel = "Cancel",
  tone = "default",
  pending = false,
  submitDisabled = false,
  error,
  onSubmit,
  onClose,
  children,
}: {
  open: boolean;
  title: string;
  submitLabel: string;
  /** E.g. "Keep order" where "Cancel" would be ambiguous. */
  cancelLabel?: string;
  /** "danger" for a form whose submission takes something away, as in ConfirmDialog. */
  tone?: "default" | "danger";
  pending?: boolean;
  /** For content that cannot be submitted yet, e.g. still loading; the dialog can still be closed. */
  submitDisabled?: boolean;
  error?: unknown;
  onSubmit: FormEventHandler<HTMLFormElement>;
  onClose: () => void;
  children: ReactNode;
}) {
  const titleId = useId();
  const close = () => {
    if (!pending) onClose();
  };

  return (
    <Dialog open={open} onClose={close} aria-labelledby={titleId} fullWidth maxWidth="sm">
      {/* Titles and texts name things that can be one very long word. */}
      <form noValidate onSubmit={onSubmit} style={{ overflowWrap: "break-word" }}>
        <DialogTitle id={titleId}>{title}</DialogTitle>
        <DialogContent>
          <FormErrorAlert error={error} />
          <Stack spacing={2} sx={{ pt: 1 }}>
            {children}
          </Stack>
        </DialogContent>
        <DialogActions sx={{ px: 3, pb: 2 }}>
          <Button onClick={close} disabled={pending}>
            {cancelLabel}
          </Button>
          <Button
            type="submit"
            variant="contained"
            color={tone === "danger" ? "error" : "primary"}
            disabled={pending || submitDisabled}
            startIcon={pending ? <CircularProgress size={16} color="inherit" /> : undefined}
          >
            {submitLabel}
          </Button>
        </DialogActions>
      </form>
    </Dialog>
  );
}
