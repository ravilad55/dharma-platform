import ExpandMoreIcon from "@mui/icons-material/ExpandMore";
import Accordion from "@mui/material/Accordion";
import AccordionDetails from "@mui/material/AccordionDetails";
import AccordionSummary from "@mui/material/AccordionSummary";
import Alert from "@mui/material/Alert";
import Box from "@mui/material/Box";
import Button from "@mui/material/Button";
import Checkbox from "@mui/material/Checkbox";
import CircularProgress from "@mui/material/CircularProgress";
import Dialog from "@mui/material/Dialog";
import DialogActions from "@mui/material/DialogActions";
import DialogContent from "@mui/material/DialogContent";
import DialogTitle from "@mui/material/DialogTitle";
import FormControlLabel from "@mui/material/FormControlLabel";
import Stack from "@mui/material/Stack";
import Typography from "@mui/material/Typography";
import { useQueryClient } from "@tanstack/react-query";
import { useEffect, useId, useMemo, useState } from "react";

import { ErrorState, TableSkeleton } from "@/components/StateViews";
import type { ProductScope } from "@/features/catalog/types";

import {
  formatDateTime,
  formatQuantity,
  formatSignedQuantity,
  movementTypeLabel,
  reasonLabel,
  unitPlural,
} from "./format";
import { useInventoryMovements } from "./hooks";
import {
  type ArchivedOperation,
  type PendingOperation,
  useArchivedOperations,
} from "./pendingOperations";
import { RequestDetails } from "./PendingOperationNotice";
import type { InventoryItem, KnownMovementType, MovementQuery } from "./types";
import {
  type PendingState,
  refreshInventory,
  type StockOperationOutcome,
} from "./useStockOperation";

/** The ledger entries a request of this kind writes: a write-off is recorded as damage or wastage. */
function movementTypeOf(record: PendingOperation): KnownMovementType {
  switch (record.operation) {
    case "opening-stock":
      return "opening_stock";
    case "receipts":
      return "receipt";
    case "adjustments":
      return "adjustment";
    case "write-offs":
      return record.payload.type;
    case "stock-count":
      // A count with a difference is recorded as an adjustment with the reason `stock_count`; one without writes none.
      return "adjustment";
  }
}

const movementHeadings: Record<KnownMovementType, string> = {
  opening_stock: "opening stock",
  receipt: "receipts",
  adjustment: "adjustments",
  damage: "damage write-offs",
  wastage: "wastage write-offs",
  // No request of this portal writes these three; the map names every type so that none is forgotten.
  reserved: "reservations",
  released: "releases",
  dispatched: "dispatches",
};

/**
 * Review of a request the server refused with `409 idempotency_conflict`. That answer says only that the key
 * belongs to another request; whether the confirmed change was recorded is not known. So the stock and the
 * matching movements are read again and shown next to the original request, and only after the user states
 * that they checked them is the request archived (key, body and support reference kept) and the product's
 * forms unlocked. No new key is created here.
 */
