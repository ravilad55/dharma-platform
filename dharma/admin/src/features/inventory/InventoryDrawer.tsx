import CloseIcon from "@mui/icons-material/Close";
import Alert from "@mui/material/Alert";
import Box from "@mui/material/Box";
import Button from "@mui/material/Button";
import Drawer from "@mui/material/Drawer";
import IconButton from "@mui/material/IconButton";
import LinearProgress from "@mui/material/LinearProgress";
import Stack from "@mui/material/Stack";
import Tab from "@mui/material/Tab";
import Tabs from "@mui/material/Tabs";
import Typography from "@mui/material/Typography";
import { useId, useState } from "react";

import { useAuth } from "@/features/auth/authContext";

import { getErrorCode, getErrorMessage } from "@/api/errors";
import { FormErrorAlert } from "@/components/FormErrorAlert";
import { ErrorState, TableSkeleton } from "@/components/StateViews";
import type { AdminProduct, ProductScope } from "@/features/catalog/types";

import { AdjustmentDialog } from "./AdjustmentDialog";
import { ArchivedRequests, ConflictReviewDialog } from "./ConflictReview";
import {
  formatQuantity,
  formatSignedQuantity,
  movementTypeLabel,
  reasonLabel,
  unitPlural,
} from "./format";
import { useInventoryDetail } from "./hooks";
import { InventoryOverview } from "./InventoryOverview";
import { MovementHistory } from "./MovementHistory";
import { OpeningStockDialog } from "./OpeningStockDialog";
import { PendingOperationNotice } from "./PendingOperationNotice";
import { ReceiptDialog } from "./ReceiptDialog";
import { StockCountDialog } from "./StockCountDialog";
import { type StockOperationOutcome, useStockOperation } from "./useStockOperation";
import { WriteOffDialog } from "./WriteOffDialog";

type InventoryTab = "overview" | "history";
type Feedback = { severity: "success" | "info" | "error"; message: string };

/** What the drawer says once an attempt is settled; null where the pending notice speaks instead. */
function feedbackOf(outcome: StockOperationOutcome): Feedback | null {
  switch (outcome.kind) {
    case "success":
      return { severity: "success", message: successMessage(outcome) };
    case "rejected": {
      const code = getErrorCode(outcome.error);
      return {
        severity:
          code === "inventory_already_configured" || code === "inventory_not_configured"
            ? "info"
            : "error",
        message: getErrorMessage(outcome.error),
      };
    }
    case "pending-exists":
      return {
        severity: "info",
        message:
          "Another request for this product is still open, possibly from another tab. It is shown above; nothing new was sent.",
      };
    case "changed":
      return {
        severity: "info",
        message: "This request was already settled in another tab. The stock was read again.",
      };
    case "stale":
      return {
        severity: "info",
        message:
          outcome.item.version === null
            ? "This product has no opening stock any more, so nothing was sent. The stock was read again."
            : "Opening stock was set in the meantime, for example in another tab, so nothing was sent. The stock was read again; record further deliveries as receipts.",
      };
    case "locked":
      return {
        severity: "info",
        message:
          "This product is being handled in another tab right now. Nothing was sent from here; wait until it is finished.",
      };
    case "unavailable":
      return { severity: "error", message: unsupportedMessage };
    case "archived":
      return {
        severity: "info",
        message:
          "The refused request was archived with its key and details (see Archived requests). The stock forms are unlocked.",
      };
    default:
      return null;
  }
}

/**
 * What the server recorded, in its own figures: the movement it returns and the stock after it. The unit is the one
 * the request was confirmed in.
 */
