import { zodResolver } from "@hookform/resolvers/zod";
import AddIcon from "@mui/icons-material/Add";
import Alert from "@mui/material/Alert";
import Box from "@mui/material/Box";
import Button from "@mui/material/Button";
import Card from "@mui/material/Card";
import Link from "@mui/material/Link";
import MenuItem from "@mui/material/MenuItem";
import { type ReactNode, useState } from "react";
import { useForm } from "react-hook-form";
import { Link as RouterLink } from "react-router";
import { z } from "zod";

import { ActionMenu } from "@/components/ActionMenu";
import { DataTable, type DataTableColumn, type SortState } from "@/components/DataTable";
import { FormTextField } from "@/components/FormTextField";
import { InfoNotice } from "@/components/InfoNotice";
import { PageHeader } from "@/components/PageHeader";
import { PermissionAction } from "@/components/PermissionGate";
import { FilterField, SearchFilterBar } from "@/components/SearchFilterBar";
import { PortalRole } from "@/features/auth/roles";
import { ActiveChip } from "@/features/catalog/StatusChips";

import { ActivateShopDialog } from "./ActivateShopDialog";
import { CreateShopDialog } from "./CreateShopDialog";
import { DeactivateShopDialog } from "./DeactivateShopDialog";
import { EditShopDialog } from "./EditShopDialog";
import { describeProducts, formatDate, shopProductsPath } from "./format";
import { useShopList } from "./hooks";
import { OwnershipDialog } from "./OwnershipDialog";
import { shopLimits } from "./rules";
import { OperatedByChip, OwnerAccountChip } from "./ShopChips";
import { ShopDetailDrawer } from "./ShopDetailDrawer";
import type { ShopListItem, ShopListQuery, ShopRef, ShopSortKey } from "./types";

const filterSchema = z.object({
  search: z.string().trim().max(shopLimits.search, `Use ${shopLimits.search} characters or fewer.`),
  operatedBy: z.enum(["", "dharma", "partner"]),
  status: z.enum(["all", "active", "inactive"]),
});
type FilterValues = z.infer<typeof filterSchema>;

const emptyFilters: FilterValues = { search: "", operatedBy: "", status: "all" };

const admin = [PortalRole.Admin] as const;

/** One open dialog at a time; the drawer may stay open behind it. */
type OpenDialog =
  | { kind: "create" }
  | { kind: "edit"; shopId: string; shopName: string }
  | { kind: "ownership" | "activate" | "deactivate"; shop: ShopRef }
  | null;

/** Cell text that wraps within a limited width, so one very long value cannot stretch the table. */
function Wrapped({ maxWidth, children }: { maxWidth: number; children: ReactNode }) {
  return <Box sx={{ maxWidth, overflowWrap: "break-word" }}>{children}</Box>;
}

/** Short cell text that reads badly when broken over two lines: a phone number, a date. */
function OneLine({ children }: { children: ReactNode }) {
  return (
    <Box component="span" sx={{ whiteSpace: "nowrap" }}>
      {children}
    </Box>
  );
}

/**
 * Administrators' shop management: server-side listing, creation, profile editing, ownership
 * changes and activation. Every rule is enforced by the admin API; the page only shapes the choice.
 */
