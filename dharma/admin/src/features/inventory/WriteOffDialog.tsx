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
  movementTypeLabel,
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
  StockFigures,
  WholeNumberField,
} from "./StockFormFields";
import {
  inventoryLimits,
  parseWholeNumber,
  stockChangeProblem,
  toWriteOffRequest,
  writeOffReasonsFor,
  writeOffSchema,
  type WriteOffValues,
} from "./stockRules";
import { type InventoryItem, type WriteOffType, writeOffTypes } from "./types";
import type { StockOperationControl } from "./useStockOperation";

const serverFields = ["type", "quantity", "reason", "note"] as const;

const typeChoices: Choice[] = [
  {
    value: "damage",
    label: movementTypeLabel("damage"),
    description: "Goods that are damaged, broken or contaminated.",
  },
  {
    value: "wastage",
    label: movementTypeLabel("wastage"),
    description: "Perishable goods that wilted or spoiled, or unsold goods that were discarded.",
  },
];

function isWriteOffType(type: string): type is WriteOffType {
  return (writeOffTypes as readonly string[]).includes(type);
}

/**
 * Removes damaged or wasted units of a configured product from usable stock, on purpose. It is not an adjustment:
 * damage and wastage stay visible as such in the ledger. Units reserved for orders are never removed; everything
 * else may be.
 */
export function WriteOffDialog({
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
  const form = useForm<WriteOffValues>({
    resolver: (values, context, options) =>
      zodResolver(writeOffSchema(noteRequired, values))(values, context, options),
    defaultValues: { type: "", quantity: "", reason: "", note: "" },
  });
  const units = unitPlural(item.unit);
  const [type, quantity, reason] = useWatch({
    control: form.control,
    name: ["type", "quantity", "reason"],
  });
  const knownType = isWriteOffType(type) ? type : null;
  const removed = parseWholeNumber(quantity);
  const validRemoval =
    removed !== null && removed >= 1 && removed <= inventoryLimits.maxQuantity ? removed : null;

  const removalProblem =
    validRemoval === null
      ? null
      : stockChangeProblem(
          -validRemoval,
          { onHand: item.onHand, reserved: item.reserved ?? 0 },
          units,
        );

  // Changing the type clears a reason of the other type, so it is never sent with the wrong one.
  useEffect(() => {
    if (
      knownType !== null &&
      reason !== "" &&
      !(writeOffReasonsFor(knownType) as readonly string[]).includes(reason)
    ) {
      form.setValue("reason", "");
    }
  }, [knownType, reason, form]);

  return (
    <StockChangeDialog
      title="Write off stock"
      confirmTitle="Confirm write-off"
      confirmIntro={
        <Typography variant="body2">
          These units are removed from usable stock for good. The figures after the write-off are an
          estimate from the stock as last read: nothing has been changed yet, and the server records
          the actual result.
        </Typography>
      }
      confirmLabel="Record write-off"
      form={form}
      serverFields={serverFields}
      control={control}
      onSettled={onSettled}
      onClose={onClose}
      item={item}
      stockProblem={(values, current) => {
        const message =
          current.onHand === null
            ? null
            : stockChangeProblem(
                -(parseWholeNumber(values.quantity) ?? 0),
                { onHand: current.onHand, reserved: current.reserved ?? 0 },
                unitPlural(current.unit ?? item.unit),
              );
        return message === null ? null : { field: "quantity", message };
      }}
      refusalFields={{
        quantity_exceeds_stock: {
          field: "quantity",
          message: "More than the available stock: reserved units cannot be written off.",
        },
      }}
      toReview={(values, current) => {
        const request = toWriteOffRequest(values);
        const unit = current.unit ?? item.unit;
        const currentUnits = unitPlural(unit);
        return {
          request: { operation: "write-offs", payload: request },
          unit,
          summary: [
            { label: "Product", value: current.productName },
            { label: "Type", value: movementTypeLabel(request.type) },
            { label: "Reason", value: reasonLabel(request.reason) },
            {
              label: "Quantity to remove",
              value: `${formatSignedQuantity(-request.quantity)} ${currentUnits} (removes ${formatQuantity(request.quantity)} ${currentUnits})`,
            },
            ...estimateRows(
              { ...current, onHand: current.onHand ?? item.onHand },
              -request.quantity,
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
      <ChoiceField
        control={form.control}
        name="type"
        legend="Type of write-off"
        choices={typeChoices}
        helperText="Damage and wastage are recorded separately."
      />
      {knownType === null ? (
        <Alert severity="info" role="note">
          The reasons depend on the type: choose damage or wastage first.
        </Alert>
      ) : (
        <ChoiceField
          key={knownType}
          control={form.control}
          name="reason"
          legend={`Reason for the ${knownType}`}
          choices={writeOffReasonsFor(knownType).map((value) => ({
            value,
            label: reasonLabel(value),
          }))}
          helperText="What happened to these units."
          row
        />
      )}
      <WholeNumberField
        control={form.control}
        name="quantity"
        label={`Quantity to remove (${units})`}
        required
        helperText={`Whole number from 1 to ${inventoryLimits.maxQuantity}. Units reserved for orders cannot be removed.`}
      />
      <Typography variant="body2" role="status" aria-live="polite" aria-label="Write-off preview">
        {validRemoval === null ? (
          "Enter the quantity to see the stock afterwards."
        ) : removalProblem !== null ? (
          removalProblem
        ) : (
          <>
            Removes {formatQuantity(validRemoval)} {units}. Estimated on hand afterwards:{" "}
            <strong>
              {formatQuantity(item.onHand - validRemoval)} {units}
            </strong>{" "}
            (an estimate until the server records it).
          </>
        )}
      </Typography>
      <NoteField
        control={form.control}
        name="note"
        required={noteRequired}
        requirementUnknown={unknown}
      />
    </StockChangeDialog>
  );
}
