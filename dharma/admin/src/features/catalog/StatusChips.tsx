import Chip from "@mui/material/Chip";

import { approvalLabels } from "./format";
import type { ApprovalStatus } from "./types";

export function ActiveChip({ active }: { active: boolean }) {
  return (
    <Chip
      size="small"
      variant="outlined"
      label={active ? "Active" : "Inactive"}
      color={active ? "success" : "default"}
    />
  );
}

export function ApprovalChip({ status }: { status: ApprovalStatus }) {
  const color = status === "approved" ? "success" : status === "rejected" ? "error" : "warning";
  return <Chip size="small" variant="outlined" label={approvalLabels[status]} color={color} />;
}
