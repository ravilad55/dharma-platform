import { zodResolver } from "@hookform/resolvers/zod";
import Alert from "@mui/material/Alert";
import Box from "@mui/material/Box";
import Typography from "@mui/material/Typography";
import { useForm, useWatch } from "react-hook-form";

import type { ProductScope } from "@/features/catalog/types";

import {
  countOutcomeText,
  expectedQuantityExplanation,
  formatQuantity,
  formatSignedQuantity,
  unitLabel,
  unitPlural,
} from "./format";
import { useNoteRequirement } from "./hooks";
import { type SettledOutcome, StockChangeDialog, SummaryList } from "./StockChangeDialog";
import { NoteField, PartnerShopNotice, WholeNumberField } from "./StockFormFields";
import { StockStatusChip } from "./StockStatusChip";
import {
  countedQuantityOf,
  countNoteProblem,
  countReservedProblem,
  inventoryLimits,
  stockCountSchema,
  type StockCountValues,
  toStockCountRequest,
} from "./stockRules";
import type { InventoryItem } from "./types";
import type { StockOperationControl } from "./useStockOperation";

const serverFields = ["countedQuantity", "note"] as const;

/** The figures a count is made against: the stock as last read, never editable. */
function ExpectedFigures({ item, units }: { item: CountableItem; units: string }) {
  const reserved = item.reserved ?? 0;
  return (
    <Alert severity="info" role="note" icon={false} aria-label="Recorded stock">
      <Typography variant="subtitle2" component="p" sx={{ mb: 0.5 }}>
        Recorded in Dharma (as last read)
      </Typography>
      <SummaryList
        rows={[
          { label: "Product", value: item.productName },
          { label: "Unit", value: unitLabel(item.unit) },
          { label: "Expected on hand", value: `${formatQuantity(item.onHand)} ${units}` },
          { label: "Reserved for orders", value: `${formatQuantity(reserved)} ${units}` },
          {
            label: "Available",
            value: `${formatQuantity(item.available ?? item.onHand - reserved)} ${units}`,
          },
          {
            label: "Stock status",
            value: <StockStatusChip status={item.stockStatus} />,
          },
          {
            label: "Stock version",
            value: <span style={{ fontFamily: "monospace" }}>{item.version ?? "none"}</span>,
          },
        ]}
      />
    </Alert>
  );
}

type CountableItem = InventoryItem & { unit: string; onHand: number };

/**
 * The physical stock count of a configured product (doc 28 §6.5, §19.8): the quantity found on the shelf replaces
 * the recorded one. The expected quantity is the server's, read here and never typed; the count is sent with the
 * version it was made against (If-Match), and the server records it only if the stock is still at that version. A
 * count without a difference changes no stock and writes no movement, but it is recorded all the same.
 */
