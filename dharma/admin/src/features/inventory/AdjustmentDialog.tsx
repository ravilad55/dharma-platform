import { zodResolver } from "@hookform/resolvers/zod";
import Alert from "@mui/material/Alert";
import Typography from "@mui/material/Typography";
import { useEffect } from "react";
import { useForm, useWatch } from "react-hook-form";

import type { ProductScope } from "@/features/catalog/types";

import {
  estimateRows,
  formatQuantity,
  formatSignedQuantity,
  reasonLabel,
  unitPlural,
} from "./format";
import { useNoteRequirement } from "./hooks";
import { type SettledOutcome, StockChangeDialog } from "./StockChangeDialog";
import {
  type Choice,
  ChoiceField,
  NoteField,
  PartnerShopNotice,
  SignedWholeNumberField,
  StockFigures,
} from "./StockFormFields";
import {
  type AdjustmentDirection,
  adjustmentDirection,
  adjustmentReasonsFor,
  adjustmentSchema,
  type AdjustmentValues,
  inventoryLimits,
  parseSignedWholeNumber,
  reasonNeedsNote,
  stockChangeProblem,
  toAdjustmentRequest,
} from "./stockRules";
import type { AdjustmentReason, InventoryItem } from "./types";
import type { StockOperationControl } from "./useStockOperation";

const serverFields = ["quantityChange", "reason", "note"] as const;

const reasonDescriptions: Record<AdjustmentReason, string> = {
  found: "Units turned up that were not recorded.",
  lost: "Units are missing and cannot be found.",
  returned_to_supplier: "Units were sent back to the supplier.",
  entry_error: "An earlier entry was wrong. Needs a note.",
  other: "Anything else. Needs a note.",
};

function reasonChoices(direction: AdjustmentDirection): Choice[] {
  return adjustmentReasonsFor(direction).map((reason) => ({
    value: reason,
    label: reasonLabel(reason),
    description: reasonDescriptions[reason],
  }));
}

/** "Adds 5 packs" / "Removes 3 packs": the direction in words, so it does not depend on reading a sign. */
function changeInWords(change: number, units: string): string {
  return `${change > 0 ? "Adds" : "Removes"} ${formatQuantity(Math.abs(change))} ${units}`;
}

/**
 * Corrects the recorded stock of a configured product to what is really there, up or down, with a reason that
 * fits the direction. Damage and wastage are not adjustments: they are written off (WriteOffDialog).
 */
export function AdjustmentDialog({
  scope,
  item,
  control,
  onSettled,
  onClose,
}: {
  scope: ProductScope;
  /** A configured product: unit and on hand are known. */
  item: InventoryItem & { unit: string; onHand: number };
  control: StockOperationControl;
  onSettled: (outcome: SettledOutcome) => void;
  onClose: () => void;
}) {
  const { noteRequired, unknown } = useNoteRequirement(scope, item.shopId);
  const form = useForm<AdjustmentValues>({
    resolver: (values, context, options) =>
      zodResolver(adjustmentSchema(noteRequired, values))(values, context, options),
    defaultValues: { quantityChange: "", reason: "", note: "" },
  });
  const units = unitPlural(item.unit);
  const [quantityChange, reason] = useWatch({
    control: form.control,
    name: ["quantityChange", "reason"],
  });
  const direction = adjustmentDirection(quantityChange);
  const change = direction === null ? null : (parseSignedWholeNumber(quantityChange) ?? 0);

  const changeProblem =
    change === null
      ? null
      : stockChangeProblem(change, { onHand: item.onHand, reserved: item.reserved ?? 0 }, units);

  // A reason that does not fit the new direction is cleared, never kept or sent.
  useEffect(() => {
    if (
      direction !== null &&
      reason !== "" &&
      !(adjustmentReasonsFor(direction) as readonly string[]).includes(reason)
    ) {
      form.setValue("reason", "");
    }
  }, [direction, reason, form]);

  return (
    <StockChangeDialog
      title="Adjust stock"
      confirmTitle="Confirm adjustment"
      confirmIntro={
        <Typography variant="body2">
          An adjustment corrects the recorded stock. The figures after the change are an estimate
          from the stock as last read: nothing has been changed yet, and the server records the
          actual result.
        </Typography>
      }
      confirmLabel="Record adjustment"
      form={form}
      serverFields={serverFields}
      control={control}
      onSettled={onSettled}
      onClose={onClose}
      item={item}
      stockProblem={(values, current) => {
        const delta = parseSignedWholeNumber(values.quantityChange) ?? 0;
        const message =
          current.onHand === null
            ? null
            : stockChangeProblem(
                delta,
                { onHand: current.onHand, reserved: current.reserved ?? 0 },
                unitPlural(current.unit ?? item.unit),
              );
        return message === null ? null : { field: "quantityChange", message };
      }}
      refusalFields={{
        quantity_exceeds_stock: {
          field: "quantityChange",
          message: "More than the available stock: reserved units cannot be removed.",
        },
      }}
      toReview={(values, current) => {
        const request = toAdjustmentRequest(values);
        const unit = current.unit ?? item.unit;
        const currentUnits = unitPlural(unit);
        const delta = request.quantityChange;
        return {
          request: { operation: "adjustments", payload: request },
          unit,
          summary: [
            { label: "Product", value: current.productName },
            {
              label: "Adjustment",
              value: `${formatSignedQuantity(delta)} ${currentUnits} (${changeInWords(delta, currentUnits).toLowerCase()})`,
            },
            { label: "Reason", value: reasonLabel(request.reason) },
            ...estimateRows(
              { ...current, onHand: current.onHand ?? item.onHand },
              delta,
              currentUnits,
            ),
            ...(request.note !== null ? [{ label: "Note", value: request.note.trim() }] : []),
          ],
        };
      }}
    >
      <StockFigures
        onHand={item.onHand}
        reserved={item.reserved}
        available={item.available}
        units={units}
      />
      {noteRequired ? <PartnerShopNotice /> : null}
      <SignedWholeNumberField
        control={form.control}
        name="quantityChange"
        label={`Adjustment (${units})`}
        required
        helperText={`A whole number from -${inventoryLimits.maxQuantity} to ${inventoryLimits.maxQuantity}, not 0. Type 5 to add 5 ${units}, -5 to remove 5.`}
      />
      <Typography variant="body2" role="status" aria-live="polite" aria-label="Adjustment preview">
        {change === null ? (
          "Direction: enter the adjustment first."
        ) : changeProblem !== null ? (
          <>
            Direction: <strong>{change > 0 ? "Increase" : "Decrease"}</strong>. {changeProblem}
          </>
        ) : (
          <>
            Direction: <strong>{change > 0 ? "Increase" : "Decrease"}</strong>.{" "}
            {changeInWords(change, units)}. Estimated on hand afterwards:{" "}
            <strong>
              {formatQuantity(item.onHand + change)} {units}
            </strong>{" "}
            (an estimate until the server records it).
          </>
        )}
      </Typography>
      {direction === null ? (
        <Alert severity="info" role="note">
          The reasons depend on the direction: enter the adjustment first.
        </Alert>
      ) : (
        <ChoiceField
          key={direction}
          control={form.control}
          name="reason"
          legend={direction === "increase" ? "Reason for the increase" : "Reason for the decrease"}
          choices={reasonChoices(direction)}
          helperText="Why the recorded stock is corrected."
        />
      )}
      <NoteField
        control={form.control}
        name="note"
        required={noteRequired || reasonNeedsNote(reason)}
        requirementUnknown={unknown}
      />
    </StockChangeDialog>
  );
}
