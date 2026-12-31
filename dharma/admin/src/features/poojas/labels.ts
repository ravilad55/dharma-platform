import type {
  PoojaPublication,
  PoojaStatus,
  PoojaStep,
  RevisionStatus,
  SamagriSupplier,
} from "./types";

export const publicationLabels: Record<PoojaPublication, string> = {
  never_published: "Never published",
  published: "Published",
  unpublished: "Unpublished",
  archived: "Archived",
};

export const revisionLabels: Record<RevisionStatus, string> = {
  draft: "Draft",
  pending_approval: "Pending approval",
  rejected: "Rejected",
  approved: "Approved",
  released: "Released",
};

export const statusLabels: Record<PoojaStatus, string> = {
  draft: revisionLabels.draft,
  pending_approval: revisionLabels.pending_approval,
  rejected: revisionLabels.rejected,
  approved: "Approved, not yet published",
  published: publicationLabels.published,
  unpublished: publicationLabels.unpublished,
  archived: publicationLabels.archived,
};

export const stepLabels: Record<PoojaStep, string> = {
  created: "Created",
  revision_started: "New version started",
  submitted: "Submitted for approval",
  withdrawn: "Withdrawn to draft",
  approved: "Approved",
  rejected: "Rejected",
  published: "Published",
  unpublished: "Unpublished",
  archived: "Archived",
};

export const supplierLabels: Record<SamagriSupplier, string> = {
  customer: "Customer",
  dharma: "Dharma (Pooja Samagri shop)",
  pandit: "Pandit",
};

export const arrangementLabels: Record<SamagriSupplier, string> = {
  customer: "The customer arranges everything",
  dharma: "Dharma supplies it through the Pooja Samagri shop",
  pandit: "The Pandit brings it",
};