export function StockCountDialog({
  scope,
  item,
  control,
  onSettled,
  onClose,
}: {
  scope: ProductScope;
  /** A configured product: unit, on hand and version are known. */
  item: CountableItem;
  control: StockOperationControl;
  onSettled: (outcome: SettledOutcome) => void;
  onClose: () => void;
}) {
  const { noteRequired, unknown } = useNoteRequirement(scope, item.shopId);
  const form = useForm<StockCountValues>({
    resolver: (values, context, options) =>
      zodResolver(stockCountSchema(noteRequired, item.onHand, values))(values, context, options),
    defaultValues: { countedQuantity: "", note: "" },
  });
  const units = unitPlural(item.unit);
  const reserved = item.reserved ?? 0;
  const countedText = useWatch({ control: form.control, name: "countedQuantity" });
  const counted = countedQuantityOf(countedText);
  const difference = counted === null ? null : counted - item.onHand;
  const reservedProblem = counted === null ? null : countReservedProblem(counted, reserved, units);

  return (
    <StockChangeDialog
      title="Physical stock count"
      confirmTitle="Confirm stock count"
      confirmIntro={
        <Typography variant="body2">
          The counted quantity replaces the recorded one. The figures after the count are an
          estimate from the stock as last read: nothing has been recorded yet. The count is sent
          with the stock version it was made against; if the stock changes before it arrives,
          nothing is recorded and you count again.
        </Typography>
      }
      confirmLabel="Record stock count"
      form={form}
      serverFields={serverFields}
      control={control}
      onSettled={onSettled}
      onClose={onClose}
      item={item}
      stockProblem={(values, current) => {
        const value = countedQuantityOf(values.countedQuantity);
        if (value === null || current.onHand === null) return null;
        const currentUnits = unitPlural(current.unit ?? item.unit);
        const message = countReservedProblem(value, current.reserved ?? 0, currentUnits);
        if (message !== null) return { field: "countedQuantity", message };
        // A count reviewed without a difference may have one against the stock as it is now: it must be explained.
        const noteMessage = countNoteProblem(
          values.note,
          values.countedQuantity,
          current.onHand,
          noteRequired,
        );
        return noteMessage === null
          ? null
          : {
              field: "note",
              message: noteMessage,
              notice:
                "The stock of this product changed since you opened this form, for example in another tab, so your count now differs from the recorded quantity. Explain the difference in a note, review and confirm again. Nothing was sent.",
            };
      }}
      refusalFields={{
        quantity_exceeds_stock: {
          field: "countedQuantity",
          message: "Lower than the units reserved for orders. Check the count.",
        },
        version_mismatch: {
          field: "countedQuantity",
          message: "Count the shelf again and enter the new count.",
          clear: true,
        },
      }}
      refusalNotices={{
        version_mismatch:
          "Nothing was recorded: the stock of this product was changed by someone else before your count arrived. The recorded figures were read again and are shown below. Count the shelf again and enter the new count; it is sent as a new request only when you confirm it.",
        precondition_required:
          "Nothing was recorded: the count did not name the stock version it was made against. The stock was read again; review the count and confirm again.",
      }}
      toReview={(values, current) => {
        const request = toStockCountRequest(values);
        const unit = current.unit ?? item.unit;
        const currentUnits = unitPlural(unit);
        const expected = current.onHand ?? item.onHand;
        const currentReserved = current.reserved ?? 0;
        const delta = request.countedQuantity - expected;
        return {
          request: { operation: "stock-count", payload: request },
          unit,
          summary: [
            { label: "Product", value: current.productName },
            { label: "Unit", value: unitLabel(unit) },
            { label: "Expected on hand", value: `${formatQuantity(expected)} ${currentUnits}` },
            {
              label: "Physical count",
              value: `${formatQuantity(request.countedQuantity)} ${currentUnits}`,
            },
            {
              label: "Difference",
              value: `${formatSignedQuantity(delta)} ${currentUnits}. ${countOutcomeText(delta, currentUnits)}`,
            },
            {
              label: "Reserved for orders",
              value: `${formatQuantity(currentReserved)} ${currentUnits} (not changed)`,
            },
            {
              label: "On hand afterwards",
              value: `${formatQuantity(request.countedQuantity)} ${currentUnits}, ${formatQuantity(request.countedQuantity - currentReserved)} available (estimate)`,
            },
            {
              label: "Counted against version",
              value: <span style={{ fontFamily: "monospace" }}>{current.version ?? "none"}</span>,
            },
            { label: "Note", value: request.note !== null ? request.note.trim() : "None" },
          ],
        };
      }}
    >
      <ExpectedFigures item={item} units={units} />
      <Typography variant="body2">{expectedQuantityExplanation}</Typography>
      {noteRequired ? <PartnerShopNotice /> : null}
      <WholeNumberField
        control={form.control}
        name="countedQuantity"
        label={`Counted quantity (${units})`}
        required
        helperText={`A whole number from 0 to ${inventoryLimits.maxQuantity}. Type 0 if the shelf is empty.`}
      />
      <Box role="status" aria-live="polite" aria-label="Count preview">
        <Typography variant="body2">
          {difference === null || counted === null ? (
            "Difference: enter the counted quantity first."
          ) : (
            <>
              Expected {formatQuantity(item.onHand)} {units}, counted {formatQuantity(counted)}{" "}
              {units}. Difference:{" "}
              <strong>
                {formatSignedQuantity(difference)} {units}
              </strong>
              . <strong>{countOutcomeText(difference, units)}</strong>
            </>
          )}
        </Typography>
        {reservedProblem !== null ? (
          <Typography variant="body2" sx={{ mt: 0.5 }}>
            {reservedProblem}
          </Typography>
        ) : null}
      </Box>
      <NoteField
        control={form.control}
        name="note"
        required={noteRequired || (difference !== null && difference !== 0)}
        requirementUnknown={unknown}
      />
    </StockChangeDialog>
  );
}
