import Chip, { type ChipProps } from "@mui/material/Chip";

import { labelOf } from "@/features/food/labels";

import { publicationLabels, revisionLabels } from "./labels";
import type { PoojaPublication, RevisionStatus } from "./types";

const revisionColors: Record<RevisionStatus, ChipProps["color"]> = {
  draft: "default",
  pending_approval: "warning",
  rejected: "error",
  approved: "info",
  released: "success",
};

export function PublicationChip({ publication }: { publication: PoojaPublication }) {
  return (
    <Chip
      size="small"
      variant="outlined"
      color={publication === "published" ? "success" : "default"}
      label={labelOf(publicationLabels, publication)}
    />
  );
}

export function RevisionChip({ status }: { status: RevisionStatus }) {
  return (
    <Chip
      size="small"
      variant="outlined"
      color={revisionColors[status]}
      label={labelOf(revisionLabels, status)}
    />
  );
}
