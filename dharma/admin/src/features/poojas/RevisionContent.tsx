import Alert from "@mui/material/Alert";
import Box from "@mui/material/Box";
import Typography from "@mui/material/Typography";
import type { ReactNode } from "react";

import { AccountName } from "@/features/food/admin/AccountName";
import { labelOf } from "@/features/food/labels";
import { formatPaise } from "@/features/food/menu/money";
import { Facts } from "@/features/food/Section";
import { formatDateTime } from "@/features/shops/format";

import { usePoojaCategories } from "./hooks";
import { arrangementLabels, supplierLabels } from "./labels";
import { formatDuration } from "./rules";
import type { PoojaRevision, SamagriItem } from "./types";

const Part = ({ title, children }: { title: string; children: ReactNode }) => (
  <Box sx={{ mt: 2 }}>
    <Typography component="h4" sx={{ mb: 0.5, fontWeight: 600 }}>
      {title}
    </Typography>
    {children}
  </Box>
);
const Prose = ({ children }: { children: ReactNode }) => (
  <Typography sx={{ whiteSpace: "pre-line", overflowWrap: "anywhere" }}>{children}</Typography>
);

function quantityOf({ quantity, unit }: SamagriItem): string {
  return quantity === null ? "" : ` – ${quantity}${unit ? ` ${unit}` : ""}`;
}

/** What a customer reads, and nothing else: the same fields as the answer of the customer API. */
export function CustomerPreview({ revision }: { revision: PoojaRevision }) {
  return (
    <Box
      role="group"
      aria-label={`Customer preview of version ${revision.number}`}
      sx={{ border: 1, borderColor: "divider", borderRadius: 1, p: 2, maxWidth: 720 }}
    >
      <Typography variant="body2" color="text.secondary" sx={{ mb: 1 }}>
        What customers read
      </Typography>
      <Typography variant="h3" sx={{ overflowWrap: "anywhere" }}>
        {revision.name}
      </Typography>
      <Typography color="text.secondary">{revision.shortDescription}</Typography>
      <Typography sx={{ mt: 1 }}>
        <strong>{formatPaise(revision.basePriceMinor)}</strong> ·{" "}
        {formatDuration(revision.durationMinutes)} ·{" "}
        {revision.requiredPandits === 1 ? "1 Pandit" : `${revision.requiredPandits} Pandits`}
      </Typography>
      {revision.languages.length > 0 ? (
        <Typography>Languages: {revision.languages.join(", ")}</Typography>
      ) : null}
      <Part title="About this Pooja">
        <Prose>{revision.description}</Prose>
      </Part>
      {revision.instructions ? (
        <Part title="How to prepare">
          <Prose>{revision.instructions}</Prose>
        </Part>
      ) : null}
      {revision.locationNotes ? (
        <Part title="Place">
          <Prose>{revision.locationNotes}</Prose>
        </Part>
      ) : null}
      {revision.charges.length > 0 ? (
        <Part title="Optional additional charges">
          <Box component="ul" sx={{ m: 0, pl: 3 }}>
            {revision.charges.map((charge, index) => (
              <li key={index}>
                <Prose>
                  {charge.name}: {formatPaise(charge.amountMinor)}
                  {"\n"}
                  {charge.description}
                </Prose>
              </li>
            ))}
          </Box>
        </Part>
      ) : null}
      <Part title="Samagri">
        <Typography>{labelOf(arrangementLabels, revision.samagriArrangement)}</Typography>
        {revision.samagri.length > 0 ? (
          <Box component="ul" sx={{ m: 0, pl: 3 }}>
            {revision.samagri.map((item, index) => (
              <li key={index}>
                <Prose>
                  {item.name}
                  {quantityOf(item)} ({item.isMandatory ? "required" : "optional"}) ·{" "}
                  {labelOf(supplierLabels, item.suppliedBy)}
                  {item.product?.isVisibleToCustomers ? ` · in the shop: ${item.product.name}` : ""}
                  {item.description ? `\n${item.description}` : ""}
                </Prose>
              </li>
            ))}
          </Box>
        ) : null}
      </Part>
    </Box>
  );
}

/** The preview, and what only administrators know about this version. */
export function RevisionContent({ revision }: { revision: PoojaRevision }) {
  const category = usePoojaCategories().data?.find(({ id }) => id === revision.categoryId);
  const linked = revision.samagri.flatMap(({ name, product }) =>
    product ? [{ item: name, product }] : [],
  );
  const hidden = linked.filter(({ product }) => !product.isVisibleToCustomers);
  return (
    <>
      {category && !category.isActive ? (
        <Alert severity="warning" role="note" sx={{ mb: 2 }}>
          The category “{category.name}” is inactive. Customers do not see this Pooja until it is
          active.
        </Alert>
      ) : null}
      {hidden.length > 0 ? (
        <Alert severity="warning" role="note" sx={{ mb: 2 }}>
          Not on sale in the shop now: {hidden.map(({ product }) => product.name).join(", ")}.
          Customers see the item without the link to the shop.
        </Alert>
      ) : null}
      <CustomerPreview revision={revision} />
      <Box sx={{ mt: 2 }}>
        <Facts
          items={[
            ["Category", category?.name],
            ["Display order", revision.displayOrder],
            [
              "Linked products",
              linked
                .map(({ item, product }) => `${item}: ${product.name}, ${product.shopName}`)
                .join("\n"),
            ],
            ["Started by", <AccountName key="by" userId={revision.createdByUserId} />],
            ["Last changed", formatDateTime(revision.updatedAtUtc)],
          ]}
        />
      </Box>
    </>
  );
}