function successMessage({
  result,
  record,
}: Extract<StockOperationOutcome, { kind: "success" }>): string {
  const units = unitPlural(record.unit);
  const onHandNow = `On hand is now ${formatQuantity(result.onHand)} ${units}, ${formatQuantity(result.available)} available.`;
  const recorded = result.movements[0];
  switch (record.operation) {
    case "opening-stock":
      return `Opening stock set: ${formatQuantity(result.onHand)} ${units} on hand.`;
    case "receipts":
      return `Receipt recorded: +${formatQuantity(record.payload.quantity)} ${units}. On hand is now ${formatQuantity(result.onHand)} ${units}.`;
    case "adjustments": {
      const delta = recorded?.onHandDelta ?? record.payload.quantityChange;
      const reason = reasonLabel(recorded?.reason ?? record.payload.reason);
      return `Adjustment recorded: ${formatSignedQuantity(delta)} ${units} (${reason}). ${onHandNow}`;
    }
    case "write-offs": {
      const type = movementTypeLabel(recorded?.type ?? record.payload.type);
      const removed = -(recorded?.onHandDelta ?? -record.payload.quantity);
      const reason = reasonLabel(recorded?.reason ?? record.payload.reason);
      return `${type} recorded: ${formatQuantity(removed)} ${units} written off (${reason}). ${onHandNow}`;
    }
    case "stock-count": {
      const count = result.count;
      const counted = count?.countedQuantity ?? record.payload.countedQuantity;
      const reference = count ? ` Count record ${count.id}.` : "";
      const version = ` Stock version ${result.version}.`;
      if (count !== undefined && count.difference === 0) {
        return `Stock count recorded with no stock change: ${formatQuantity(counted)} ${units} counted, as expected. No movement was written and the stock version is unchanged.${reference}${version}`;
      }
      const difference =
        count !== undefined
          ? `${formatQuantity(count.expectedQuantity)} expected, ${formatQuantity(counted)} counted, difference ${formatSignedQuantity(count.difference)} ${units}.`
          : `${formatQuantity(counted)} ${units} counted.`;
      return `Stock count recorded: ${difference} ${onHandNow}${reference}${version}`;
    }
  }
}

const unsupportedMessage =
  "Stock changes are turned off in this browser: it cannot keep them safe between tabs (Web Locks or site storage is missing or blocked). Use a current browser with site storage allowed.";

/**
 * The stock of one product, opened from the product list of either role, with its opening stock and
 * receipts (Part 5.2), adjustments and write-offs (Part 5.3), and the physical stock count (Part 5.4). The scope chooses the administrators' or the shop owner's
 * endpoints; for an owner it is the shop the server listed as theirs.
 */
