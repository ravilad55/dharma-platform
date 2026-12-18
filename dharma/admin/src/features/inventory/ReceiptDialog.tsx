import { zodResolver } from "@hookform/resolvers/zod";
import Alert from "@mui/material/Alert";
import { useForm } from "react-hook-form";

import { FormTextField } from "@/components/FormTextField";
import type { ProductScope } from "@/features/catalog/types";

import { formatQuantity, unitPlural } from "./format";
import { useNoteRequirement } from "./hooks";
import { StockChangeDialog } from "./StockChangeDialog";
import { NoteField, PartnerShopNotice, WholeNumberField } from "./StockFormFields";
import { inventoryLimits, type ReceiptValues, receiptSchema, toReceiptRequest } from "./stockRules";
import type { InventoryItem } from "./types";
import type { SettledOutcome } from "./StockChangeDialog";
import type { StockOperationControl } from "./useStockOperation";

const serverFields = ["quantity", "referenceNumber", "note"] as const;

/**
 * Records a delivery of a product that has opening stock. The quantity received is added to what is on
 * hand; two deliveries are two receipts, also with the same bill number.
 */
export function ReceiptDialog({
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
  const form = useForm<ReceiptValues>({
    resolver: (values, context, options) =>
      zodResolver(receiptSchema(noteRequired))(values, context, options),
    defaultValues: { quantity: "", referenceNumber: "", note: "" },
  });
  const units = unitPlural(item.unit);
  const onHand = `${formatQuantity(item.onHand)} ${units}`;

  return (
    <StockChangeDialog
      title="Receive stock"
      confirmTitle="Confirm receipt"
      confirmIntro="The quantity received is added to the stock on hand."
      confirmLabel="Record receipt"
      form={form}
      serverFields={serverFields}
      control={control}
      onSettled={onSettled}
      onClose={onClose}
      item={item}
      toReview={(values, current) => {
        const request = toReceiptRequest(values);
        // The unit is fixed once opening stock exists; on hand is the latest the server reported.
        const unit = current.unit ?? item.unit;
        const currentUnits = unitPlural(unit);
        const before = `${formatQuantity(current.onHand ?? item.onHand)} ${currentUnits}`;
        return {
          request: { operation: "receipts", payload: request },
          unit,
          summary: [
            { label: "Product", value: current.productName },
            {
              label: "Quantity received",
              value: `+${formatQuantity(request.quantity)} ${currentUnits}`,
            },
            { label: "On hand before", value: `${before} (as last read)` },
            ...(request.referenceNumber !== null
              ? [{ label: "Supplier bill number", value: request.referenceNumber.trim() }]
              : []),
            ...(request.note !== null ? [{ label: "Note", value: request.note.trim() }] : []),
          ],
        };
      }}
    >
      <Alert severity="info" role="note">
        Currently on hand: <strong>{onHand}</strong>. Enter only the quantity that arrived; it is
        added to the stock on hand.
      </Alert>
      {noteRequired ? <PartnerShopNotice /> : null}
      <WholeNumberField
        control={form.control}
        name="quantity"
        label={`Quantity received (${units})`}
        required
        helperText={`Whole number from 1 to ${inventoryLimits.maxQuantity}.`}
      />
      <FormTextField
        control={form.control}
        name="referenceNumber"
        label="Supplier bill number (optional)"
        fullWidth
        slotProps={{ htmlInput: { autoComplete: "off" } }}
        helperText={`The number of the supplier's bill or delivery note. At most ${inventoryLimits.referenceNumber} characters.`}
      />
      <NoteField
        control={form.control}
        name="note"
        required={noteRequired}
        requirementUnknown={unknown}
      />
    </StockChangeDialog>
  );
}
