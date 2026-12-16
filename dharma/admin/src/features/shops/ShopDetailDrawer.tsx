import CloseIcon from "@mui/icons-material/Close";
import Alert from "@mui/material/Alert";
import Box from "@mui/material/Box";
import Button from "@mui/material/Button";
import Divider from "@mui/material/Divider";
import Drawer from "@mui/material/Drawer";
import IconButton from "@mui/material/IconButton";
import LinearProgress from "@mui/material/LinearProgress";
import Stack from "@mui/material/Stack";
import Typography from "@mui/material/Typography";
import { Fragment, type ReactNode, useId } from "react";
import { Link as RouterLink } from "react-router";

import { FormErrorAlert } from "@/components/FormErrorAlert";
import { PermissionAction } from "@/components/PermissionGate";
import { ErrorState, TableSkeleton } from "@/components/StateViews";
import { PortalRole } from "@/features/auth/roles";
import { ActiveChip } from "@/features/catalog/StatusChips";

import { formatDateTime, shopProductsPath } from "./format";
import { useShopDetail } from "./hooks";
import { OperatedByChip, OwnerAccountChip } from "./ShopChips";
import type { ShopView } from "./types";

const admin = [PortalRole.Admin] as const;

function DetailList({ items }: { items: { label: string; value: ReactNode }[] }) {
  return (
    <Box
      component="dl"
      sx={{
        m: 0,
        display: "grid",
        gridTemplateColumns: { xs: "1fr", sm: "140px 1fr" },
        columnGap: 2,
        rowGap: { xs: 0.5, sm: 1 },
      }}
    >
      {items.map(({ label, value }) => (
        <Fragment key={label}>
          <Typography component="dt" variant="body2" color="text.secondary">
            {label}
          </Typography>
          <Typography component="dd" sx={{ m: 0, mb: { xs: 1, sm: 0 }, overflowWrap: "anywhere" }}>
            {value}
          </Typography>
        </Fragment>
      ))}
    </Box>
  );
}

function Section({ title, children }: { title: string; children: ReactNode }) {
  return (
    <Box component="section">
      <Typography variant="h3" sx={{ mb: 1 }}>
        {title}
      </Typography>
      {children}
    </Box>
  );
}

const notGiven = (
  <Typography component="span" color="text.secondary">
    Not given
  </Typography>
);

/**
 * One shop in full, with the actions an administrator can take on it. Contact details are the
 * shop's business ones, which administrators edit; the owner's phone is only ever shown masked.
 */
export function ShopDetailDrawer({
  shopId,
  notice,
  onDismissNotice,
  onClose,
  onEdit,
  onChangeOwnership,
  onActivate,
  onDeactivate,
}: {
  shopId: string;
  /** Result of the last action, shown here because the page behind the drawer is inert. */
  notice: string | null;
  onDismissNotice: () => void;
  onClose: () => void;
  onEdit: (shop: ShopView) => void;
  onChangeOwnership: (shop: ShopView) => void;
  onActivate: (shop: ShopView) => void;
  onDeactivate: (shop: ShopView) => void;
}) {
  const titleId = useId();
  const detail = useShopDetail(shopId);
  const shop = detail.data;

  return (
    <Drawer
      anchor="right"
      open
      onClose={onClose}
      slotProps={{
        paper: {
          role: "dialog",
          "aria-modal": true,
          "aria-labelledby": titleId,
          sx: { width: { xs: "100%", sm: 480 } },
        },
      }}
    >
      {detail.isFetching && shop ? <LinearProgress aria-label="Refreshing shop details" /> : null}
      <Stack spacing={3} sx={{ p: 3 }}>
        <Box sx={{ display: "flex", alignItems: "flex-start", gap: 1 }}>
          <Box sx={{ flex: 1, minWidth: 0 }}>
            <Typography variant="h2" id={titleId} sx={{ overflowWrap: "anywhere" }}>
              {shop?.name ?? "Shop details"}
            </Typography>
            {shop ? (
              <Stack direction="row" spacing={1} sx={{ mt: 1 }}>
                <ActiveChip active={shop.isActive} />
                <OperatedByChip operatedBy={shop.operatedBy} />
              </Stack>
            ) : null}
          </Box>
          <IconButton aria-label="Close shop details" onClick={onClose} edge="end">
            <CloseIcon />
          </IconButton>
        </Box>

        {notice ? (
          <Alert
            severity="success"
            role="status"
            onClose={onDismissNotice}
            sx={{ overflowWrap: "anywhere" }}
          >
            {notice}
          </Alert>
        ) : null}

        {shop ? (
          <>
            {detail.isRefetchError ? (
              <FormErrorAlert error={detail.error} title="These details may be out of date." />
            ) : null}
            <Section title="Shop">
              <DetailList
                items={[
                  { label: "Description", value: shop.description ?? notGiven },
                  { label: "City", value: shop.city ?? notGiven },
                  { label: "Shop phone", value: shop.contactPhone ?? notGiven },
                  { label: "Shop email", value: shop.contactEmail ?? notGiven },
                ]}
              />
            </Section>
            <Section title="Owner">
              {shop.operatedBy === "dharma" ? (
                <Typography>Run by Dharma administrators, without an owner.</Typography>
              ) : (
                <DetailList
                  items={[
                    { label: "Name", value: shop.ownerDisplayName ?? notGiven },
                    { label: "Phone (masked)", value: shop.ownerMaskedPhone ?? notGiven },
                    { label: "Account", value: <OwnerAccountChip shop={shop} /> },
                  ]}
                />
              )}
            </Section>
            <Section title="Catalog and history">
              <DetailList
                items={[
                  {
                    label: "Products",
                    value: `${shop.productCount} (in any state)`,
                  },
                  { label: "Created", value: formatDateTime(shop.createdAtUtc) },
                  { label: "Last updated", value: formatDateTime(shop.updatedAtUtc) },
                ]}
              />
            </Section>
            <Divider />
            <Box sx={{ display: "flex", flexWrap: "wrap", gap: 1 }}>
              <PermissionAction allowed={admin}>
                {(disabled) => (
                  <Button variant="contained" disabled={disabled} onClick={() => onEdit(shop)}>
                    Edit profile
                  </Button>
                )}
              </PermissionAction>
              <PermissionAction allowed={admin}>
                {(disabled) => (
                  <Button
                    variant="outlined"
                    disabled={disabled}
                    onClick={() => onChangeOwnership(shop)}
                  >
                    Change ownership
                  </Button>
                )}
              </PermissionAction>
              <PermissionAction allowed={admin}>
                {(disabled) => (
                  <Button
                    variant="outlined"
                    color={shop.isActive ? "error" : "primary"}
                    disabled={disabled}
                    onClick={() => (shop.isActive ? onDeactivate(shop) : onActivate(shop))}
                  >
                    {shop.isActive ? "Deactivate" : "Activate"}
                  </Button>
                )}
              </PermissionAction>
              <Button
                variant="outlined"
                component={RouterLink}
                to={shopProductsPath(shop.id)}
                state={{ shopName: shop.name }}
              >
                View products
              </Button>
            </Box>
          </>
        ) : detail.isPending ? (
          <TableSkeleton label="Loading shop details" rows={6} />
        ) : (
          <ErrorState
            error={detail.error}
            onRetry={() => void detail.refetch()}
            title="Could not load this shop"
          />
        )}
      </Stack>
    </Drawer>
  );
}
