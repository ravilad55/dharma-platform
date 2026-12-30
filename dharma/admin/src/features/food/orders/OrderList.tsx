import RefreshIcon from "@mui/icons-material/RefreshOutlined";
import Box from "@mui/material/Box";
import Button from "@mui/material/Button";
import Card from "@mui/material/Card";
import Chip from "@mui/material/Chip";
import LinearProgress from "@mui/material/LinearProgress";
import MuiLink from "@mui/material/Link";
import TablePagination from "@mui/material/TablePagination";
import Typography from "@mui/material/Typography";
import { type ReactNode, useEffect } from "react";
import { Link, useSearchParams } from "react-router";

import { normalizeApiError } from "@/api/errors";
import { EmptyState, ErrorState, TableSkeleton } from "@/components/StateViews";
import { formatDateTime } from "@/features/shops/format";

import { formatPaise } from "../menu/money";
import {
  emptyFilters,
  type FoodOrderFilterValues,
  type FoodOrderListState,
  pageSizes,
  readListState,
  toListQuery,
  writeListState,
} from "./filters";
import { useFoodOrders } from "./hooks";
import { endReasonLabel, fulfilmentLabels, paymentText } from "./labels";
import { OrderFilters, type OutletChoice } from "./OrderFilters";
import { type Clock, FoodOrderStatusChip, OutdatedNotice, TimeLeft } from "./OrderParts";
import { orderViews, statusesOf } from "./rules";
import type { FoodOrderScope, FoodOrderSummary } from "./types";

function OrderCard({
  order,
  to,
  from,
  clock,
}: {
  order: FoodOrderSummary;
  to: string;
  from: string;
  clock: Clock;
}) {
  const facts: [label: string, value: ReactNode][] = [
    ["Received", formatDateTime(order.receivedAt)],
    ["Outlet", order.outletName],
    ["Customer", order.customerName],
    ["Items", order.itemCount],
    [
      "Payment",
      order.paymentMethod && order.paymentStatus
        ? paymentText(order.paymentMethod, order.paymentStatus, order.fulfilment)
        : null,
    ],
    ["Total", order.totalMinor === null ? null : formatPaise(order.totalMinor)],
    ["Reason", order.endReason ? endReasonLabel(order.endReason) : null],
  ];
  return (
    <Card
      component="li"
      aria-label={`Order ${order.reference}`}
      sx={{ p: 2, display: "flex", flexDirection: "column", gap: 1.5, minWidth: 0 }}
    >
      <Box sx={{ display: "flex", flexWrap: "wrap", gap: 1, alignItems: "center" }}>
        <MuiLink
          component={Link}
          to={to}
          state={{ from }}
          sx={{ fontWeight: 700, flex: "1 1 auto", overflowWrap: "anywhere" }}
        >
          {order.reference}
        </MuiLink>
        <FoodOrderStatusChip status={order.status} />
      </Box>
      <Box sx={{ display: "flex", flexWrap: "wrap", gap: 1, alignItems: "center" }}>
        <Chip size="small" variant="outlined" label={fulfilmentLabels[order.fulfilment]} />
        {order.paymentInReview ? (
          <Chip size="small" color="warning" label="Payment in review" />
        ) : null}
        {order.acceptBefore ? <TimeLeft until={order.acceptBefore} clock={clock} /> : null}
      </Box>
      <Box
        component="dl"
        sx={{ m: 0, display: "grid", gridTemplateColumns: "88px 1fr", rowGap: 0.5 }}
      >
        {facts
          .filter(([, value]) => value !== null)
          .map(([label, value]) => (
            <Box key={label} sx={{ display: "contents" }}>
              <Typography component="dt" variant="body2" color="text.secondary">
                {label}
              </Typography>
              <Typography
                component="dd"
                variant="body2"
                sx={{ m: 0, overflowWrap: "anywhere", fontWeight: label === "Total" ? 700 : 400 }}
              >
                {value}
              </Typography>
            </Box>
          ))}
      </Box>
    </Card>
  );
}

