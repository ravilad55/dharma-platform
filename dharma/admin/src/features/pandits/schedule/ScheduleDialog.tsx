import Alert from "@mui/material/Alert";
import type { FormEventHandler, ReactNode } from "react";

import { ChangeDialog, type CloseDialog } from "@/features/food/ChangeDialog";

import { reservedTimesOf } from "./rules";

/** The dialog around every change of a schedule. It names the ceremonies that stand in the way, if there are any. */
export function ScheduleDialog({
  change,
  children,
  ...props
}: {
  title: string;
  submitLabel: string;
  tone?: "default" | "danger";
  change: { error: unknown; isPending: boolean };
  submitDisabled?: boolean;
  onSubmit: FormEventHandler<HTMLFormElement>;
  onClose: CloseDialog;
  children: ReactNode;
}) {
  const reserved = reservedTimesOf(change.error);
  return (
    <ChangeDialog {...props} change={change}>
      {reserved.length > 0 ? (
        <Alert severity="warning" role="note">
          Confirmed ceremonies: {reserved.join(", ")}
        </Alert>
      ) : null}
      {children}
    </ChangeDialog>
  );
}
