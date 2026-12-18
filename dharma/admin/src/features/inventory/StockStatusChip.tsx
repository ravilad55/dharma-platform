import Chip, { type ChipProps } from "@mui/material/Chip";

import { stockStatusLabel } from "./format";
import type { StockStatus } from "./types";

const statusColors: Record<string, ChipProps["color"]> = {
  in_stock: "success",
  low_stock: "warning",
  out_of_stock: "error",
  shortage: "error",
  not_configured: "default",
};

/** The status exactly as the server reports it; the portal never recalculates it. */
export function StockStatusChip({ status }: { status: StockStatus }) {
  const label = stockStatusLabel(status);
  return (
    <Chip
      size="small"
      variant="outlined"
      label={label}
      color={statusColors[status] ?? "default"}
      aria-label={`Stock status: ${label}`}
    />
  );
}
