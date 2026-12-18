import ArrowDownwardIcon from "@mui/icons-material/ArrowDownward";
import ArrowUpwardIcon from "@mui/icons-material/ArrowUpward";
import Box from "@mui/material/Box";
import Card from "@mui/material/Card";
import Chip, { type ChipProps } from "@mui/material/Chip";
import Stack from "@mui/material/Stack";
import Typography from "@mui/material/Typography";
import { useMemo, useState } from "react";

import { DataTable, type DataTableColumn } from "@/components/DataTable";
import type { ProductScope } from "@/features/catalog/types";

import {
  actorLabel,
  directionOf,
  formatDateTime,
  formatQuantity,
  formatSignedQuantity,
  movementTypeLabel,
  reasonLabel,
} from "./format";
import { useInventoryMovements } from "./hooks";
import { type AppliedMovementFilters, MovementFilters } from "./MovementFilters";
import type { InventoryMovement, MovementQuery } from "./types";

const srOnly = {
  border: 0,
  clip: "rect(0 0 0 0)",
  height: "1px",
  margin: "-1px",
  overflow: "hidden",
  padding: 0,
  position: "absolute",
  whiteSpace: "nowrap",
  width: "1px",
} as const;

const typeColors: Record<string, ChipProps["color"]> = {
  opening_stock: "primary",
  receipt: "success",
  adjustment: "info",
  damage: "error",
  wastage: "warning",
};

function MovementTypeChip({ type }: { type: string }) {
  return (
    <Chip
      size="small"
      variant="outlined"
      label={movementTypeLabel(type)}
      color={typeColors[type] ?? "default"}
    />
  );
}

/** The change of the on-hand quantity, by sign: arrow, colour and words, so colour is not needed. */
function QuantityChange({ movement }: { movement: InventoryMovement }) {
  const direction = directionOf(movement.onHandDelta);
  const color =
    direction === "increase" ? "success.main" : direction === "decrease" ? "error.main" : undefined;
  return (
    <Stack spacing={0.25} sx={{ alignItems: "flex-end" }}>
      <Box
        component="span"
        sx={{ display: "inline-flex", alignItems: "center", gap: 0.5, color, fontWeight: 600 }}
        data-direction={direction}
      >
        {direction === "increase" ? <ArrowUpwardIcon fontSize="inherit" aria-hidden /> : null}
        {direction === "decrease" ? <ArrowDownwardIcon fontSize="inherit" aria-hidden /> : null}
        {formatSignedQuantity(movement.onHandDelta)}
        <Box component="span" sx={srOnly}>
          {direction === "increase" ? "added" : direction === "decrease" ? "removed" : "no change"}
        </Box>
      </Box>
      {movement.reservedDelta !== 0 ? (
        <Typography component="span" variant="body2" color="text.secondary">
          Reserved {formatSignedQuantity(movement.reservedDelta)}
        </Typography>
      ) : null}
    </Stack>
  );
}

function MovementDetails({ movement }: { movement: InventoryMovement }) {
  const parts = [
    movement.reason ? (
      <Typography key="reason" component="span" sx={{ fontWeight: 600, display: "block" }}>
        {reasonLabel(movement.reason)}
      </Typography>
    ) : null,
    movement.note ? (
      <Typography
        key="note"
        component="span"
        variant="body2"
        sx={{ display: "block", overflowWrap: "anywhere" }}
      >
        {movement.note}
      </Typography>
    ) : null,
    movement.referenceNumber ? (
      <Typography
        key="reference"
        component="span"
        variant="body2"
        color="text.secondary"
        sx={{ display: "block", overflowWrap: "anywhere" }}
      >
        Reference {movement.referenceNumber}
      </Typography>
    ) : null,
  ].filter(Boolean);
  return parts.length > 0 ? (
    <Box sx={{ maxWidth: 280 }}>{parts}</Box>
  ) : (
    <Typography component="span" color="text.secondary">
      —
    </Typography>
  );
}

function movementColumns(viewer: "admin" | "shop"): DataTableColumn<InventoryMovement>[] {
  return [
    {
      id: "number",
      header: "No.",
      align: "right",
      cell: (movement) => `#${movement.number}`,
    },
    {
      id: "occurredAt",
      header: "Date and time",
      cell: (movement) => (
        <Box component="time" dateTime={movement.occurredAtUtc} sx={{ whiteSpace: "nowrap" }}>
          {formatDateTime(movement.occurredAtUtc)}
        </Box>
      ),
    },
    {
      id: "type",
      header: "Type",
      cell: (movement) => <MovementTypeChip type={movement.type} />,
    },
    {
      id: "change",
      header: "Change",
      align: "right",
      cell: (movement) => <QuantityChange movement={movement} />,
    },
    {
      id: "onHand",
      header: "On hand",
      align: "right",
      cell: (movement) => (
        <Box component="span" sx={{ whiteSpace: "nowrap" }}>
          {formatQuantity(movement.onHandBefore)} → {formatQuantity(movement.onHandAfter)}
        </Box>
      ),
    },
    {
      id: "details",
      header: "Reason and note",
      cell: (movement) => <MovementDetails movement={movement} />,
    },
    {
      id: "actor",
      header: "By",
      cell: (movement) => {
        // Names are only ever shown to administrators (doc 28 D5); an owner's view ignores the field.
        const name = viewer === "admin" ? movement.actorName : null;
        return name ? (
          <Box>
            <Typography component="span" sx={{ display: "block" }}>
              {name}
            </Typography>
            <Typography component="span" variant="body2" color="text.secondary">
              {actorLabel(movement.actor, viewer)}
            </Typography>
          </Box>
        ) : (
          actorLabel(movement.actor, viewer)
        );
      },
    },
  ];
}

/**
 * The ledger of one product, newest first, paged and filtered by the server. Read-only.
 */
export function MovementHistory({
  scope,
  productId,
  isConfigured,
}: {
  scope: ProductScope;
  productId: string;
  isConfigured: boolean;
}) {
  const [query, setQuery] = useState<MovementQuery>({ page: 1, pageSize: 20, types: [] });
  const movements = useInventoryMovements(scope, productId, query);
  const viewer = scope.kind === "admin" ? "admin" : "shop";
  const columns = useMemo(() => movementColumns(viewer), [viewer]);
  const filtered = query.types.length > 0 || query.from !== undefined || query.to !== undefined;

  const applyFilters = ({ types, from, to }: AppliedMovementFilters) =>
    setQuery((current) => ({ page: 1, pageSize: current.pageSize, types, from, to }));

  return (
    <>
      <MovementFilters onApply={applyFilters} />
      <Card variant="outlined">
        <DataTable
          label="Stock movements"
          columns={columns}
          rows={movements.data?.items}
          getRowId={(movement) => movement.id}
          isPending={movements.isPending}
          isFetching={movements.isFetching && !movements.isPending}
          error={movements.isError ? movements.error : undefined}
          onRetry={() => void movements.refetch()}
          emptyTitle={filtered ? "No movements match these filters" : "No stock movements yet"}
          emptyMessage={
            filtered
              ? "Try a different type or time range."
              : isConfigured
                ? "Stock changes will appear here."
                : "This product has no opening stock yet, so it has no history."
          }
          pagination={{
            page: query.page,
            pageSize: query.pageSize,
            totalCount: movements.data?.totalCount ?? 0,
            onPageChange: (page) => setQuery((current) => ({ ...current, page })),
            onPageSizeChange: (pageSize) =>
              setQuery((current) => ({ ...current, page: 1, pageSize })),
          }}
          minWidth={860}
        />
      </Card>
    </>
  );
}
