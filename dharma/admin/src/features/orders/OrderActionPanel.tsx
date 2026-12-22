import Alert from "@mui/material/Alert";
import Box from "@mui/material/Box";
import Button from "@mui/material/Button";
import Card from "@mui/material/Card";
import CircularProgress from "@mui/material/CircularProgress";
import Typography from "@mui/material/Typography";
import { useCallback, useRef, useState } from "react";

import { getErrorMessage } from "@/api/errors";
import { ConfirmDialog } from "@/components/ConfirmDialog";
import { formatDateTime } from "@/features/shops/format";

import { CancelOrderDialog } from "./CancelOrderDialog";
import { actionLabels, statusLabel } from "./format";
import { actionsFor } from "./rules";
import { type OrderActionName, type OrderDetail, type OrderScope, OrderStatus } from "./types";
import { useNow } from "./useNow";
import { type ActionFeedback, useOrderActions } from "./useOrderActions";

function describe(feedback: ActionFeedback): {
  severity: "success" | "info" | "warning" | "error";
  text: string;
} {
  switch (feedback.kind) {
    case "done":
      return feedback.alreadyDone
        ? {
            severity: "info",
            text: `The order was already in status ${statusLabel(feedback.status)}. Nothing was changed.`,
          }
        : {
            severity: "success",
            text: `The order is now in status ${statusLabel(feedback.status)}.`,
          };
    case "not-saved":
      return {
        severity: "warning",
        text: `The server did not say whether "${actionLabels[feedback.action]}" worked. The order was read again and is still in status ${statusLabel(feedback.status)}, so it has not been recorded so far. You can choose it again; it cannot be carried out twice.`,
      };
    case "changed":
      return {
        severity: "warning",
        text: `The server did not say whether "${actionLabels[feedback.action]}" worked. The order was read again and is now in status ${statusLabel(feedback.status)}. Look at it before you go on.`,
      };
    case "unchecked":
      return {
        severity: "warning",
        text: `It is not known whether "${actionLabels[feedback.action]}" worked, and the order could not be read again.`,
      };
    case "refused":
      return {
        severity: "error",
        text: `"${actionLabels[feedback.action]}" was not carried out. ${getErrorMessage(feedback.error)}`,
      };
  }
}

