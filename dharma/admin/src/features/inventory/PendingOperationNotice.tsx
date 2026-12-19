import Alert from "@mui/material/Alert";
import AlertTitle from "@mui/material/AlertTitle";
import Box from "@mui/material/Box";
import Button from "@mui/material/Button";
import CircularProgress from "@mui/material/CircularProgress";
import Typography from "@mui/material/Typography";

import {
  formatDateTime,
  formatQuantity,
  formatSignedQuantity,
  movementTypeLabel,
  reasonLabel,
  unitLabel,
  unitPlural,
} from "./format";
import type { PendingOperation } from "./pendingOperations";
import { SummaryList, type SummaryRow } from "./StockChangeDialog";
import type { PendingState } from "./useStockOperation";

function operationName(record: PendingOperation): string {
  switch (record.operation) {
    case "opening-stock":
      return "Opening stock";
    case "receipts":
      return "Receipt";
    case "adjustments":
      return "Adjustment";
    case "write-offs":
      return `Write-off (${movementTypeLabel(record.payload.type).toLowerCase()})`;
    case "stock-count":
      return "Physical stock count";
  }
}

/** The request exactly as it was confirmed, and as a retry sends it. */
function requestRows(record: PendingOperation): SummaryRow[] {
  const units = unitPlural(record.unit);
  if (record.operation === "opening-stock") {
    const { payload } = record;
    return [
      { label: "Unit", value: unitLabel(payload.unit) },
      { label: "Opening quantity", value: `${formatQuantity(payload.quantity)} ${units}` },
      {
        label: "Low-stock threshold",
        value:
          payload.lowStockThreshold === null
            ? "No warning"
            : `${formatQuantity(payload.lowStockThreshold)} ${units}`,
      },
      ...(payload.note !== null ? [{ label: "Note", value: payload.note.trim() }] : []),
    ];
  }
  if (record.operation === "adjustments") {
    const { payload } = record;
    return [
      { label: "Adjustment", value: `${formatSignedQuantity(payload.quantityChange)} ${units}` },
      { label: "Reason", value: reasonLabel(payload.reason) },
      ...(payload.note !== null ? [{ label: "Note", value: payload.note.trim() }] : []),
    ];
  }
  if (record.operation === "write-offs") {
    const { payload } = record;
    return [
      { label: "Type", value: movementTypeLabel(payload.type) },
      { label: "Reason", value: reasonLabel(payload.reason) },
      { label: "Quantity to remove", value: `${formatSignedQuantity(-payload.quantity)} ${units}` },
      ...(payload.note !== null ? [{ label: "Note", value: payload.note.trim() }] : []),
    ];
  }
  if (record.operation === "stock-count") {
    const { payload } = record;
    return [
      { label: "Counted quantity", value: `${formatQuantity(payload.countedQuantity)} ${units}` },
      {
        label: "Counted against version",
        value: <span style={{ fontFamily: "monospace" }}>{record.ifMatch}</span>,
      },
      ...(payload.note !== null ? [{ label: "Note", value: payload.note.trim() }] : []),
    ];
  }
  const { payload } = record;
  return [
    { label: "Quantity received", value: `+${formatQuantity(payload.quantity)} ${units}` },
    ...(payload.referenceNumber !== null
      ? [{ label: "Supplier bill number", value: payload.referenceNumber.trim() }]
      : []),
    ...(payload.note !== null ? [{ label: "Note", value: payload.note.trim() }] : []),
  ];
}

/** Why the outcome is open, in words that never claim the change was or was not saved. */
function uncertainReason(record: PendingOperation): string {
  const failure = record.lastFailure;
  if (failure?.code === "inventory_busy") {
    return "The stock was being changed by someone else at the same time, so the server could not answer for this request yet.";
  }
  if (failure?.status === 429) return "The server asked to wait a moment before sending again.";
  if (failure?.status === undefined) {
    return "No answer arrived from the server (connection lost, timeout or page closed), so it is not known whether it was saved.";
  }
  return "The server could not confirm the result, so it is not known whether it was saved.";
}

/**
 * A stock change of this product whose outcome is open. Its forms stay locked: the only ways forward are to
 * send the identical request again, which the server records at most once (doc 28 §11, §13.2), or, after a key
 * conflict, to review it and archive it.
 */
export function PendingOperationNotice({
  pending,
  canAct,
  onRetry,
  onReview,
}: {
  pending: PendingState;
  /** False while the product's shop is unknown or the browser cannot coordinate tabs. */
  canAct: boolean;
  onRetry: () => void;
  onReview: () => void;
}) {
  const { record } = pending.view;
  const title = `${operationName(record)} of ${record.productName}`;
  const details = <RequestDetails record={record} />;

  switch (pending.display) {
    case "sending-here":
      return (
        <Alert
          severity="info"
          role="status"
          icon={<CircularProgress size={20} aria-hidden />}
          aria-label="Stock change in progress"
        >
          <AlertTitle>Sending: {title}</AlertTitle>
          Waiting for the server&apos;s answer. You can close this window: the request is kept and
          its result is checked when you come back.
          {details}
        </Alert>
      );
    case "elsewhere":
      return (
        <Alert
          severity="info"
          role="status"
          icon={<CircularProgress size={20} aria-hidden />}
          aria-label="Stock change in another tab"
        >
          <AlertTitle>Being handled in another tab: {title}</AlertTitle>
          Another tab or window of yours is sending this request or checking it. The stock forms of
          this product stay locked here until it is finished; nothing needs to be done in this tab.
          {details}
        </Alert>
      );
    case "conflict":
      return (
        <Alert
          severity="error"
          role="alert"
          aria-label="Stock change needs review"
          action={
            <Button
              color="inherit"
              size="small"
              variant="outlined"
              onClick={onReview}
              disabled={!canAct}
            >
              Review and resolve
            </Button>
          }
        >
          <AlertTitle>Needs review: {title}</AlertTitle>
          The server did not process this request, because its request key already belongs to a
          different request. Whether the stock change you confirmed was recorded is not known. The
          stock forms of this product stay locked until you have checked the movement history.
          {details}
        </Alert>
      );
    default:
      return (
        <Alert
          severity="warning"
          role="alert"
          aria-label="Stock change not confirmed"
          action={
            <Button
              color="inherit"
              size="small"
              variant="outlined"
              onClick={onRetry}
              disabled={!canAct}
            >
              Send again
            </Button>
          }
        >
          <AlertTitle>Not confirmed yet: {title}</AlertTitle>
          {uncertainReason(record)} Send the same request again: if it was already saved, the server
          answers with the first result and records nothing twice. Until then the stock forms of
          this product stay locked, and the request cannot be changed.
          {details}
        </Alert>
      );
  }
}

/** The request exactly as stored, with its support reference. */
export function RequestDetails({
  record,
  showKey = false,
}: {
  record: PendingOperation;
  showKey?: boolean;
}) {
  const traceId = record.lastFailure?.traceId;
  return (
    <Box sx={{ mt: 1 }}>
      <SummaryList
        rows={[
          ...requestRows(record),
          ...(showKey
            ? [
                {
                  label: "Request key",
                  value: <span style={{ fontFamily: "monospace" }}>{record.key}</span>,
                },
                { label: "Confirmed at", value: formatDateTime(record.createdAtUtc) },
              ]
            : []),
        ]}
      />
      {traceId ? (
        <Typography variant="body2" sx={{ mt: 1 }}>
          Support reference: <span style={{ fontFamily: "monospace" }}>{traceId}</span>
        </Typography>
      ) : null}
    </Box>
  );
}
