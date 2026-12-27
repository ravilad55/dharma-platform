import Chip, { type ChipProps } from "@mui/material/Chip";

import { businessStatusLabels, labelOf, outletStatusLabels } from "./labels";
import type { FoodBusinessStatus, FoodOutletStatus } from "./types";

type Color = ChipProps["color"];

const businessColors: Record<FoodBusinessStatus, Color> = {
  pending_approval: "warning",
  approved: "success",
  suspended: "error",
  rejected: "error",
};

const outletColors: Record<FoodOutletStatus, Color> = {
  draft: "default",
  active: "success",
  deactivated: "warning",
};

/** Archived is no status: an archived application still shows that it was rejected. */
function ArchivedChip() {
  return <Chip size="small" label="Archived" sx={{ ml: 0.5 }} />;
}

export function BusinessStatusChip({
  status,
  archived = false,
}: {
  status: FoodBusinessStatus;
  archived?: boolean;
}) {
  return (
    <>
      <Chip
        size="small"
        variant={status === "rejected" ? "filled" : "outlined"}
        color={businessColors[status]}
        label={labelOf(businessStatusLabels, status)}
      />
      {archived ? <ArchivedChip /> : null}
    </>
  );
}

export function OutletStatusChip({
  status,
  archived = false,
  paused = false,
}: {
  status: FoodOutletStatus;
  archived?: boolean;
  paused?: boolean;
}) {
  return (
    <>
      <Chip
        size="small"
        variant="outlined"
        color={outletColors[status]}
        label={labelOf(outletStatusLabels, status)}
      />
      {paused ? <Chip size="small" label="Paused" color="secondary" sx={{ ml: 0.5 }} /> : null}
      {archived ? <ArchivedChip /> : null}
    </>
  );
}
