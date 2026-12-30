import RefreshIcon from "@mui/icons-material/RefreshOutlined";
import Alert from "@mui/material/Alert";
import Box from "@mui/material/Box";
import Button from "@mui/material/Button";
import Card from "@mui/material/Card";
import CircularProgress from "@mui/material/CircularProgress";
import Typography from "@mui/material/Typography";
import { type ReactNode, useState } from "react";

import { normalizeApiError } from "@/api/errors";
import { PageBreadcrumbs } from "@/components/PageBreadcrumbs";
import { PageHeader } from "@/components/PageHeader";
import { EmptyState, ErrorState, TableSkeleton } from "@/components/StateViews";
import { formatDateTime } from "@/features/shops/format";

import { bringIntoView } from "../bringIntoView";
import { useFoodChange } from "../hooks";
import { formatPaise } from "../menu/money";
import { Facts, Section } from "../Section";
import { useNotice } from "../useNotice";
import { foodOrderApi } from "./api";
import { useFoodOrder } from "./hooks";
import {
  actorLabels,
  endReasonLabel,
  fulfilmentLabels,
  paymentText,
  statusText,
  stepDone,
  stepLabels,
} from "./labels";
import { type Clock, FoodOrderStatusChip, OutdatedNotice, TimeLeft } from "./OrderParts";
import { OrderStepDialog } from "./OrderStepDialogs";
import { isDialogStep, stepFailure } from "./rules";
import type { FoodOrder, FoodOrderAddress, FoodOrderStep } from "./types";

function addressText(address: FoodOrderAddress): string {
  return [
    address.line1,
    address.line2,
    `${address.city}, ${address.state} ${address.postalCode}`,
    address.country,
  ]
    .filter(Boolean)
    .join("\n");
}

/** What the caller may do with the order now, as the server said. */
function OrderActions({
  order,
  isOutdated,
  notify,
}: {
  order: FoodOrder;
  isOutdated: boolean;
  notify: (message?: string) => void;
}) {
  const [dialog, setDialog] = useState<{ order: FoodOrder; step: FoodOrderStep } | null>(null);
  const change = useFoodChange((step: FoodOrderStep) => foodOrderApi.step(order, step));
  const choose = (step: FoodOrderStep) => {
    change.reset();
    if (isDialogStep(step)) setDialog({ order, step });
    else {
      change.mutate(step, {
        onSuccess: () => notify(`Order ${order.reference} ${stepDone[step]}.`),
      });
    }
  };
  return (
    <>
      {change.error ? (
        <Alert ref={bringIntoView} severity="error" sx={{ mb: 2 }}>
          {stepFailure(change.error)}
        </Alert>
      ) : null}
      {order.steps.length ? (
        <Card
          component="section"
          aria-label="Next steps"
          sx={{ p: 2, mb: 2, display: "flex", flexWrap: "wrap", gap: 1.5 }}
        >
          {order.steps.map((step) => {
            const ends = step === "reject" || step === "cancel";
            const isRunning = change.isPending && change.variables === step;
            return (
              <Button
                key={step}
                size="large"
                variant={ends ? "outlined" : "contained"}
                color={ends ? "error" : "primary"}
                disabled={change.isPending || isOutdated}
                startIcon={isRunning ? <CircularProgress size={16} color="inherit" /> : undefined}
                onClick={() => choose(step)}
              >
                {stepLabels[step]}
              </Button>
            );
          })}
        </Card>
      ) : null}
      {dialog && isDialogStep(dialog.step) ? (
        <OrderStepDialog
          order={dialog.order}
          step={dialog.step}
          onClose={(message) => {
            setDialog(null);
            notify(message);
          }}
        />
      ) : null}
    </>
  );
}

function Dishes({ order }: { order: FoodOrder }) {
  return (
    <Box component="ul" aria-label="Dishes" sx={{ m: 0, p: 0, listStyle: "none" }}>
      {order.items.map((line, index) => (
        <Box
          component="li"
          key={index}
          sx={{ display: "flex", gap: 2, py: 1, borderTop: index ? 1 : 0, borderColor: "divider" }}
        >
          <Box sx={{ flex: 1, minWidth: 0, overflowWrap: "anywhere" }}>
            <Typography sx={{ fontWeight: 600 }}>
              {line.quantity} × {line.name}
              {line.sizeName ? ` (${line.sizeName})` : ""}
            </Typography>
            {line.addOns.map((addOn) => (
              <Typography key={`${addOn.groupName} ${addOn.name}`} variant="body2">
                {addOn.groupName}: {addOn.name}
              </Typography>
            ))}
            {line.unitPriceMinor !== null && line.quantity > 1 ? (
              <Typography variant="body2" color="text.secondary">
                {formatPaise(line.unitPriceMinor)} each
              </Typography>
            ) : null}
          </Box>
          {line.lineTotalMinor !== null ? (
            <Typography sx={{ whiteSpace: "nowrap" }}>
              {formatPaise(line.lineTotalMinor)}
            </Typography>
          ) : null}
        </Box>
      ))}
    </Box>
  );
}

