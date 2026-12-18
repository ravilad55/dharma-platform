import { zodResolver } from "@hookform/resolvers/zod";
import AddIcon from "@mui/icons-material/Add";
import Alert from "@mui/material/Alert";
import Box from "@mui/material/Box";
import Button from "@mui/material/Button";
import Card from "@mui/material/Card";
import MenuItem from "@mui/material/MenuItem";
import Stack from "@mui/material/Stack";
import Typography from "@mui/material/Typography";
import { useState } from "react";
import { useForm } from "react-hook-form";
import { z } from "zod";

import { ConfirmDialog } from "@/components/ConfirmDialog";
import { DataTable, type DataTableColumn, type SortState } from "@/components/DataTable";
import { FormTextField } from "@/components/FormTextField";
import { PermissionAction, PermissionGate } from "@/components/PermissionGate";
import { FilterField, SearchFilterBar } from "@/components/SearchFilterBar";
import { PortalRole } from "@/features/auth/roles";
import { InventoryDrawer } from "@/features/inventory/InventoryDrawer";

import { approvalLabels, formatMoney } from "./format";
import {
  type ProductAction,
  useAllShops,
  useCategoryOptions,
  useProductAction,
  useProductList,
} from "./hooks";
import { ProductFormDialog } from "./ProductFormDialog";
import { ProductImage } from "./ProductImage";
import { ProductImageDialog } from "./ProductImageDialog";
import { ActiveChip, ApprovalChip } from "./StatusChips";
import type {
  AdminProduct,
  ApprovalStatus,
  ProductQuery,
  ProductScope,
  ProductSortKey,
} from "./types";

/** Same limits as AdminProductQuery on the server: search ≤ 100 characters. */
const filterSchema = z.object({
  search: z.string().trim().max(100, "Use 100 characters or fewer."),
  shopId: z.string(),
  categoryId: z.string(),
  status: z.enum(["all", "active", "inactive"]),
  approval: z.enum(["", "pending_review", "approved", "rejected"]),
});
type FilterValues = z.infer<typeof filterSchema>;

const emptyFilters: FilterValues = {
  search: "",
  shopId: "",
  categoryId: "",
  status: "all",
  approval: "",
};

const admin = [PortalRole.Admin] as const;

/** The server's sort values: -updatedAt (default), name, -name, price, -price, sku. */
function toSortState(sort: string): SortState<ProductSortKey> {
  const direction = sort.startsWith("-") ? "desc" : "asc";
  const key = sort.replace(/^-/, "");
  return key === "name" || key === "price" || key === "sku"
    ? { key, direction }
    : { key: "updatedAt", direction: "desc" };
}

function toSortParam({ key, direction }: SortState<ProductSortKey>): string {
  if (key === "updatedAt") return "-updatedAt";
  if (key === "sku") return "sku";
  return direction === "desc" ? `-${key}` : key;
}

type Editing = { product: AdminProduct | null } | null;

const actionText: Record<
  Exclude<ProductAction["kind"], "removeImage">,
  { title: string; confirm: string; tone: "default" | "danger"; describe: (name: string) => string }
> = {
  activate: {
    title: "Activate product?",
    confirm: "Activate",
    tone: "default",
    describe: (name) =>
      `Activate ${name}? Customers can see it once it is also approved and available.`,
  },
  deactivate: {
    title: "Deactivate product?",
    confirm: "Deactivate",
    tone: "danger",
    describe: (name) => `Deactivate ${name}? Customers will no longer see it or add it to a cart.`,
  },
  approve: {
    title: "Approve product?",
    confirm: "Approve",
    tone: "default",
    describe: (name) => `Approve ${name}? If it is active and available, customers can see it.`,
  },
  reject: {
    title: "Reject product?",
    confirm: "Reject",
    tone: "danger",
    describe: (name) =>
      `Reject ${name}? Customers will not see it. The shop can edit it and submit it again.`,
  },
};

type ConfirmableAction = Exclude<ProductAction, { kind: "removeImage" }>;

/**
 * Product list with filters and management actions. With an admin scope it spans every shop and
 * offers approve/reject; with a shop scope it lists and changes only that shop's products (the
 * server checks the caller owns the shop on every request). `initialShopId` starts an administrator
 * on one shop's products (the Shops page links here with it); the filter can then be changed.
 */