export function InventoryDrawer({
  scope,
  product,
  onClose,
}: {
  scope: ProductScope;
  product: Pick<AdminProduct, "id" | "name" | "sku" | "shopName">;
  onClose: () => void;
}) {
  const baseId = useId();
  const titleId = `${baseId}-title`;
  const [tab, setTab] = useState<InventoryTab>("overview");
  // The history keeps its filters and page when the user switches back to the overview.
  const [historyOpened, setHistoryOpened] = useState(false);
  const detail = useInventoryDetail(scope, product.id);
  const { user } = useAuth();
  const operation = useStockOperation(scope, product, detail.data?.item.shopId ?? null);
  const [dialog, setDialog] = useState<
    "opening-stock" | "receipt" | "adjustment" | "write-off" | "stock-count" | "conflict" | null
  >(null);
  const [feedback, setFeedback] = useState<Feedback | null>(null);
  const settle = (outcome: StockOperationOutcome) => {
    if (outcome.kind === "ignored") return;
    setDialog(null);
    setFeedback(feedbackOf(outcome));
  };
  const retry = async () => {
    setFeedback(null);
    settle(await operation.retry());
  };
  const item = detail.data?.item;
  const configured =
    item !== undefined &&
    item.stockStatus !== "not_configured" &&
    item.unit !== null &&
    item.onHand !== null;
  const tabId = (value: InventoryTab) => `${baseId}-tab-${value}`;
  const panelId = (value: InventoryTab) => `${baseId}-panel-${value}`;

  return (
    <Drawer
      anchor="right"
      open
      onClose={onClose}
      slotProps={{
        paper: {
          role: "dialog",
          "aria-modal": true,
          "aria-labelledby": titleId,
          sx: { width: { xs: "100%", md: 960 } },
        },
      }}
    >
      {detail.isFetching && detail.data ? (
        <LinearProgress aria-label="Refreshing stock details" />
      ) : null}
      <Stack spacing={2} sx={{ p: { xs: 2, sm: 3 } }}>
        <Box sx={{ display: "flex", alignItems: "flex-start", gap: 1 }}>
          <Box sx={{ flex: 1, minWidth: 0 }}>
            <Typography variant="h2" id={titleId} sx={{ overflowWrap: "anywhere" }}>
              Stock: {product.name}
            </Typography>
            <Typography variant="body2" color="text.secondary" sx={{ mt: 0.5 }}>
              SKU {product.sku}
              {scope.kind === "admin" ? ` · ${product.shopName}` : ""}
            </Typography>
          </Box>
          <IconButton aria-label="Close stock details" onClick={onClose} edge="end">
            <CloseIcon />
          </IconButton>
        </Box>

        {!operation.supported ? (
          <Alert severity="error" role="alert">
            {unsupportedMessage}
          </Alert>
        ) : null}
        {operation.pending ? (
          <PendingOperationNotice
            pending={operation.pending}
            canAct={operation.ready}
            onRetry={() => void retry()}
            onReview={() => {
              setFeedback(null);
              setDialog("conflict");
            }}
          />
        ) : null}
        <ArchivedRequests userId={user?.id ?? null} productId={product.id} />
        {feedback ? (
          <Alert
            severity={feedback.severity}
            role={feedback.severity === "error" ? "alert" : "status"}
            onClose={() => setFeedback(null)}
          >
            {feedback.message}
          </Alert>
        ) : null}

        <Tabs
          value={tab}
          onChange={(_, value: InventoryTab) => {
            setTab(value);
            if (value === "history") setHistoryOpened(true);
          }}
          aria-label="Stock details sections"
          sx={{ borderBottom: 1, borderColor: "divider" }}
        >
          <Tab
            value="overview"
            label="Overview"
            id={tabId("overview")}
            aria-controls={panelId("overview")}
          />
          <Tab
            value="history"
            label="Movement history"
            id={tabId("history")}
            aria-controls={panelId("history")}
          />
        </Tabs>

        <Box
          role="tabpanel"
          id={panelId("overview")}
          aria-labelledby={tabId("overview")}
          hidden={tab !== "overview"}
        >
          {tab === "overview" ? (
            detail.data ? (
              <>
                {detail.isRefetchError ? (
                  <FormErrorAlert error={detail.error} title="These details may be out of date." />
                ) : null}
                <StockActions
                  configured={configured}
                  locked={operation.pending !== null}
                  disabled={!operation.ready}
                  onOpeningStock={() => {
                    setFeedback(null);
                    setDialog("opening-stock");
                  }}
                  onReceipt={() => {
                    setFeedback(null);
                    setDialog("receipt");
                  }}
                  onAdjustment={() => {
                    setFeedback(null);
                    setDialog("adjustment");
                  }}
                  onWriteOff={() => {
                    setFeedback(null);
                    setDialog("write-off");
                  }}
                  onStockCount={() => {
                    setFeedback(null);
                    setDialog("stock-count");
                  }}
                />
                <InventoryOverview detail={detail.data} />
              </>
            ) : detail.isPending ? (
              <TableSkeleton label="Loading stock details" rows={4} />
            ) : (
              <ErrorState
                error={detail.error}
                onRetry={() => void detail.refetch()}
                title="Could not load the stock of this product"
              />
            )
          ) : null}
        </Box>

        <Box
          role="tabpanel"
          id={panelId("history")}
          aria-labelledby={tabId("history")}
          hidden={tab !== "history"}
        >
          {historyOpened ? (
            <MovementHistory
              scope={scope}
              productId={product.id}
              isConfigured={detail.data?.item.stockStatus !== "not_configured"}
            />
          ) : null}
        </Box>
      </Stack>

      {/* Kept open while the stock changes underneath, so that the dialog itself can explain the change. */}
      {dialog === "opening-stock" && item !== undefined ? (
        <OpeningStockDialog
          scope={scope}
          item={item}
          control={operation}
          onSettled={settle}
          onClose={() => setDialog(null)}
        />
      ) : null}
      {dialog === "receipt" && item !== undefined && item.unit !== null && item.onHand !== null ? (
        <ReceiptDialog
          scope={scope}
          item={{ ...item, unit: item.unit, onHand: item.onHand }}
          control={operation}
          onSettled={settle}
          onClose={() => setDialog(null)}
        />
      ) : null}
      {dialog === "adjustment" &&
      item !== undefined &&
      item.unit !== null &&
      item.onHand !== null ? (
        <AdjustmentDialog
          scope={scope}
          item={{ ...item, unit: item.unit, onHand: item.onHand }}
          control={operation}
          onSettled={settle}
          onClose={() => setDialog(null)}
        />
      ) : null}
      {dialog === "write-off" &&
      item !== undefined &&
      item.unit !== null &&
      item.onHand !== null ? (
        <WriteOffDialog
          scope={scope}
          item={{ ...item, unit: item.unit, onHand: item.onHand }}
          control={operation}
          onSettled={settle}
          onClose={() => setDialog(null)}
        />
      ) : null}
      {dialog === "stock-count" &&
      item !== undefined &&
      item.unit !== null &&
      item.onHand !== null ? (
        <StockCountDialog
          scope={scope}
          item={{ ...item, unit: item.unit, onHand: item.onHand }}
          control={operation}
          onSettled={settle}
          onClose={() => setDialog(null)}
        />
      ) : null}
      {dialog === "conflict" && operation.pending?.display === "conflict" ? (
        <ConflictReviewDialog
          scope={scope}
          pending={operation.pending}
          item={item}
          onResolve={operation.resolveConflict}
          onDone={settle}
          onClose={() => setDialog(null)}
        />
      ) : null}
    </Drawer>
  );
}

