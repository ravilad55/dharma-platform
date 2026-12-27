import { zodResolver } from "@hookform/resolvers/zod";
import MenuItem from "@mui/material/MenuItem";
import Typography from "@mui/material/Typography";
import type { ReactNode } from "react";
import { useForm } from "react-hook-form";

import { FormTextField } from "@/components/FormTextField";
import { applyServerFieldErrors } from "@/components/serverFieldErrors";

import { ChangeDialog, type CloseDialog } from "./ChangeDialog";
import { useFoodChange } from "./hooks";
import { decisionSchema, type DecisionValues, emptyToNull, noteLimit } from "./rules";
import type { FoodDecisionInput } from "./types";

/** A rejection or an archiving: both are final and need a reason of the API. */
export function DecisionDialog<TReason extends string>({
  title,
  submitLabel,
  reasons,
  run,
  done,
  onClose,
  children,
}: {
  title: string;
  submitLabel: string;
  reasons: { value: TReason; label: string }[];
  run: (input: FoodDecisionInput<TReason>) => Promise<unknown>;
  done: string;
  onClose: CloseDialog;
  children: ReactNode;
}) {
  const change = useFoodChange(run);
  const form = useForm<DecisionValues>({
    resolver: zodResolver(decisionSchema),
    defaultValues: { reason: "", note: "" },
  });
  const submit = form.handleSubmit(({ reason, note }) => {
    const chosen = reasons.find(({ value }) => value === reason);
    if (!chosen) return;
    change.mutate(
      { reason: chosen.value, note: emptyToNull(note) },
      {
        onSuccess: () => onClose(done),
        onError: (error) => applyServerFieldErrors(error, form.setError, ["reason", "note"]),
      },
    );
  });
  return (
    <ChangeDialog
      title={title}
      submitLabel={submitLabel}
      tone="danger"
      change={change}
      onSubmit={submit}
      onClose={onClose}
    >
      <Typography component="div">{children}</Typography>
      <FormTextField control={form.control} name="reason" label="Reason" select required>
        {reasons.map(({ value, label }) => (
          <MenuItem key={value} value={value}>
            {label}
          </MenuItem>
        ))}
      </FormTextField>
      <FormTextField
        control={form.control}
        name="note"
        label="Internal note"
        multiline
        minRows={3}
        helperText={`Only administrators see it. Required for "Other", at most ${noteLimit} characters.`}
      />
    </ChangeDialog>
  );
}
