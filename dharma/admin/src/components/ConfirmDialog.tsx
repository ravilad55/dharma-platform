import Button from "@mui/material/Button";
import CircularProgress from "@mui/material/CircularProgress";
import Dialog from "@mui/material/Dialog";
import DialogActions from "@mui/material/DialogActions";
import DialogContent from "@mui/material/DialogContent";
import DialogContentText from "@mui/material/DialogContentText";
import DialogTitle from "@mui/material/DialogTitle";
import { useId, type ReactNode } from "react";

import { FormErrorAlert } from "./FormErrorAlert";

const focusOnMount = (element: HTMLElement | null) => element?.focus();

/**
 * Confirmation for consequential actions. While the action runs the dialog cannot be dismissed and
 * the confirm button shows progress; a failure is shown inside the dialog so the user can retry or
 * cancel.
 */
export function ConfirmDialog({
  open,
  title,
  description,
  confirmLabel,
  cancelLabel = "Cancel",
  focusCancel = false,
  tone = "default",
  pending = false,
  error,
  onConfirm,
  onClose,
  onClosed,
}: {
  open: boolean;
  title: string;
  description: ReactNode;
  confirmLabel: string;
  /** E.g. "Back" where closing returns to a form instead of abandoning the action. */
  cancelLabel?: string;
  /** For actions that cannot be undone: the dialog opens with the focus on the button that changes nothing. */
  focusCancel?: boolean;
  tone?: "default" | "danger";
  pending?: boolean;
  error?: unknown;
  onConfirm: () => void;
  onClose: () => void;
  /** Once the dialog is gone and no longer holds the focus. */
  onClosed?: () => void;
}) {
  const titleId = useId();
  const descriptionId = useId();
  const close = () => {
    if (!pending) onClose();
  };

  return (
    <Dialog
      open={open}
      onClose={close}
      aria-labelledby={titleId}
      aria-describedby={descriptionId}
      fullWidth
      maxWidth="xs"
      slotProps={{ transition: { onExited: onClosed } }}
    >
      <DialogTitle id={titleId}>{title}</DialogTitle>
      <DialogContent>
        <FormErrorAlert error={error} />
        <DialogContentText id={descriptionId} component="div">
          {description}
        </DialogContentText>
      </DialogContent>
      <DialogActions sx={{ px: 3, pb: 2 }}>
        <Button onClick={close} disabled={pending} ref={focusCancel ? focusOnMount : undefined}>
          {cancelLabel}
        </Button>
        <Button
          variant="contained"
          color={tone === "danger" ? "error" : "primary"}
          onClick={onConfirm}
          disabled={pending}
          startIcon={pending ? <CircularProgress size={16} color="inherit" /> : undefined}
        >
          {confirmLabel}
        </Button>
      </DialogActions>
    </Dialog>
  );
}
