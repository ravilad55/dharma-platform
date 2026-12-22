import ArrowBackIcon from "@mui/icons-material/ArrowBackOutlined";
import RefreshIcon from "@mui/icons-material/RefreshOutlined";
import Box from "@mui/material/Box";
import Button from "@mui/material/Button";
import Card from "@mui/material/Card";
import { Link, useLocation } from "react-router";

import { normalizeApiError } from "@/api/errors";
import { PageHeader } from "@/components/PageHeader";
import { EmptyState, ErrorState, TableSkeleton } from "@/components/StateViews";
import { formatDateTime } from "@/features/shops/format";

import { useOrderDetail } from "./hooks";
import { OrderActionPanel } from "./OrderActionPanel";
import { OrderSections } from "./OrderSections";
import { OrderStatusChip } from "./OrderStatusChip";
import type { OrderScope } from "./types";

/** Not there and not allowed look the same, so the page never tells that another shop's order exists. */
export function OrderUnavailable() {
  return (
    <Card>
      <EmptyState
        title="Order not available"
        message="This order does not exist, or your account has no access to it."
      />
    </Card>
  );
}

/** Returns to the list with the filters it was left with, if the order was opened from it. */
export function BackToOrders({ listPath }: { listPath: string }) {
  const state = useLocation().state as { from?: unknown } | null;
  const from = typeof state?.from === "string" && state.from.startsWith("?") ? state.from : "";
  return (
    <Button component={Link} to={`${listPath}${from}`} startIcon={<ArrowBackIcon />} sx={{ mb: 1 }}>
      Back to orders
    </Button>
  );
}

export function OrderDetailView({ scope, orderId }: { scope: OrderScope; orderId: string }) {
  const query = useOrderDetail(scope, orderId);
  const order = query.data;
  const { status } = normalizeApiError(query.error);
  // Access can end while the page is open; what it showed must not stay on the screen then.
  const isUnavailable = query.isError && (status === 403 || status === 404);

  if (isUnavailable || !order) {
    return (
      <>
        <PageHeader title="Order" />
        {isUnavailable ? (
          <OrderUnavailable />
        ) : (
          <Card>
            {query.isError ? (
              <ErrorState
                error={query.error}
                onRetry={() => void query.refetch({ cancelRefetch: false })}
              />
            ) : (
              <TableSkeleton label="Loading order" />
            )}
          </Card>
        )}
      </>
    );
  }

  return (
    <>
      <PageHeader
        title={`Order ${order.orderNumber}`}
        description={`Placed ${formatDateTime(order.createdAtUtc)} at ${order.shopName}`}
        actions={
          <Box sx={{ display: "flex", alignItems: "center", gap: 1 }}>
            <OrderStatusChip status={order.status} />
            <Button
              startIcon={<RefreshIcon />}
              disabled={query.isFetching}
              onClick={() => void query.refetch({ cancelRefetch: false })}
            >
              Refresh
            </Button>
          </Box>
        }
      />
      <OrderActionPanel scope={scope} order={order} isOutdated={query.isError} />
      <OrderSections scope={scope} order={order} />
    </>
  );
}
