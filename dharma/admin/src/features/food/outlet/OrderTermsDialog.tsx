import InputAdornment from "@mui/material/InputAdornment";
import TextField from "@mui/material/TextField";
import Typography from "@mui/material/Typography";
import { useState } from "react";

import { ChangeDialog, type CloseDialog } from "../ChangeDialog";
import { useFoodChange } from "../hooks";
import { formatPaise, parseRupees, toRupeesText } from "../menu/money";
import { collectionInstructionsLimit, maxDeliveryFeeMinor, maxMinimumOrderMinor } from "../rules";
import type { FoodOrderTerms, FoodOutlet } from "../types";

/** Paise; an empty field means none. Null if it is no amount up to the highest one. */
function amountOf(text: string, highest: number): number | null {
  const minor = text.trim() === "" ? 0 : parseRupees(text);
  return minor === null || minor > highest ? null : minor;
}

const textOf = (minor: number) => (minor === 0 ? "" : toRupeesText(minor));

/** Always all three, as the server stores them. */
export function OrderTermsDialog({
  outlet,
  run,
  onClose,
}: {
  outlet: FoodOutlet;
  run: (terms: FoodOrderTerms) => Promise<unknown>;
  onClose: CloseDialog;
}) {
  const change = useFoodChange(run);
  const saved = outlet.outlet.orderTerms;
  const [minimum, setMinimum] = useState(textOf(saved.minimumOrderMinor));
  const [fee, setFee] = useState(textOf(saved.deliveryFeeMinor));
  const [instructions, setInstructions] = useState(saved.collectionInstructions ?? "");
  const [submitted, setSubmitted] = useState(false);
  const minimumOrderMinor = amountOf(minimum, maxMinimumOrderMinor);
  const deliveryFeeMinor = amountOf(fee, maxDeliveryFeeMinor);
  const text = instructions.trim();
  const tooLong = text.length > collectionInstructionsLimit;
  const amountField = (
    label: string,
    value: string,
    onChange: (value: string) => void,
    isWrong: boolean,
    highest: number,
    help: string,
  ) => (
    <TextField
      label={label}
      value={value}
      onChange={(event) => onChange(event.target.value)}
      fullWidth
      error={submitted && isWrong}
      helperText={
        submitted && isWrong
          ? `Enter an amount from ₹0 to ${formatPaise(highest)}, for example 35 or 35.50.`
          : help
      }
      slotProps={{
        htmlInput: { inputMode: "decimal" },
        input: { startAdornment: <InputAdornment position="start">₹</InputAdornment> },
      }}
    />
  );
  return (
    <ChangeDialog
      title="Order terms"
      submitLabel="Save order terms"
      change={change}
      onSubmit={(event) => {
        event.preventDefault();
        setSubmitted(true);
        if (minimumOrderMinor === null || deliveryFeeMinor === null || tooLong) return;
        change.mutate(
          { minimumOrderMinor, deliveryFeeMinor, collectionInstructions: text || null },
          { onSuccess: () => onClose("The order terms were saved.") },
        );
      }}
      onClose={onClose}
    >
      <Typography variant="body2" color="text.secondary">
        Customers see these when they check out. A change counts for every order that is not placed
        yet.
      </Typography>
      {amountField(
        "Minimum order for delivery",
        minimum,
        setMinimum,
        minimumOrderMinor === null,
        maxMinimumOrderMinor,
        "The dishes alone must reach it, without the delivery fee. Empty: no minimum.",
      )}
      {amountField(
        "Delivery fee",
        fee,
        setFee,
        deliveryFeeMinor === null,
        maxDeliveryFeeMinor,
        "The same for every delivery. Empty: free delivery.",
      )}
      <TextField
        label="Collection instructions"
        value={instructions}
        onChange={(event) => setInstructions(event.target.value)}
        multiline
        minRows={2}
        maxRows={6}
        fullWidth
        error={submitted && tooLong}
        helperText={
          submitted && tooLong
            ? `Use at most ${collectionInstructionsLimit} characters. There are ${text.length}.`
            : "For takeaway, for example which door to use. Customers can read this text."
        }
      />
    </ChangeDialog>
  );
}
