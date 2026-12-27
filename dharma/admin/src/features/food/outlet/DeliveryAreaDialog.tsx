import TextField from "@mui/material/TextField";
import Typography from "@mui/material/Typography";
import { useState } from "react";

import { ChangeDialog, type CloseDialog } from "../ChangeDialog";
import { useFoodChange } from "../hooks";
import { deliveryAreaLimit, parsePostalCodes } from "../rules";
import type { FoodOutlet } from "../types";

function problemOf({ codes, invalid }: ReturnType<typeof parsePostalCodes>): string | null {
  if (invalid.length > 0) {
    const named = invalid.slice(0, 5).map((entry) => entry.slice(0, 20));
    const more = invalid.length > named.length ? ` and ${invalid.length - named.length} more` : "";
    return `Not a PIN code: ${named.join(", ")}${more}. A PIN code has six digits and does not start with 0.`;
  }
  return codes.length > deliveryAreaLimit
    ? `Use at most ${deliveryAreaLimit} PIN codes. There are ${codes.length}.`
    : null;
}

/** Always the whole list. What is saved is shown as a difference first, so that nothing disappears unnoticed. */
export function DeliveryAreaDialog({
  outlet,
  run,
  onClose,
}: {
  outlet: FoodOutlet;
  run: (postalCodes: string[]) => Promise<unknown>;
  onClose: CloseDialog;
}) {
  const change = useFoodChange(run);
  const { deliveryPostalCodes: saved, profile } = outlet.outlet;
  const [text, setText] = useState(saved.join("\n"));
  const [submitted, setSubmitted] = useState(false);
  const entered = parsePostalCodes(text);
  const problem = problemOf(entered);
  const added = entered.codes.filter((code) => !saved.includes(code)).length;
  const removed = saved.filter((code) => !entered.codes.includes(code)).length;
  const summary = `${entered.codes.length} of at most ${deliveryAreaLimit} PIN codes: ${added} added, ${removed} removed.`;
  return (
    <ChangeDialog
      title="Delivery PIN codes"
      submitLabel="Save PIN codes"
      change={change}
      onSubmit={(event) => {
        event.preventDefault();
        setSubmitted(true);
        if (problem) return;
        change.mutate(entered.codes, {
          onSuccess: () => onClose("The delivery PIN codes were saved."),
        });
      }}
      onClose={onClose}
    >
      <Typography variant="body2" color="text.secondary">
        Enter every PIN code to which this outlet delivers, separated by spaces, commas or lines.
        The PIN code of the address ({profile.postalCode}) counts only if it is in the list. Without
        any PIN code, the outlet delivers nowhere.
      </Typography>
      <TextField
        label="PIN codes"
        value={text}
        onChange={(event) => setText(event.target.value)}
        multiline
        minRows={4}
        maxRows={12}
        fullWidth
        error={submitted && problem !== null}
        helperText={submitted && problem ? problem : summary}
      />
    </ChangeDialog>
  );
}