function History({ order }: { order: FoodOrder }) {
  return (
    <Box component="ol" aria-label="What has happened" sx={{ m: 0, p: 0, listStyle: "none" }}>
      {order.events.map((event, index) => (
        <Box
          component="li"
          key={index}
          sx={{ borderLeft: 2, borderColor: "secondary.main", pl: 2, pb: 1.5 }}
        >
          <Typography sx={{ fontWeight: 600 }}>
            {event.status === "placed" ? "Received" : statusText(event.status)}
          </Typography>
          <Typography variant="body2" color="text.secondary">
            {formatDateTime(event.at)} · {actorLabels[event.actor] ?? event.actor}
            {event.reason ? ` · ${endReasonLabel(event.reason)}` : ""}
          </Typography>
          {event.actorUserId ? (
            <Typography variant="body2" color="text.secondary" sx={{ overflowWrap: "anywhere" }}>
              Account {event.actorUserId}
            </Typography>
          ) : null}
          {event.note ? (
            <Typography variant="body2" sx={{ whiteSpace: "pre-line", overflowWrap: "anywhere" }}>
              Note: {event.note}
            </Typography>
          ) : null}
        </Box>
      ))}
    </Box>
  );
}

function OrderBody({ order, clock }: { order: FoodOrder; clock: Clock }) {
  const { customer, payment } = order;
  return (
    <>
      {order.acceptBefore ? (
        <Alert severity="warning" role="note" sx={{ mb: 2 }}>
          Waiting for an answer until {formatDateTime(order.acceptBefore)}.{" "}
          <TimeLeft until={order.acceptBefore} clock={clock} />
        </Alert>
      ) : null}
      <Section title="Dishes">
        <Dishes order={order} />
      </Section>
      {payment ? (
        <Section title="Payment">
          {payment.inReview ? (
            <Alert severity="warning" role="note" sx={{ mb: 2 }}>
              Dharma is looking at this payment.
            </Alert>
          ) : null}
          <Facts
            items={[
              ["Payment", paymentText(payment.method, payment.status, order.fulfilment)],
              ["Dishes", formatPaise(payment.itemsMinor)],
              ...(order.fulfilment === "delivery"
                ? [["Delivery fee", formatPaise(payment.deliveryFeeMinor)] as [string, ReactNode]]
                : []),
              ...(payment.taxes.addedMinor
                ? [["Taxes", formatPaise(payment.taxes.addedMinor)] as [string, ReactNode]]
                : []),
              ["Total", <strong key="total">{formatPaise(payment.totalMinor)}</strong>],
            ]}
          />
        </Section>
      ) : null}
      {/* Kitchen staff see neither the payment nor the customer. */}
      {payment ? (
        <Section title={order.fulfilment === "delivery" ? "Customer and delivery" : "Customer"}>
          {customer ? (
            <Facts
              items={[
                ["Name", customer.name],
                ["Phone", customer.phone],
                ...(customer.address
                  ? [["Address", addressText(customer.address)] as [string, ReactNode]]
                  : []),
              ]}
            />
          ) : (
            <Typography color="text.secondary">
              Customer details are hidden 24 hours after the end of an order.
            </Typography>
          )}
        </Section>
      ) : null}
      {order.fulfilment === "takeaway" && order.collectionInstructions ? (
        <Section title="What the customer was told about picking up">
          <Typography sx={{ whiteSpace: "pre-line", overflowWrap: "anywhere" }}>
            {order.collectionInstructions}
          </Typography>
        </Section>
      ) : null}
      <Section title="History">
        <History order={order} />
      </Section>
    </>
  );
}

/** One order. `outletId` null is the view of administrators, who only look. */
export function OrderDetail({
  orderId,
  outletId,
  listPath,
  extra,
}: {
  orderId: string;
  outletId: string | null;
  listPath: string;
  extra?: (order: FoodOrder) => ReactNode;
}) {
  const query = useFoodOrder(orderId, outletId);
  const { notice, notify } = useNotice();
  const status = normalizeApiError(query.error).status;
  const isGone = status === 403 || status === 404;
  const order = isGone ? undefined : query.data;
  const parents = [{ label: "Orders", to: listPath }];

  if (!order) {
    return (
      <>
        <PageBreadcrumbs parents={parents} current="Order" />
        {query.isPending ? (
          <TableSkeleton label="Loading the order" />
        ) : isGone ? (
          <EmptyState
            title="Order not available"
            message="It does not exist, or you have no access to it."
          />
        ) : (
          <ErrorState
            title="Could not load this order"
            error={query.error}
            onRetry={() => void query.refetch()}
          />
        )}
      </>
    );
  }
  return (
    <>
      <PageBreadcrumbs parents={parents} current={order.reference} />
      <PageHeader
        title={`Order ${order.reference}`}
        description={`${order.outletName} · ${fulfilmentLabels[order.fulfilment]} · received ${formatDateTime(order.receivedAt)}`}
        actions={
          <Button
            startIcon={<RefreshIcon />}
            disabled={query.isFetching}
            onClick={() => void query.refetch({ cancelRefetch: false })}
          >
            Refresh
          </Button>
        }
      />
      {/* Announced when it changes, also if somebody else or the time has changed it. */}
      <Box role="status" sx={{ mb: 2 }}>
        <FoodOrderStatusChip status={order.status} />
        {order.endReason ? (
          <Typography component="span" sx={{ ml: 1 }}>
            {endReasonLabel(order.endReason)}
          </Typography>
        ) : null}
      </Box>
      {extra?.(order)}
      <OutdatedNotice query={query} />
      {outletId === null ? null : (
        <OrderActions order={order} isOutdated={query.isError} notify={notify} />
      )}
      <OrderBody order={order} clock={{ asOf: order.asOf, receivedAt: query.dataUpdatedAt }} />
      {notice}
    </>
  );
}
