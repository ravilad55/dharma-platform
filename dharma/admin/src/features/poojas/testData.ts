import type {
  AdminPooja,
  PoojaCategory,
  PoojaEvent,
  PoojaListItem,
  PoojaRevision,
  SamagriItem,
} from "./types";

/** Invented data. No real service or price. */
export const poojaId = "12121212-1212-4212-8212-121212121212";
export const categoryId = "34343434-3434-4434-8434-343434343434";
export const otherCategoryId = "56565656-5656-4656-8656-565656565656";
export const productId = "78787878-7878-4878-8878-787878787878";
export const writerId = "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa";
export const approverId = "bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb";

export const category = (over: Partial<PoojaCategory> = {}): PoojaCategory => ({
  id: categoryId,
  name: "Test home rituals",
  description: "Invented category",
  displayOrder: 1,
  isActive: true,
  publishedPoojas: 2,
  updatedAtUtc: "2026-12-31T08:00:00Z",
  version: "c1-3",
  ...over,
});

export const lamp: SamagriItem = {
  name: "Lamp",
  description: null,
  quantity: 2,
  unit: "pieces",
  isMandatory: true,
  suppliedBy: "dharma",
  product: { id: productId, name: "Clay diya", shopName: "Test shop", isVisibleToCustomers: true },
};
export const flowers: SamagriItem = {
  name: "Flowers",
  description: "Fresh ones",
  quantity: 1.5,
  unit: "kg",
  isMandatory: false,
  suppliedBy: "customer",
  product: null,
};

export const revision = (over: Partial<PoojaRevision> = {}): PoojaRevision => ({
  id: `revision-${over.number ?? 1}`,
  number: 1,
  status: "draft",
  categoryId,
  name: "Test Pooja",
  shortDescription: "A short text",
  description: "A long text",
  instructions: "Clean the room",
  locationNotes: null,
  durationMinutes: 150,
  requiredPandits: 2,
  languages: ["Marathi", "Sanskrit"],
  basePriceMinor: 250050,
  currency: "INR",
  charges: [{ name: "Extra recitation", description: "One more hour", amountMinor: 50000 }],
  samagriArrangement: "pandit",
  samagri: [lamp, flowers],
  displayOrder: 5,
  createdByUserId: writerId,
  updatedAtUtc: "2026-12-31T08:00:00Z",
  ...over,
});

export const pooja = (over: Partial<AdminPooja> = {}): AdminPooja => ({
  id: poojaId,
  publication: "never_published",
  live: null,
  working: revision(),
  createdAtUtc: "2026-12-30T08:00:00Z",
  version: "p1-4",
  ...over,
});

export const released = (over: Partial<PoojaRevision> = {}) =>
  revision({ status: "released", ...over });

export const listItem = (over: Partial<PoojaListItem> = {}): PoojaListItem => ({
  id: poojaId,
  name: "Test Pooja",
  categoryId,
  publication: "never_published",
  revisionStatus: "draft",
  liveRevisionNumber: null,
  lastRevisionNumber: 1,
  durationMinutes: 150,
  requiredPandits: 2,
  basePriceMinor: 250050,
  updatedAtUtc: "2026-12-31T08:00:00Z",
  ...over,
});

export const event = (over: Partial<PoojaEvent> = {}): PoojaEvent => ({
  step: "created",
  revisionNumber: 1,
  note: null,
  byUserId: writerId,
  atUtc: "2026-12-31T08:00:00Z",
  ...over,
});