/** The orders of a business, or of all businesses for administrators. The page address holds its state. */
export function OrderList({
  scope,
  outlets,
  showPayment,
  pathOf,
}: {
  scope: FoodOrderScope;
  /** To choose from. Without them there is no such filter. */
  outlets?: OutletChoice[];
  /** Kitchen staff do not see how an order is paid. */
  showPayment: boolean;
  pathOf: (order: FoodOrderSummary) => string;
}) {
  const [params, setParams] = useSearchParams();
  const read = readListState(params);
  const state = showPayment ? read : { ...read, paymentMethod: "" };
  const orders = useFoodOrders(scope, toListQuery(state));
  const page = orders.data;

  const change = (changes: Partial<FoodOrderListState>, replace = false) => {
    const next = writeListState(params, { ...state, page: 1, ...changes });
    if (next.toString() !== params.toString()) setParams(next, { replace });
  };

  // Orders leave a state while somebody reads its last page.
  const lastPage = Math.max(1, Math.ceil((page?.totalCount ?? 0) / state.pageSize));
  const beyondLast = orders.isSuccess && !orders.isPlaceholderData && state.page > lastPage;
  useEffect(() => {
    if (beyondLast) change({ page: lastPage }, true);
  });

  const isFiltered = (Object.keys(emptyFilters) as (keyof FoodOrderFilterValues)[]).some(
    (field) => state[field] !== "",
  );
  // Whoever has lost the access must not go on reading what was on the screen.
  const isRefused = [401, 403, 404].includes(normalizeApiError(orders.error).status ?? 0);
  const countOf = (view: (typeof orderViews)[number]["value"]) =>
    statusesOf(view).reduce((sum, status) => sum + (page?.counts[status] ?? 0), 0);

  return (
    <>
      <OrderFilters
        values={state}
        outlets={outlets}
        showPayment={showPayment}
        onApply={(values) => change(values)}
      />
      <Box
        role="group"
        aria-label="State of the orders"
        sx={{ display: "flex", flexWrap: "wrap", gap: 1, mb: 2 }}
      >
        {orderViews.map(({ value, label }) => (
          <Chip
            key={value}
            component="button"
            type="button"
            clickable
            aria-pressed={state.view === value}
            color={state.view === value ? "primary" : "default"}
            variant={state.view === value ? "filled" : "outlined"}
            label={page && !isRefused ? `${label} (${countOf(value)})` : label}
            onClick={() => change({ view: value })}
          />
        ))}
        <Button
          size="small"
          startIcon={<RefreshIcon />}
          disabled={orders.isFetching}
          onClick={() => void orders.refetch({ cancelRefetch: false })}
          sx={{ ml: "auto" }}
        >
          Refresh
        </Button>
      </Box>
      {isRefused || (orders.isError && !page) ? (
        <Card>
          <ErrorState
            title="Could not load the orders"
            error={orders.error}
            onRetry={() => void orders.refetch()}
          />
        </Card>
      ) : !page || beyondLast ? (
        <TableSkeleton label="Loading orders" />
      ) : (
        <>
          <OutdatedNotice query={orders} />
          {orders.isPlaceholderData ? <LinearProgress aria-label="Loading orders" /> : null}
          {page.items.length === 0 ? (
            <Card>
              <EmptyState
                title={
                  isFiltered || state.view !== "open"
                    ? "No orders match this selection"
                    : "No open orders"
                }
                message={
                  isFiltered || state.view !== "open"
                    ? "Choose another state, or change the filters."
                    : "New orders appear here by themselves."
                }
              />
            </Card>
          ) : (
            <Box
              component="ul"
              aria-label="Orders"
              sx={{
                m: 0,
                p: 0,
                listStyle: "none",
                display: "grid",
                gap: 2,
                gridTemplateColumns: "repeat(auto-fill, minmax(min(100%, 300px), 1fr))",
              }}
            >
              {page.items.map((order) => (
                <OrderCard
                  key={order.id}
                  order={order}
                  to={pathOf(order)}
                  from={`?${params.toString()}`}
                  clock={{ asOf: page.asOf, receivedAt: orders.dataUpdatedAt }}
                />
              ))}
            </Box>
          )}
          {page.totalCount > pageSizes[0]! ? (
            <TablePagination
              component="div"
              count={page.totalCount}
              page={state.page - 1}
              rowsPerPage={state.pageSize}
              rowsPerPageOptions={pageSizes}
              labelRowsPerPage="Orders per page"
              onPageChange={(_, index) => change({ page: index + 1 })}
              onRowsPerPageChange={(event) => change({ pageSize: Number(event.target.value) })}
            />
          ) : null}
        </>
      )}
    </>
  );
}