/**
 * The stock changes: opening stock while there is none (once); receipts, adjustments, write-offs and the physical
 * count after it. All
 * stay disabled while a change of this product, of any kind, waits for its outcome.
 */
function StockActions({
  configured,
  locked,
  disabled,
  onOpeningStock,
  onReceipt,
  onAdjustment,
  onWriteOff,
  onStockCount,
}: {
  configured: boolean;
  locked: boolean;
  /** Stock changes are not possible here at all (see the message above). */
  disabled: boolean;
  onOpeningStock: () => void;
  onReceipt: () => void;
  onAdjustment: () => void;
  onWriteOff: () => void;
  onStockCount: () => void;
}) {
  return (
    <Box sx={{ display: "flex", flexWrap: "wrap", alignItems: "center", gap: 1.5, mb: 2 }}>
      {configured ? (
        <>
          <Button variant="contained" onClick={onReceipt} disabled={locked || disabled}>
            Receive stock
          </Button>
          <Button variant="outlined" onClick={onAdjustment} disabled={locked || disabled}>
            Adjust stock
          </Button>
          <Button variant="outlined" onClick={onWriteOff} disabled={locked || disabled}>
            Write off stock
          </Button>
          <Button variant="outlined" onClick={onStockCount} disabled={locked || disabled}>
            Physical stock count
          </Button>
        </>
      ) : (
        <Button variant="contained" onClick={onOpeningStock} disabled={locked || disabled}>
          Set opening stock
        </Button>
      )}
      {locked ? (
        <Typography variant="body2" color="text.secondary">
          Locked until the open request above is settled.
        </Typography>
      ) : null}
    </Box>
  );
}
