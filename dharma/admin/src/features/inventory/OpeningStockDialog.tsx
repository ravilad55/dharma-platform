import { zodResolver } from "@hookform/resolvers/zod";
import Alert from "@mui/material/Alert";
import FormControl from "@mui/material/FormControl";
import FormControlLabel from "@mui/material/FormControlLabel";
import FormHelperText from "@mui/material/FormHelperText";
import FormLabel from "@mui/material/FormLabel";
import Radio from "@mui/material/Radio";
import RadioGroup from "@mui/material/RadioGroup";
import { Controller, useForm } from "react-hook-form";

import type { ProductScope } from "@/features/catalog/types";

import { formatQuantity, unitLabel, unitPlural } from "./format";
import { useNoteRequirement } from "./hooks";
import { StockChangeDialog } from "./StockChangeDialog";
import { NoteField, PartnerShopNotice, WholeNumberField } from "./StockFormFields";
import {
  inventoryLimits,
  type OpeningStockValues,
  openingStockSchema,
  toOpeningStockRequest,
} from "./stockRules";
import type { InventoryItem } from "./types";
import type { SettledOutcome } from "./StockChangeDialog";
import type { StockOperationControl } from "./useStockOperation";

const serverFields = ["unit", "quantity", "lowStockThreshold", "note"] as const;

/**
 * Sets the opening stock of a product that has none: once, for good. Unit and quantity are never
 * preselected; 0 is accepted only when typed.
 */
export function OpeningStockDialog({
  scope,
  item,
  control,
  onSettled,
  onClose,
}: {
  scope: ProductScope;
  item: InventoryItem;
  control: StockOperationControl;
  onSettled: (outcome: SettledOutcome) => void;
  onClose: () => void;
}) {
  const { noteRequired, unknown } = useNoteRequirement(scope, item.shopId);
  const form = useForm<OpeningStockValues>({
    resolver: (values, context, options) =>
      zodResolver(openingStockSchema(noteRequired))(values, context, options),
    defaultValues: { unit: "", quantity: "", lowStockThreshold: "", note: "" },
  });

  return (
    <StockChangeDialog
      title="Set opening stock"
      confirmTitle="Confirm opening stock"
      confirmIntro="Opening stock is set only once. Check it before you confirm: later deliveries are recorded as receipts."
      confirmLabel="Set opening stock"
      form={form}
      serverFields={serverFields}
      control={control}
      onSettled={onSettled}
      onClose={onClose}
      item={item}
      toReview={(values, current) => {
        const request = toOpeningStockRequest(values);
        const units = unitPlural(request.unit);
        return {
          request: { operation: "opening-stock", payload: request },
          unit: request.unit,
          summary: [
            { label: "Product", value: current.productName },
            { label: "Unit", value: unitLabel(request.unit) },
            { label: "Opening quantity", value: `${formatQuantity(request.quantity)} ${units}` },
            {
              label: "Low-stock threshold",
              value:
                request.lowStockThreshold === null
                  ? "No warning"
                  : `${formatQuantity(request.lowStockThreshold)} ${units}`,
            },
            ...(request.note !== null ? [{ label: "Note", value: request.note.trim() }] : []),
          ],
        };
      }}
    >
      <Alert severity="info" role="note">
        Opening stock records what is on the shelf now for {item.productName}. It is set only once
        and cannot be replaced later; deliveries after it are recorded as receipts.
      </Alert>
      {noteRequired ? <PartnerShopNotice /> : null}
      <Controller
        name="unit"
        control={form.control}
        render={({ field, fieldState }) => (
          <FormControl component="fieldset" required error={Boolean(fieldState.error)}>
            <FormLabel component="legend">Inventory unit</FormLabel>
            <RadioGroup
              row
              name={field.name}
              value={field.value}
              onBlur={field.onBlur}
              onChange={(_, next) => field.onChange(next)}
            >
              <FormControlLabel
                value="piece"
                control={<Radio slotProps={{ input: { ref: field.ref } }} />}
                label="Piece"
              />
              <FormControlLabel value="pack" control={<Radio />} label="Pack" />
            </RadioGroup>
            <FormHelperText>
              {fieldState.error?.message ??
                "How the stock of this product is counted, from now on and in every movement."}
            </FormHelperText>
          </FormControl>
        )}
      />
      <WholeNumberField
        control={form.control}
        name="quantity"
        label="Opening quantity"
        required
        helperText={`Whole number from 0 to ${inventoryLimits.maxQuantity}. Enter 0 if there is none yet.`}
      />
      <WholeNumberField
        control={form.control}
        name="lowStockThreshold"
        label="Low-stock threshold (optional)"
        helperText="Warn when available stock falls to this number. Leave empty for no warning."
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
