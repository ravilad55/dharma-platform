import Typography from "@mui/material/Typography";
import type { ReactNode } from "react";

import { ChangeDialog, type CloseDialog } from "@/features/food/ChangeDialog";

import { usePanditChange } from "./hooks";

/** A change without fields. The text says what happens. */
export function ConfirmPanditChange({
  title,
  submitLabel,
  tone,
  run,
  done,
  onClose,
  children,
}: {
  title: string;
  submitLabel: string;
  tone?: "default" | "danger";
  run: () => Promise<unknown>;
  /** Shown after success. */
  done: string;
  onClose: CloseDialog;
  children: ReactNode;
}) {
  const change = usePanditChange(run);
  return (
    <ChangeDialog
      title={title}
      submitLabel={submitLabel}
      tone={tone}
      change={change}
      onSubmit={(event) => {
        event.preventDefault();
        change.mutate(undefined, { onSuccess: () => onClose(done) });
      }}
      onClose={onClose}
    >
      <Typography component="div">{children}</Typography>
    </ChangeDialog>
  );
}