/** The actions the order's status allows, and what became of the last one. */
export function OrderActionPanel({
  scope,
  order,
  isOutdated,
}: {
  scope: OrderScope;
  order: OrderDetail;
  /** The last reading of the order failed, so what is shown may no longer be true. */
  isOutdated: boolean;
}) {
  const { run, check, pending, feedback, dismissFeedback, mustReload } = useOrderActions(
    scope,
    order.id,
  );
  const [dialog, setDialog] = useState<"dispatch" | "deliver" | "cancel" | null>(null);
  const resultRef = useRef<HTMLDivElement>(null);
  /** The button used is gone or disabled by now, so keyboard and screen reader users continue at the result. */
  const showResult = useCallback((element: HTMLDivElement | null) => {
    resultRef.current = element;
    element?.focus();
  }, []);
  const hasNewResult = useRef(false);
  const now = useNow();
  const isBlocked = mustReload || isOutdated;
  const actions = actionsFor(order.status);
  const message = feedback && describe(feedback);
  const isLate =
    order.status === OrderStatus.Pending &&
    order.confirmBeforeUtc !== null &&
    new Date(order.confirmBeforeUtc).getTime() <= now;

  const choose = (action: OrderActionName) => {
    if (action === "dispatch" || action === "deliver" || action === "cancel") setDialog(action);
    else void run(order, action);
  };
  /** For the dialogs without a form. The dialog closes when the outcome is on the page, whatever it is. */
  const runFromDialog = (action: OrderActionName) =>
    void run(order, action).then((result) => {
      if (result.kind !== "finished") return;
      hasNewResult.current = true;
      setDialog(null);
    });
  /** An open dialog holds the focus, so the result can only receive it afterwards. */
  const focusResult = () => {
    if (hasNewResult.current) resultRef.current?.focus();
    hasNewResult.current = false;
  };

  return (
    <Card component="section" aria-label="Order actions" sx={{ p: 2, mb: 2 }}>
      {message ? (
        <Alert
          key={message.text}
          ref={showResult}
          tabIndex={-1}
          severity={message.severity}
          role={message.severity === "error" || message.severity === "warning" ? "alert" : "status"}
          onClose={isBlocked ? undefined : dismissFeedback}
          sx={{ mb: 2 }}
        >
          {message.text}
        </Alert>
      ) : null}
      {isBlocked ? (
        <Alert
          severity="warning"
          sx={{ mb: 2 }}
          action={
            <Button
              color="inherit"
              size="small"
              disabled={pending !== null}
              onClick={() => void check()}
            >
              Check again
            </Button>
          }
        >
          This page may be out of date. Read the order again before you change it.
        </Alert>
      ) : null}
      {isLate && !isBlocked ? (
        <Alert severity="warning" role="note" sx={{ mb: 2 }}>
          The time to confirm this order ended on {formatDateTime(order.confirmBeforeUtc ?? "")}.
          The server no longer confirms it and cancels it instead.
        </Alert>
      ) : null}
      {actions.length === 0 ? (
        <Typography color="text.secondary">
          No action is available for an order in status {statusLabel(order.status)}.
        </Typography>
      ) : (
        <Box sx={{ display: "flex", flexWrap: "wrap", gap: 1.5 }}>
          {actions.map((action) => (
            <Button
              key={action}
              variant={action === "cancel" ? "outlined" : "contained"}
              color={action === "cancel" ? "error" : "primary"}
              disabled={pending !== null || isBlocked}
              startIcon={
                pending === action ? <CircularProgress size={16} color="inherit" /> : undefined
              }
              onClick={() => choose(action)}
            >
              {actionLabels[action]}
            </Button>
          ))}
        </Box>
      )}
      {/* Announces progress; the buttons only look different. */}
      <Box role="status" sx={{ mt: pending ? 1 : 0, color: "text.secondary", typography: "body2" }}>
        {pending === "check"
          ? "Reading the order…"
          : pending
            ? `${actionLabels[pending]}: waiting for the server…`
            : ""}
      </Box>

      <ConfirmDialog
        open={dialog === "dispatch"}
        title={`Dispatch order ${order.orderNumber}?`}
        description="Dispatching takes its units out of stock. A dispatched order can no longer be cancelled here."
        confirmLabel="Dispatch order"
        cancelLabel="Not yet"
        pending={pending !== null}
        onConfirm={() => runFromDialog("dispatch")}
        onClose={() => setDialog(null)}
        onClosed={focusResult}
      />
      <ConfirmDialog
        // Somebody else may complete the order while the question is open.
        open={dialog === "deliver" && actions.includes("deliver")}
        title="Confirm order delivery"
        description={
          <>
            <Typography sx={{ fontWeight: 600, color: "text.primary", mb: 1 }}>
              Order {order.orderNumber}, {order.shopName}
            </Typography>
            Are you sure this order has been physically handed over to the customer? Once marked as
            Delivered, this action cannot be reversed.
          </>
        }
        confirmLabel="Confirm Delivery"
        cancelLabel="Go Back"
        focusCancel
        pending={pending !== null}
        onConfirm={() => runFromDialog("deliver")}
        onClose={() => setDialog(null)}
        onClosed={focusResult}
      />
      {dialog === "cancel" ? (
        <CancelOrderDialog
          orderNumber={order.orderNumber}
          pending={pending !== null}
          onCancelOrder={(input) => run(order, "cancel", input)}
          onClose={() => setDialog(null)}
        />
      ) : null}
    </Card>
  );
}
