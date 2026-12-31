import TextField from "@mui/material/TextField";
import Typography from "@mui/material/Typography";
import { type ReactNode, useState } from "react";

import { ChangeDialog, type CloseDialog } from "@/features/food/ChangeDialog";
import { emptyToNull, noteLimit } from "@/features/food/rules";

import { usePoojaChange } from "./hooks";

/**
 * Confirms one step of a category or a Pooja. Sending again after a lost answer is safe: the version
 * that was shown goes with it, so a step that was saved already is refused.
 */
export function StepDialog({
  title,
  submitLabel,
  tone,
  note: noteRule,
  run,
  done,
  onClose,
  children,
}: {
  title: string;
  submitLabel: string;
  tone?: "default" | "danger";
  /** Whether an internal note is asked for. */
  note?: "optional" | "required";
  run: (note: string | null) => Promise<unknown>;
  /** Shown after success. */
  done: string;
  onClose: CloseDialog;
  children: ReactNode;
}) {
  const change = usePoojaChange(run);
  const [note, setNote] = useState("");
  const [asked, setAsked] = useState(false);
  const text = note.trim();
  const problem =
    text.length > noteLimit
      ? `Use ${noteLimit} characters or fewer.`
      : noteRule === "required" && !text
        ? "Enter the reason."
        : null;
  const shown = asked ? problem : null;
  return (
    <ChangeDialog
      title={title}
      submitLabel={submitLabel}
      tone={tone}
      change={change}
      onSubmit={(event) => {
        event.preventDefault();
        setAsked(true);
        if (!problem) change.mutate(emptyToNull(text), { onSuccess: () => onClose(done) });
      }}
      onClose={onClose}
    >
      <Typography component="div">{children}</Typography>
      {noteRule ? (
        <TextField
          label={noteRule === "required" ? "Internal reason" : "Internal note"}
          required={noteRule === "required"}
          value={note}
          onChange={(event) => setNote(event.target.value)}
          multiline
          minRows={3}
          error={shown !== null}
          helperText={
            shown ?? "Only administrators see it. No phone numbers and no numbers of documents."
          }
        />
      ) : null}
    </ChangeDialog>
  );
}