export function ConflictReviewDialog({
  scope,
  pending,
  item,
  onResolve,
  onDone,
  onClose,
}: {
  scope: ProductScope;
  pending: PendingState;
  item: InventoryItem | undefined;
  onResolve: () => Promise<StockOperationOutcome>;
  onDone: (outcome: Extract<StockOperationOutcome, { kind: "archived" }>) => void;
  onClose: () => void;
}) {
  const titleId = useId();
  const queryClient = useQueryClient();
  const { record } = pending.view;
  const [checked, setChecked] = useState(false);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<string | null>(null);
  const movementType = movementTypeOf(record);
  const query = useMemo<MovementQuery>(
    () => ({ page: 1, pageSize: 10, types: [movementType] }),
    [movementType],
  );
  const movements = useInventoryMovements(scope, record.productId, query);
  const units = unitPlural(item?.unit ?? record.unit);
  const isCount = record.operation === "stock-count";

  // The figures must be current: read the stock and the history again when the review opens.
  useEffect(() => {
    void refreshInventory(queryClient, record.productId);
  }, [queryClient, record.productId]);

  const resolve = async () => {
    setBusy(true);
    setProblem(null);
    const outcome = await onResolve();
    setBusy(false);
    if (outcome.kind === "archived") {
      onDone(outcome);
      return;
    }
    setProblem(
      outcome.kind === "locked"
        ? "This product is being handled in another tab right now. Nothing was archived; try again when it is finished."
        : outcome.kind === "changed"
          ? "This request was already resolved in another tab. Nothing was archived here."
          : "The request could not be archived in this browser, so it was kept as it is. Free some site storage and try again.",
    );
  };

  const historyReady = movements.isSuccess && !movements.isFetching;

  return (
    <Dialog
      open
      onClose={() => (busy ? undefined : onClose())}
      aria-labelledby={titleId}
      fullWidth
      maxWidth="md"
    >
      <DialogTitle id={titleId}>Review refused request</DialogTitle>
      <DialogContent>
        <Stack spacing={2}>
          <Alert severity="warning" role="note">
            The server did not process this request, because its request key already belongs to a
            different request. That does not show whether the change you confirmed was recorded:
            check the movement history below before entering anything again.
          </Alert>
          {isCount ? (
            <Alert severity="info" role="note" aria-label="About stock counts">
              A stock count that found no difference changes no stock and writes no movement, so a
              missing stock-count adjustment below does not show that this count failed or was not
              recorded. A count with a difference appears as an adjustment marked &quot;Stock
              count&quot;. Compare the current stock with your count before counting again.
            </Alert>
          ) : null}
          {problem ? (
            <Alert severity="error" role="alert">
              {problem}
            </Alert>
          ) : null}

          <Box component="section" aria-label="Original request">
            <Typography variant="subtitle2" component="h3">
              Original request
            </Typography>
            <RequestDetails record={record} showKey />
          </Box>

          <Box component="section" aria-label="Current stock">
            <Typography variant="subtitle2" component="h3">
              Current stock
            </Typography>
            <Typography variant="body2">
              {item === undefined
                ? "Loading…"
                : item.onHand === null
                  ? "No opening stock is set."
                  : `${formatQuantity(item.onHand)} ${units} on hand, ${formatQuantity(item.reserved ?? 0)} reserved for orders, ${formatQuantity(item.available ?? item.onHand)} available (version ${item.version ?? "none"}).`}
            </Typography>
          </Box>

          <Box component="section" aria-label="Matching movements">
            <Typography variant="subtitle2" component="h3" sx={{ mb: 1 }}>
              Latest {movementHeadings[movementType]} in the movement history
            </Typography>
            {isCount ? (
              <Typography variant="body2" color="text.secondary" sx={{ mb: 1 }}>
                Adjustments recorded by a stock count are marked &quot;Stock count adjustment&quot;;
                the others are ordinary adjustments.
              </Typography>
            ) : null}
            {movements.data ? (
              movements.data.items.length === 0 ? (
                <Typography variant="body2">None recorded.</Typography>
              ) : (
                <Box component="ul" sx={{ m: 0, pl: 2.5 }}>
                  {movements.data.items.map((movement) => (
                    <Typography component="li" variant="body2" key={movement.id}>
                      #{movement.number} · {formatDateTime(movement.occurredAtUtc)} ·{" "}
                      {isCount && movement.type === "adjustment" ? (
                        movement.reason === "stock_count" ? (
                          <strong>Stock count adjustment</strong>
                        ) : (
                          "Ordinary adjustment"
                        )
                      ) : (
                        movementTypeLabel(movement.type)
                      )}{" "}
                      {formatSignedQuantity(movement.onHandDelta)} {units} · on hand after{" "}
                      {formatQuantity(movement.onHandAfter)}
                      {movement.reason ? ` · ${reasonLabel(movement.reason)}` : ""}
                      {movement.referenceNumber ? ` · bill ${movement.referenceNumber}` : ""}
                      {movement.note ? ` · note: ${movement.note}` : ""}
                    </Typography>
                  ))}
                </Box>
              )
            ) : movements.isPending ? (
              <TableSkeleton label="Loading movement history" rows={3} />
            ) : (
              <ErrorState
                error={movements.error}
                onRetry={() => void movements.refetch()}
                title="Could not load the movement history"
              />
            )}
          </Box>

          <FormControlLabel
            control={
              <Checkbox
                checked={checked}
                onChange={(event) => setChecked(event.target.checked)}
                disabled={busy}
              />
            }
            label="I have checked the movement history. I understand that this request may or may not have been recorded, and that entering it again may record it twice."
          />
          <Typography variant="body2" color="text.secondary">
            The request is archived in this browser with its key, details and support reference, and
            stays listed under &quot;Archived requests&quot;. Then the stock forms of this product
            are unlocked; a new request gets a new key only when you confirm it.
          </Typography>
        </Stack>
      </DialogContent>
      <DialogActions sx={{ px: 3, pb: 2 }}>
        <Button onClick={onClose} disabled={busy}>
          Cancel
        </Button>
        <Button
          variant="contained"
          onClick={() => void resolve()}
          disabled={!checked || !historyReady || busy}
          startIcon={busy ? <CircularProgress size={16} color="inherit" /> : undefined}
        >
          Archive request and unlock
        </Button>
      </DialogActions>
    </Dialog>
  );
}

function reasonText(entry: ArchivedOperation): string {
  return entry.reason === "conflict-reviewed"
    ? "Refused by the server (key conflict), reviewed and archived"
    : "Unreadable saved data, kept as it was";
}

/** Requests of this product archived in this browser. They are never deleted by the portal. */
export function ArchivedRequests({
  userId,
  productId,
}: {
  userId: string | null;
  productId: string;
}) {
  const entries = useArchivedOperations(userId, productId);
  if (entries.length === 0) return null;
  return (
    <Accordion disableGutters variant="outlined">
      <AccordionSummary expandIcon={<ExpandMoreIcon />}>
        <Typography variant="body2">Archived requests ({entries.length})</Typography>
      </AccordionSummary>
      <AccordionDetails>
        <Stack spacing={2}>
          {entries.map((entry) => (
            <Box key={entry.storageKey}>
              <Typography variant="body2" sx={{ fontWeight: 600 }}>
                {reasonText(entry)} · {formatDateTime(entry.archivedAtUtc)}
              </Typography>
              {entry.record ? <RequestDetails record={entry.record} showKey /> : null}
            </Box>
          ))}
        </Stack>
      </AccordionDetails>
    </Accordion>
  );
}
