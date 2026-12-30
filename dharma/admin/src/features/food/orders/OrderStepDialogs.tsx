import { zodResolver } from "@hookform/resolvers/zod";
import Alert from "@mui/material/Alert";
import MenuItem from "@mui/material/MenuItem";
import Typography from "@mui/material/Typography";
import { useForm, useWatch } from "react-hook-form";

import { FormTextField } from "@/components/FormTextField";
import { applyServerFieldErrors } from "@/components/serverFieldErrors";

import { ChangeDialog, type CloseDialog } from "../ChangeDialog";
import { useFoodChange } from "../hooks";
import { foodOrderApi } from "./api";
import { stepDone } from "./labels";
import {
  cancellationReasons,
  type DialogStep,
  orderEndSchema,
  orderNoteLimit,
  orderNoteSchema,
  type OrderNoteValues,
  rejectionReasons,
} from "./rules";
import type { FoodOrder } from "./types";

const texts: Record<DialogStep, { title: string; submit: string; explanation: string }> = {
  reject: {
    title: "Reject order",
    submit: "Reject order",
    explanation:
      "The customer sees in the app that the order was not accepted. This cannot be undone.",
  },
  cancel: {
    title: "Cancel order",
    submit: "Cancel this order",
    explanation:
      "The customer sees in the app that the outlet cancelled the order. This cannot be undone.",
  },
  dispatch: {
    title: "Dispatch order",
    submit: "Dispatch order",
    explanation: "The order has left the outlet, and the customer sees that it is on its way.",
  },
  complete: {
    title: "Complete order",
    submit: "Complete order",
    explanation: "The customer has received the order. This cannot be undone.",
  },
};

/** The order is the one that was shown when the dialog was opened, with its version. */
export function OrderStepDialog({
  order,
  step,
  onClose,
}: {
  order: FoodOrder;
  step: DialogStep;
  onClose: CloseDialog;
}) {
  const ends = step === "reject" || step === "cancel";
  const reasons =
    step === "reject" ? rejectionReasons(order.fulfilment) : cancellationReasons(order.fulfilment);
  const { title, submit, explanation } = texts[step];
  const change = useFoodChange((values: OrderNoteValues) =>
    foodOrderApi.step(order, step, {
      ...(ends ? { reason: values.reason } : {}),
      ...(values.note ? { note: values.note } : {}),
    }),
  );
  const form = useForm<OrderNoteValues>({
    resolver: zodResolver(ends ? orderEndSchema : orderNoteSchema),
    defaultValues: { reason: "", note: "" },
  });
  const reason = useWatch({ control: form.control, name: "reason" });

  return (
    <ChangeDialog
      title={`${title} ${order.reference}?`}
      submitLabel={submit}
      tone={ends ? "danger" : "default"}
      change={change}
      onSubmit={form.handleSubmit((values) =>
        change.mutate(values, {
          onSuccess: () => onClose(`Order ${order.reference} ${stepDone[step]}.`),
          onError: (error) => applyServerFieldErrors(error, form.setError, ["reason", "note"]),
        }),
      )}
      onClose={onClose}
    >
      <Typography>{explanation}</Typography>
      {ends && order.payment?.method === "online" ? (
        <Alert severity="info" role="note">
          This order was paid online. Dharma will look at the payment.
        </Alert>
      ) : null}
      {step === "complete" && order.payment?.method === "cod" ? (
        <Alert severity="info" role="note">
          Cash is not recorded here. Make sure that it was collected.
        </Alert>
      ) : null}
      {ends ? (
        <FormTextField control={form.control} name="reason" label="Reason" select required>
          {reasons.map(({ value, label }) => (
            <MenuItem key={value} value={value}>
              {label}
            </MenuItem>
          ))}
        </FormTextField>
      ) : null}
      <FormTextField
        control={form.control}
        name="note"
        label={reason === "other" ? "Internal note" : "Internal note (optional)"}
        required={reason === "other"}
        multiline
        minRows={2}
        helperText={`The customer never sees it. At most ${orderNoteLimit} characters.`}
      />
    </ChangeDialog>
  );
}