export function ShopsPage() {
  const [query, setQuery] = useState<ShopListQuery>({
    page: 1,
    pageSize: 20,
    status: "all",
    sortBy: "name",
    sortDirection: "asc",
  });
  const [dialog, setDialog] = useState<OpenDialog>(null);
  const [detailsOf, setDetailsOf] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const shops = useShopList(query);

  const filterForm = useForm<FilterValues>({
    resolver: zodResolver(filterSchema),
    defaultValues: emptyFilters,
  });
  const applyFilters = filterForm.handleSubmit((values) =>
    setQuery((current) => ({ ...current, page: 1, ...values })),
  );
  const clearFilters = () => {
    filterForm.reset(emptyFilters);
    setQuery((current) => ({ ...current, page: 1, ...emptyFilters }));
  };

  const open = (next: OpenDialog) => {
    setNotice(null);
    setDialog(next);
  };
  const closeDialog = (message?: string) => {
    setDialog(null);
    if (message) setNotice(message);
  };
  const showDetails = (shop: ShopListItem) => {
    setNotice(null);
    setDetailsOf(shop.id);
  };

  // An action can empty the last page of a filtered list, for example by deactivating the only shop
  // on it: go back to the last page that still has shops.
  if (shops.data && !shops.isPlaceholderData) {
    const lastPage = Math.max(1, Math.ceil(shops.data.totalCount / query.pageSize));
    if (query.page > lastPage) setQuery({ ...query, page: lastPage });
  }

  const columns: DataTableColumn<ShopListItem, ShopSortKey>[] = [
    {
      id: "name",
      header: "Shop",
      sortKey: "name",
      // Opens the details, which offer every action: on a narrow screen this is the column in view.
      cell: (shop) => (
        <Wrapped maxWidth={280}>
          <Link
            component="button"
            type="button"
            variant="body1"
            underline="hover"
            aria-haspopup="dialog"
            onClick={() => showDetails(shop)}
            sx={{ maxWidth: "100%", fontWeight: 600, textAlign: "left", overflowWrap: "inherit" }}
          >
            {shop.name}
          </Link>
        </Wrapped>
      ),
    },
    {
      id: "operatedBy",
      header: "Type",
      cell: (shop) => <OperatedByChip operatedBy={shop.operatedBy} />,
    },
    {
      id: "city",
      header: "City",
      cell: (shop) => <Wrapped maxWidth={160}>{shop.city ?? "—"}</Wrapped>,
    },
    {
      id: "owner",
      header: "Owner",
      cell: (shop) => (
        <Wrapped maxWidth={200}>
          {shop.operatedBy === "dharma" ? "—" : (shop.ownerDisplayName ?? "Unnamed owner")}
        </Wrapped>
      ),
    },
    {
      id: "ownerPhone",
      header: "Owner phone (masked)",
      cell: (shop) => <OneLine>{shop.ownerMaskedPhone ?? "—"}</OneLine>,
    },
    {
      id: "ownerAccount",
      header: "Owner account",
      cell: (shop) => <OwnerAccountChip shop={shop} />,
    },
    { id: "status", header: "Shop status", cell: (shop) => <ActiveChip active={shop.isActive} /> },
    {
      id: "products",
      header: "Products",
      align: "right",
      cell: (shop) =>
        shop.productCount > 0 ? (
          <Link
            component={RouterLink}
            to={shopProductsPath(shop.id)}
            state={{ shopName: shop.name }}
            aria-label={`View the ${describeProducts(shop.productCount)} of ${shop.name}`}
          >
            {shop.productCount}
          </Link>
        ) : (
          0
        ),
    },
    {
      id: "updatedAt",
      header: "Last updated",
      sortKey: "updatedAt",
      cell: (shop) => <OneLine>{formatDate(shop.updatedAtUtc)}</OneLine>,
    },
    {
      id: "actions",
      header: "Actions",
      align: "right",
      cell: (shop) => (
        <PermissionAction allowed={admin}>
          {(disabled) => (
            <ActionMenu
              label={`Actions for ${shop.name}`}
              disabled={disabled}
              items={[
                { label: "View details", onSelect: () => showDetails(shop) },
                {
                  label: "Edit profile",
                  onSelect: () => open({ kind: "edit", shopId: shop.id, shopName: shop.name }),
                },
                { label: "Change ownership", onSelect: () => open({ kind: "ownership", shop }) },
                shop.isActive
                  ? {
                      label: "Deactivate",
                      danger: true,
                      onSelect: () => open({ kind: "deactivate", shop }),
                    }
                  : { label: "Activate", onSelect: () => open({ kind: "activate", shop }) },
              ]}
            />
          )}
        </PermissionAction>
      ),
    },
  ];

  const sort: SortState<ShopSortKey> = { key: query.sortBy, direction: query.sortDirection };

  return (
    <>
      <PageHeader
        title="Shops"
        description="Pooja Samagri shops run by Dharma or by partner shop owners, in every state."
        actions={
          <PermissionAction allowed={admin}>
            {(disabled) => (
              <Button
                variant="contained"
                startIcon={<AddIcon />}
                disabled={disabled}
                onClick={() => open({ kind: "create" })}
              >
                New shop
              </Button>
            )}
          </PermissionAction>
        }
      />
      <InfoNotice>
        New shops start inactive. A partner shop can be activated only while its owner has an active
        account and the Pooja shop owner role. Every change is recorded in the audit log.
      </InfoNotice>
      {notice && !detailsOf ? (
        <Alert
          severity="success"
          role="status"
          onClose={() => setNotice(null)}
          sx={{ mb: 2, overflowWrap: "anywhere" }}
        >
          {notice}
        </Alert>
      ) : null}

      <SearchFilterBar label="Filter shops" onSubmit={applyFilters} onReset={clearFilters}>
        <FilterField grow={2}>
          <FormTextField
            control={filterForm.control}
            name="search"
            label="Search by shop name"
            size="small"
          />
        </FilterField>
        <FilterField>
          <FormTextField
            control={filterForm.control}
            name="operatedBy"
            label="Operating type"
            size="small"
            select
          >
            <MenuItem value="">All types</MenuItem>
            <MenuItem value="dharma">Dharma</MenuItem>
            <MenuItem value="partner">Partner</MenuItem>
          </FormTextField>
        </FilterField>
        <FilterField>
          <FormTextField
            control={filterForm.control}
            name="status"
            label="Status"
            size="small"
            select
          >
            <MenuItem value="all">All statuses</MenuItem>
            <MenuItem value="active">Active</MenuItem>
            <MenuItem value="inactive">Inactive</MenuItem>
          </FormTextField>
        </FilterField>
      </SearchFilterBar>

      <Card>
        <DataTable
          label="Shops"
          columns={columns}
          rows={shops.data?.items}
          getRowId={(shop) => shop.id}
          isPending={shops.isPending}
          isFetching={shops.isFetching && !shops.isPending}
          error={shops.isError ? shops.error : undefined}
          onRetry={() => void shops.refetch()}
          emptyTitle="No shops found"
          emptyMessage="Try a different search or filter, or create a shop."
          sort={sort}
          onSortChange={({ key, direction }) =>
            setQuery((current) => ({ ...current, page: 1, sortBy: key, sortDirection: direction }))
          }
          pagination={{
            page: query.page,
            pageSize: query.pageSize,
            totalCount: shops.data?.totalCount ?? 0,
            onPageChange: (page) => setQuery((current) => ({ ...current, page })),
            onPageSizeChange: (pageSize) =>
              setQuery((current) => ({ ...current, page: 1, pageSize })),
          }}
          minWidth={1080}
        />
      </Card>

      {detailsOf ? (
        <ShopDetailDrawer
          shopId={detailsOf}
          notice={notice}
          onDismissNotice={() => setNotice(null)}
          onClose={() => {
            setDetailsOf(null);
            setNotice(null);
          }}
          onEdit={(shop) => open({ kind: "edit", shopId: shop.id, shopName: shop.name })}
          onChangeOwnership={(shop) => open({ kind: "ownership", shop })}
          onActivate={(shop) => open({ kind: "activate", shop })}
          onDeactivate={(shop) => open({ kind: "deactivate", shop })}
        />
      ) : null}

      {dialog?.kind === "create" ? <CreateShopDialog onClose={closeDialog} /> : null}
      {dialog?.kind === "edit" ? (
        <EditShopDialog shopId={dialog.shopId} shopName={dialog.shopName} onClose={closeDialog} />
      ) : null}
      {dialog?.kind === "ownership" ? (
        <OwnershipDialog shop={dialog.shop} onClose={closeDialog} />
      ) : null}
      {dialog?.kind === "activate" ? (
        <ActivateShopDialog
          shop={dialog.shop}
          onClose={closeDialog}
          onChangeOwnership={(shop) => open({ kind: "ownership", shop })}
        />
      ) : null}
      {dialog?.kind === "deactivate" ? (
        <DeactivateShopDialog shop={dialog.shop} onClose={closeDialog} />
      ) : null}
    </>
  );
}
