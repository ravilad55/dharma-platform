import Alert from "@mui/material/Alert";
import Button from "@mui/material/Button";
import Typography from "@mui/material/Typography";
import type { FormEventHandler, ReactNode } from "react";

import { getErrorCode, getErrorMessage } from "@/api/errors";
import { FormDialog } from "@/components/FormDialog";

import { bringIntoView } from "./bringIntoView";
import { useFoodChange } from "./hooks";
import { isOutcomeUnknown, isStale } from "./rules";

export type CloseDialog = (notice?: string) => void;

/** Codes that other parts of the portal explain with their own context. */
const foodMessages: Record<string, string> = {
  user_inactive: "This account is deactivated. Choose an active account.",
};

function messageOf(error: unknown): string {
  const code = getErrorCode(error);
  return (code && foodMessages[code]) ?? getErrorMessage(error);
}

/**
 * The dialog around every change of food data. When somebody else changed the same thing first (412),
 * nothing was saved and this dialog cannot send again: it holds the version that was shown, and sending
 * the latest one instead would overwrite a change that nobody has looked at.
 */
export function ChangeDialog({
  title,
  submitLabel,
  tone,
  change,
  creates = false,
  submitDisabled = false,
  onSubmit,
  onClose,
  children,
}: {
  title: string;
  submitLabel: string;
  tone?: "default" | "danger";
  change: { error: unknown; isPending: boolean };
  /** Creating again after an unknown outcome could create the same thing twice; no version prevents it. */
  creates?: boolean;
  submitDisabled?: boolean;
  onSubmit: FormEventHandler<HTMLFormElement>;
  onClose: CloseDialog;
  children: ReactNode;
}) {
  const { error } = change;
  const stale = isStale(error);
  const uncertain = creates && isOutcomeUnknown(error);
  const blocked = stale || uncertain;

  return (
    <FormDialog
      open
      title={title}
      submitLabel={submitLabel}
      tone={tone}
      pending={change.isPending}
      submitDisabled={submitDisabled || blocked}
      onSubmit={onSubmit}
      onClose={() => onClose()}
    >
      {blocked ? (
        <Alert
          ref={bringIntoView}
          severity="warning"
          action={
            <Button color="inherit" size="small" onClick={() => onClose()}>
              Show the latest
            </Button>
          }
        >
          {stale
            ? "Somebody else changed this after you opened it, so your change was not saved. Look at the latest data, then decide again."
            : "No answer arrived, so this may have been saved already. Check the latest data before you try again."}
        </Alert>
      ) : error ? (
        <Alert ref={bringIntoView} severity="error">
          {messageOf(error)}
        </Alert>
      ) : null}
      {children}
    </FormDialog>
  );
}

/** A change without fields. The text says what happens. */
export function ConfirmChange({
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
  const change = useFoodChange(run);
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
