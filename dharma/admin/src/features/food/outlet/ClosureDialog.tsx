import { zodResolver } from "@hookform/resolvers/zod";
import { useForm } from "react-hook-form";
import { z } from "zod";

import { FormTextField } from "@/components/FormTextField";
import { applyServerFieldErrors } from "@/components/serverFieldErrors";

import { ChangeDialog, type CloseDialog } from "../ChangeDialog";
import { useFoodChange } from "../hooks";
import { emptyToNull } from "../rules";
import { instantAt } from "../time";
import type { FoodClosureInput } from "../types";

/** A time of some days on which the outlet is closed in spite of its opening hours. */
export function ClosureDialog({
  timeZone,
  run,
  onClose,
}: {
  timeZone: string;
  run: (closure: FoodClosureInput) => Promise<unknown>;
  onClose: CloseDialog;
}) {
  const change = useFoodChange(run);
  const moment = z
    .string()
    .refine((value) => instantAt(value, timeZone) !== null, "Enter a date and a time.");
  const schema = z
    .object({
      startsAt: moment,
      endsAt: moment,
      reason: z.string().trim().max(200, "Use 200 characters or fewer."),
    })
    .refine(({ startsAt, endsAt }) => !startsAt || !endsAt || startsAt < endsAt, {
      path: ["endsAt"],
      message: "A closure must end after it starts.",
    });
  const form = useForm<z.infer<typeof schema>>({
    resolver: zodResolver(schema),
    defaultValues: { startsAt: "", endsAt: "", reason: "" },
  });
  const submit = form.handleSubmit(({ startsAt, endsAt, reason }) => {
    const [start, end] = [instantAt(startsAt, timeZone), instantAt(endsAt, timeZone)];
    if (!start || !end) return;
    change.mutate(
      { startsAt: start, endsAt: end, reason: emptyToNull(reason) },
      {
        onSuccess: () => onClose("The closure was added."),
        onError: (error) =>
          applyServerFieldErrors(error, form.setError, ["startsAt", "endsAt", "reason"]),
      },
    );
  });
  const picker = { type: "datetime-local", slotProps: { inputLabel: { shrink: true } } };
  return (
    <ChangeDialog
      title="Add a closure"
      submitLabel="Add closure"
      change={change}
      onSubmit={submit}
      onClose={onClose}
    >
      <FormTextField
        control={form.control}
        name="startsAt"
        label="Closed from"
        required
        helperText={`In the time zone of the outlet (${timeZone}).`}
        {...picker}
      />
      <FormTextField
        control={form.control}
        name="endsAt"
        label="Open again from"
        required
        {...picker}
      />
      <FormTextField control={form.control} name="reason" label="Reason" helperText="Optional." />
    </ChangeDialog>
  );
}
