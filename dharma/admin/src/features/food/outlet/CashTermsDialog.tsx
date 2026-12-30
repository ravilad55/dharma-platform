import Checkbox from "@mui/material/Checkbox";
import FormControlLabel from "@mui/material/FormControlLabel";
import InputAdornment from "@mui/material/InputAdornment";
import TextField from "@mui/material/TextField";
import Typography from "@mui/material/Typography";
import { useState } from "react";

import { ChangeDialog, type CloseDialog } from "../ChangeDialog";
import { useFoodChange } from "../hooks";
import { formatPaise, parseRupees, toRupeesText } from "../menu/money";
import { maxCashMaximumMinor } from "../rules";
import type { FoodCashTerms, FoodOutlet } from "../types";

/** Whether customers may pay the outlet in cash, and up to which amount. */
export function CashTermsDialog({
  outlet,
  run,
  onClose,
}: {
  outlet: FoodOutlet;
  run: (terms: FoodCashTerms) => Promise<unknown>;
  onClose: CloseDialog;
}) {
  const change = useFoodChange(run);
  const saved = outlet.outlet.cashOnDelivery;
  const [enabled, setEnabled] = useState(saved.enabled);
  const [maximum, setMaximum] = useState(
    saved.maximumMinor === null ? "" : toRupeesText(saved.maximumMinor),
  );
  const [submitted, setSubmitted] = useState(false);
  const maximumMinor = maximum.trim() === "" ? null : parseRupees(maximum);
  const isWrong = maximum.trim() !== "" && (!maximumMinor || maximumMinor > maxCashMaximumMinor);
  return (
    <ChangeDialog
      title="Cash on delivery"
      submitLabel="Save cash settings"
      change={change}
      onSubmit={(event) => {
        event.preventDefault();
        setSubmitted(true);
        if (isWrong) return;
        change.mutate(
          { enabled, maximumMinor },
          { onSuccess: () => onClose("The cash settings were saved.") },
        );
      }}
      onClose={onClose}
    >
      <Typography variant="body2" color="text.secondary">
        This counts for delivery and takeaway. Orders that are already placed do not change.
      </Typography>
      <FormControlLabel
        control={
          <Checkbox checked={enabled} onChange={(event) => setEnabled(event.target.checked)} />
        }
        label="Accept cash"
      />
      <TextField
        label="Highest order value for cash"
        value={maximum}
        onChange={(event) => setMaximum(event.target.value)}
        fullWidth
        error={submitted && isWrong}
        helperText={
          submitted && isWrong
            ? `Enter an amount above ₹0, up to ${formatPaise(maxCashMaximumMinor)}, for example 1500.`
            : "The whole order counts, with delivery fee and tax. Empty: no maximum."
        }
        slotProps={{
          htmlInput: { inputMode: "decimal" },
          input: { startAdornment: <InputAdornment position="start">₹</InputAdornment> },
        }}
      />
    </ChangeDialog>
  );
}
