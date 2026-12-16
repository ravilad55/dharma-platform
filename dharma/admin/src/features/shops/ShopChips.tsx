import Chip from "@mui/material/Chip";
import Typography from "@mui/material/Typography";

import { operatedByLabels } from "./format";
import type { ShopListItem, ShopOperatedBy } from "./types";

export function OperatedByChip({ operatedBy }: { operatedBy: ShopOperatedBy }) {
  return (
    <Chip
      size="small"
      label={operatedByLabels[operatedBy]}
      color={operatedBy === "dharma" ? "primary" : "default"}
      variant={operatedBy === "dharma" ? "filled" : "outlined"}
    />
  );
}

/** Whether the owner can sign in. A partner shop stays live even when its owner's account is not. */
export function OwnerAccountChip({
  shop,
}: {
  shop: Pick<ShopListItem, "operatedBy" | "ownerIsActive">;
}) {
  if (shop.operatedBy === "dharma") {
    return (
      <Typography component="span" variant="body2" color="text.secondary">
        No owner
      </Typography>
    );
  }
  const active = shop.ownerIsActive;
  return (
    <Chip
      size="small"
      variant="outlined"
      label={active === null ? "Unknown" : active ? "Active" : "Deactivated"}
      color={active === null ? "default" : active ? "success" : "warning"}
    />
  );
}
