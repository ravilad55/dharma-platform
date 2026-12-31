import Chip, { type ChipProps } from "@mui/material/Chip";

import { labelOf } from "@/features/food/labels";

import { providerStatusLabels, verificationStatusLabels } from "./labels";
import type { ProviderStatus, VerificationStatus } from "./types";

const verificationColors: Record<VerificationStatus, ChipProps["color"]> = {
  pending: "warning",
  verified: "success",
  rejected: "error",
  revoked: "error",
};

export function ProviderStatusChip({ status }: { status: ProviderStatus }) {
  return (
    <Chip
      size="small"
      variant="outlined"
      color={status === "active" ? "success" : "default"}
      label={labelOf(providerStatusLabels, status)}
    />
  );
}

export function VerificationStatusChip({ status }: { status: VerificationStatus }) {
  return (
    <Chip
      size="small"
      variant="outlined"
      color={verificationColors[status]}
      label={labelOf(verificationStatusLabels, status)}
    />
  );
}
