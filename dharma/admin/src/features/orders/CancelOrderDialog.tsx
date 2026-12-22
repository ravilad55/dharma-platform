import { zodResolver } from "@hookform/resolvers/zod";
import Alert from "@mui/material/Alert";
import MenuItem from "@mui/material/MenuItem";
import { useState } from "react";
import { useForm, useWatch } from "react-hook-form";
import { z } from "zod";

import { FormDialog } from "@/components/FormDialog";
import { FormTextField } from "@/components/FormTextField";
import { applyServerFieldErrors } from "@/components/serverFieldErrors";
import { inventoryLimits, noteProblem } from "@/features/inventory/stockRules";

import { cancellationReasonLabels } from "./format";
import { type CancellationInput, type CancellationReason, cancellationReasons } from "./types";
import type { RunResult } from "./useOrderActions";

interface CancellationValues {
  reason: "" | CancellationReason;
  note: string;
}

const cancellationSchema = z
  .object({
    reason: z.custom<CancellationValues["reason"]>((value) => typeof value === "string"),
    note: z.string(),
  })
  .superRefine((values, context) => {
    if (values.reason === "") {
      context.addIssue({ code: "custom", path: ["reason"], message: "Choose a reason." });
    }
    const problem = noteProblem(
      values.note,
      values.reason === "other",
      'Explain the cancellation in a note: the reason "Other" needs one.',
    );
    if (problem) context.addIssue({ code: "custom", path: ["note"], message: problem });
  });

/** Asks for the reason and so confirms the cancellation, which cannot be undone. */
export function CancelOrderDialog({
  orderNumber,
  pending,
  onCancelOrder,
  onClose,
}: {
  orderNumber: string;
  pending: boolean;
  onCancelOrder: (input: CancellationInput) => Promise<RunResult>;
  onClose: () => void;
}) {
  const [error, setError] = useState<unknown>(null);
  const form = useForm<CancellationValues>({
    resolver: zodResolver(cancellationSchema),
    defaultValues: { reason: "", note: "" },
  });
  const [reason, note] = useWatch({ control: form.control, name: ["reason", "note"] });

  const submit = form.handleSubmit(async (values) => {
    if (values.reason === "") return;
    setError(null);
    const result = await onCancelOrder({ reason: values.reason, note: values.note.trim() || null });
    if (result.kind === "finished") onClose();
    if (result.kind === "invalid") {
      setError(result.error);
      applyServerFieldErrors(result.error, form.setError, ["reason", "note"] as const);
    }
  });

  return (
    <FormDialog
      open
      title={`Cancel order ${orderNumber}?`}
      submitLabel="Cancel order"
      cancelLabel="Keep order"
      tone="danger"
      pending={pending}
      error={error}
      onSubmit={submit}
      onClose={onClose}
    >
      <Alert severity="warning" role="note">
        A cancelled order cannot be reopened. Units reserved for it become available again.
      </Alert>
      <FormTextField control={form.control} name="reason" label="Reason" select required>
        {cancellationReasons.map((code) => (
          <MenuItem key={code} value={code}>
            {cancellationReasonLabels[code]}
          </MenuItem>
        ))}
      </FormTextField>
      <FormTextField
        control={form.control}
        name="note"
        label={reason === "other" ? "Note" : "Note (optional)"}
        required={reason === "other"}
        multiline
        minRows={3}
        helperText={`Kept with the order. Leave out phone numbers and email addresses. ${note.length} of ${inventoryLimits.note} characters.`}
      />
    </FormDialog>
  );
}
