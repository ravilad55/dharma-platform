import RefreshIcon from "@mui/icons-material/RefreshOutlined";
import Box from "@mui/material/Box";
import Button from "@mui/material/Button";
import Card from "@mui/material/Card";
import MuiLink from "@mui/material/Link";
import Typography from "@mui/material/Typography";
import { useEffect } from "react";
import { Link, useSearchParams } from "react-router";

import { DataTable, type DataTableColumn } from "@/components/DataTable";
import { formatMoney } from "@/features/catalog/format";
import { formatDateTime } from "@/features/shops/format";

import {
  emptyFilters,
  type OrderFilterValues,
  type OrderListState,
  pageSizes,
  readListState,
  toFilter,
  toListQuery,
  writeListState,
} from "./filters";
import { useOrderList, useOrderSummary } from "./hooks";
import { OrderFilters } from "./OrderFilters";
import { OrderStatusChip } from "./OrderStatusChip";
import { OrderSummaryCards } from "./OrderSummaryCards";
import { OrderStatus, type OrderListItem, type OrderScope } from "./types";
import { useNow } from "./useNow";

/** Long numbers and dates stay on one line only where there is room: on a tablet every column should be visible. */
const wideOnly = { whiteSpace: { xs: "normal", lg: "nowrap" } } as const;

/** When a pending order must be confirmed. The server cancels it after that. */
function ConfirmBefore({ order, now }: { order: OrderListItem; now: number }) {
  if (order.status !== OrderStatus.Pending || !order.confirmBeforeUtc) return null;
  const late = new Date(order.confirmBeforeUtc).getTime() <= now;
  return (
    <Typography
      variant="caption"
      sx={{ display: "block", mt: 0.5, color: late ? "error.main" : "text.secondary" }}
    >
      {late ? "Time to confirm has passed" : `Confirm by ${formatDateTime(order.confirmBeforeUtc)}`}
    </Typography>
  );
}

/** Counts, filters and the list of one scope. Its state is in the page address. */
export function OrderListView({
  scope,
  detailPath,
}: {
  scope: OrderScope;
  detailPath: (order: OrderListItem) => string;
}) {
  const isAdmin = scope.kind === "admin";
  const now = useNow();
  const [params, setParams] = useSearchParams();
  const state = readListState(params, isAdmin);
  const query = toListQuery(state);
  const orders = useOrderList(scope, query);
  const summary = useOrderSummary(scope, toFilter(state));

  const change = (changes: Partial<OrderListState>, replace = false) => {
    const next = writeListState(params, { ...state, ...changes }, isAdmin);
    // The same address again would only add an entry to the browser's history.
    if (next.toString() !== params.toString()) setParams(next, { replace });
  };
  const applyFilters = (values: OrderFilterValues) => change({ ...values, page: 1 });

  // Orders can leave a filter while someone reads its last page.
  const lastPage = Math.max(1, Math.ceil((orders.data?.totalCount ?? 0) / state.pageSize));
  const beyondLast = orders.isSuccess && !orders.isPlaceholderData && state.page > lastPage;
  useEffect(() => {
    if (beyondLast) change({ page: lastPage }, true);
  });

  const isFiltered = (Object.keys(emptyFilters) as (keyof OrderFilterValues)[]).some(
    (field) => state[field] !== "",
  );
  const isRefreshing = orders.isFetching || summary.isFetching;
  const linkState = { from: `?${params.toString()}` };

  const columns: DataTableColumn<OrderListItem>[] = [
    {
      id: "number",
      header: "Order number",
      cell: (order) => (
        <MuiLink
          component={Link}
          to={detailPath(order)}
          state={linkState}
          sx={{
            fontWeight: 600,
            fontSize: "0.8125rem",
            ...wideOnly,
            overflowWrap: "anywhere",
            display: "block",
            minWidth: 116,
          }}
        >
          {order.orderNumber}
        </MuiLink>
      ),
    },
    {
      id: "status",
      header: "Status",
      cell: (order) => (
        <>
          <OrderStatusChip status={order.status} />
          <ConfirmBefore order={order} now={now} />
        </>
      ),
    },
    {
      id: "placed",
      header: "Placed",
      cell: (order) => (
        <Box component="span" sx={wideOnly}>
          {formatDateTime(order.createdAtUtc)}
        </Box>
      ),
    },
    {
      id: "shop",
      header: "Shop",
      cell: (order) => <Box sx={{ overflowWrap: "anywhere", minWidth: 96 }}>{order.shopName}</Box>,
    },
    {
      id: "total",
      header: "Total",
      align: "right",
      cell: (order) => (
        <Box sx={{ whiteSpace: "nowrap" }}>
          <Box component="span" sx={{ fontWeight: 600 }}>
            {formatMoney(order.total, order.currency)}
          </Box>
          <Typography variant="caption" sx={{ display: "block", color: "text.secondary" }}>
            {order.itemCount === 1 ? "1 product" : `${order.itemCount} products`}
          </Typography>
        </Box>
      ),
    },
    {
      id: "actions",
      header: "Actions",
      align: "right",
      cell: (order) => (
        <Button
          component={Link}
          to={detailPath(order)}
          state={linkState}
          variant="outlined"
          size="small"
          aria-label={`View details of order ${order.orderNumber}`}
          sx={{ whiteSpace: "nowrap", px: 1.5 }}
        >
          View details
        </Button>
      ),
    },
  ];

  return (
    <>
      <OrderSummaryCards
        summary={summary.data}
        isPending={summary.isPending}
        error={summary.error}
        onRetry={() => void summary.refetch({ cancelRefetch: false })}
        selected={query.status}
        onSelect={(status) => change({ status: status ? `${status}` : "", page: 1 })}
      />
      <OrderFilters
        values={{
          search: state.search,
          status: state.status,
          from: state.from,
          to: state.to,
          shopId: state.shopId,
        }}
        isAdmin={isAdmin}
        onApply={applyFilters}
      />
      <Card>
        <Box
          sx={{
            display: "flex",
            flexWrap: "wrap",
            alignItems: "center",
            justifyContent: "space-between",
            gap: 1,
            px: 2,
            py: 1,
          }}
        >
          <Typography color="text.secondary" variant="body2">
            Newest orders first. Customer details are on each order&apos;s own page.
          </Typography>
          <Button
            startIcon={<RefreshIcon />}
            disabled={isRefreshing}
            onClick={() => {
              void orders.refetch({ cancelRefetch: false });
              void summary.refetch({ cancelRefetch: false });
            }}
          >
            Refresh
          </Button>
        </Box>
        <DataTable
          label="Orders"
          columns={columns}
          rows={orders.data?.items}
          getRowId={(order) => order.id}
          isPending={orders.isPending || beyondLast}
          isFetching={orders.isFetching}
          error={orders.error}
          onRetry={() => void orders.refetch({ cancelRefetch: false })}
          emptyTitle={isFiltered ? "No orders match these filters" : "No orders yet"}
          emptyMessage={
            isFiltered
              ? "Change or clear the filters to see other orders."
              : "Orders appear here as soon as customers place them."
          }
          minWidth={680}
          pagination={{
            page: state.page,
            pageSize: state.pageSize,
            totalCount: orders.data?.totalCount ?? 0,
            pageSizeOptions: pageSizes,
            onPageChange: (page) => change({ page }),
            onPageSizeChange: (pageSize) => change({ pageSize, page: 1 }),
          }}
        />
      </Card>
    </>
  );
}