export function ProductCatalogView({
  scope,
  initialShopId,
  initialShopName,
}: {
  scope: ProductScope;
  initialShopId?: string;
  initialShopName?: string;
}) {
  const isAdmin = scope.kind === "admin";
  const presetShopId = isAdmin ? (initialShopId ?? "") : "";
  const [query, setQuery] = useState<ProductQuery>({
    page: 1,
    pageSize: 20,
    status: "all",
    sort: "-updatedAt",
    ...(presetShopId ? { shopId: presetShopId } : {}),
  });
  const [editing, setEditing] = useState<Editing>(null);
  const [imageFor, setImageFor] = useState<AdminProduct | null>(null);
  const [stockFor, setStockFor] = useState<AdminProduct | null>(null);
  const [confirming, setConfirming] = useState<ConfirmableAction | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const products = useProductList(scope, query);
  const categories = useCategoryOptions(scope);
  const shops = useAllShops(isAdmin);
  const action = useProductAction(scope);

  const filterForm = useForm<FilterValues>({
    resolver: zodResolver(filterSchema),
    defaultValues: { ...emptyFilters, shopId: presetShopId },
  });
  // The filter lists the first 100 shops; a shop chosen through a link is offered even if it is not
  // among them, so the applied filter is always visible.
  const presetNotListed =
    presetShopId !== "" && !(shops.data ?? []).some((shop) => shop.id === presetShopId);
  const applyFilters = filterForm.handleSubmit((values) =>
    setQuery((current) => ({ ...current, page: 1, ...values })),
  );
  const clearFilters = () => {
    filterForm.reset(emptyFilters);
    setQuery((current) => ({ ...current, page: 1, ...emptyFilters }));
  };

  const openConfirm = (next: ConfirmableAction) => {
    action.reset();
    setConfirming(next);
  };
  const runConfirmed = () => {
    if (!confirming) return;
    action.mutate(confirming, {
      onSuccess: (saved) => {
        setConfirming(null);
        setNotice(`${saved.name} was updated.`);
      },
    });
  };

  const columns: DataTableColumn<AdminProduct, ProductSortKey>[] = [
    {
      id: "name",
      header: "Product",
      sortKey: "name",
      cell: (product) => (
        <Stack direction="row" spacing={1.5} sx={{ alignItems: "center" }}>
          <ProductImage imageUrl={product.imageUrl} alt="" variant="thumbnail" />
          <Box sx={{ minWidth: 0 }}>
            <Typography component="span" sx={{ fontWeight: 600, display: "block" }}>
              {product.name}
            </Typography>
            <Typography component="span" variant="body2" color="text.secondary">
              SKU {product.sku}
            </Typography>
          </Box>
        </Stack>
      ),
    },
    ...(isAdmin
      ? [
          {
            id: "shop",
            header: "Shop",
            cell: (product: AdminProduct) =>
              product.shopIsActive ? product.shopName : `${product.shopName} (inactive)`,
          },
        ]
      : []),
    {
      id: "category",
      header: "Category",
      cell: (product) =>
        product.categoryIsActive ? product.categoryName : `${product.categoryName} (inactive)`,
    },
    {
      id: "price",
      header: "Price",
      sortKey: "price",
      align: "right",
      cell: (product) => formatMoney(product.price, product.currency),
    },
    {
      id: "status",
      header: "Status",
      cell: (product) => (
        <Stack spacing={0.5} sx={{ alignItems: "flex-start" }}>
          <ActiveChip active={product.isActive} />
          <Typography component="span" variant="body2" color="text.secondary">
            {product.isAvailable ? "Available" : "Unavailable"}
          </Typography>
        </Stack>
      ),
    },
    {
      id: "approval",
      header: "Review",
      cell: (product) => <ApprovalChip status={product.approvalStatus} />,
    },
    {
      id: "visible",
      header: "Customers see it",
      cell: (product) => (product.isCustomerVisible ? "Yes" : "No"),
    },
    {
      id: "actions",
      header: "Actions",
      align: "right",
      cell: (product) => (
        <Box sx={{ display: "flex", gap: 1, justifyContent: "flex-end", flexWrap: "wrap" }}>
          <Button
            size="small"
            variant="outlined"
            aria-label={`Edit ${product.name}`}
            onClick={() => setEditing({ product })}
          >
            Edit
          </Button>
          <Button
            size="small"
            variant="outlined"
            aria-label={`Image for ${product.name}`}
            onClick={() => setImageFor(product)}
          >
            Image
          </Button>
          <Button
            size="small"
            variant="outlined"
            aria-label={`Stock of ${product.name}`}
            onClick={() => setStockFor(product)}
          >
            Stock
          </Button>
          <Button
            size="small"
            variant="outlined"
            color={product.isActive ? "error" : "primary"}
            aria-label={`${product.isActive ? "Deactivate" : "Activate"} ${product.name}`}
            onClick={() =>
              openConfirm({ kind: product.isActive ? "deactivate" : "activate", product })
            }
          >
            {product.isActive ? "Deactivate" : "Activate"}
          </Button>
          {isAdmin ? (
            <PermissionGate allowed={admin}>
              <PermissionAction
                allowed={admin}
                blockedReason={
                  product.approvalStatus === "approved" ? "Already approved." : undefined
                }
              >
                {(disabled) => (
                  <Button
                    size="small"
                    variant="outlined"
                    color="success"
                    disabled={disabled}
                    aria-label={`Approve ${product.name}`}
                    onClick={() => openConfirm({ kind: "approve", product })}
                  >
                    Approve
                  </Button>
                )}
              </PermissionAction>
              <PermissionAction
                allowed={admin}
                blockedReason={
                  product.approvalStatus === "rejected" ? "Already rejected." : undefined
                }
              >
                {(disabled) => (
                  <Button
                    size="small"
                    variant="outlined"
                    color="error"
                    disabled={disabled}
                    aria-label={`Reject ${product.name}`}
                    onClick={() => openConfirm({ kind: "reject", product })}
                  >
                    Reject
                  </Button>
                )}
              </PermissionAction>
            </PermissionGate>
          ) : null}
        </Box>
      ),
    },
  ];

  const confirmText = confirming ? actionText[confirming.kind] : null;

  return (
    <>
      <Box sx={{ display: "flex", justifyContent: "flex-end", mb: 2 }}>
        <Button
          variant="contained"
          startIcon={<AddIcon />}
          onClick={() => setEditing({ product: null })}
        >
          New product
        </Button>
      </Box>
      {notice ? (
        <Alert severity="success" role="status" onClose={() => setNotice(null)} sx={{ mb: 2 }}>
          {notice}
        </Alert>
      ) : null}

      <SearchFilterBar label="Filter products" onSubmit={applyFilters} onReset={clearFilters}>
        <FilterField grow={2}>
          <FormTextField
            control={filterForm.control}
            name="search"
            label="Search by name or SKU"
            size="small"
          />
        </FilterField>
        {isAdmin ? (
          <FilterField>
            <FormTextField
              control={filterForm.control}
              name="shopId"
              label="Shop"
              size="small"
              select
              disabled={shops.isPending || shops.isError}
              helperText={shops.isError ? "Shops could not be loaded." : undefined}
            >
              <MenuItem value="">All shops</MenuItem>
              {presetNotListed ? (
                <MenuItem value={presetShopId}>{initialShopName ?? "Selected shop"}</MenuItem>
              ) : null}
              {(shops.data ?? []).map((shop) => (
                <MenuItem key={shop.id} value={shop.id}>
                  {shop.name}
                </MenuItem>
              ))}
            </FormTextField>
          </FilterField>
        ) : null}
        <FilterField>
          <FormTextField
            control={filterForm.control}
            name="categoryId"
            label="Category"
            size="small"
            select
            disabled={categories.isPending || categories.isError}
            helperText={categories.isError ? "Categories could not be loaded." : undefined}
          >
            <MenuItem value="">All categories</MenuItem>
            {(categories.data ?? []).map((category) => (
              <MenuItem key={category.id} value={category.id}>
                {category.name}
              </MenuItem>
            ))}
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
        <FilterField>
          <FormTextField
            control={filterForm.control}
            name="approval"
            label="Review"
            size="small"
            select
          >
            <MenuItem value="">Any review state</MenuItem>
            {(Object.keys(approvalLabels) as ApprovalStatus[]).map((status) => (
              <MenuItem key={status} value={status}>
                {approvalLabels[status]}
              </MenuItem>
            ))}
          </FormTextField>
        </FilterField>
      </SearchFilterBar>

      <Card>
        <DataTable
          label="Products"
          columns={columns}
          rows={products.data?.items}
          getRowId={(product) => product.id}
          isPending={products.isPending}
          isFetching={products.isFetching && !products.isPending}
          error={products.isError ? products.error : undefined}
          onRetry={() => void products.refetch()}
          emptyTitle="No products found"
          emptyMessage="Try different filters, or create a product."
          sort={toSortState(query.sort)}
          onSortChange={(sort) =>
            setQuery((current) => ({ ...current, page: 1, sort: toSortParam(sort) }))
          }
          pagination={{
            page: query.page,
            pageSize: query.pageSize,
            totalCount: products.data?.totalCount ?? 0,
            onPageChange: (page) => setQuery((current) => ({ ...current, page })),
            onPageSizeChange: (pageSize) =>
              setQuery((current) => ({ ...current, page: 1, pageSize })),
          }}
          minWidth={isAdmin ? 1260 : 1120}
        />
      </Card>

      {editing ? (
        <ProductFormDialog
          key={editing.product?.id ?? "new"}
          scope={scope}
          product={editing.product}
          onClose={(saved) => {
            setEditing(null);
            if (saved) setNotice(`${saved.name} was saved.`);
          }}
        />
      ) : null}

      {imageFor ? (
        <ProductImageDialog
          key={imageFor.id}
          scope={scope}
          product={imageFor}
          onClose={(saved) => {
            setImageFor(null);
            if (saved) setNotice(`The image of ${saved.name} was updated.`);
          }}
        />
      ) : null}

      {stockFor ? (
        <InventoryDrawer
          key={stockFor.id}
          scope={scope}
          product={stockFor}
          onClose={() => setStockFor(null)}
        />
      ) : null}

      <ConfirmDialog
        open={confirming !== null}
        title={confirmText?.title ?? ""}
        description={
          confirming && confirmText ? confirmText.describe(confirming.product.name) : null
        }
        confirmLabel={confirmText?.confirm ?? ""}
        tone={confirmText?.tone}
        pending={action.isPending}
        error={action.error}
        onConfirm={runConfirmed}
        onClose={() => setConfirming(null)}
      />
    </>
  );
}
