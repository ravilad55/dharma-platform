import { zodResolver } from "@hookform/resolvers/zod";
import AddIcon from "@mui/icons-material/Add";
import Alert from "@mui/material/Alert";
import Box from "@mui/material/Box";
import Button from "@mui/material/Button";
import Card from "@mui/material/Card";
import MenuItem from "@mui/material/MenuItem";
import Typography from "@mui/material/Typography";
import { useState } from "react";
import { useForm } from "react-hook-form";
import { z } from "zod";

import { ConfirmDialog } from "@/components/ConfirmDialog";
import { DataTable, type DataTableColumn, type SortState } from "@/components/DataTable";
import { FormTextField } from "@/components/FormTextField";
import { PageHeader } from "@/components/PageHeader";
import { PermissionAction } from "@/components/PermissionGate";
import { FilterField, SearchFilterBar } from "@/components/SearchFilterBar";
import { PortalRole } from "@/features/auth/roles";

import { CategoryFormDialog } from "./CategoryFormDialog";
import { useAdminCategories, useSetCategoryActive } from "./hooks";
import { ActiveChip } from "./StatusChips";
import type { AdminCategory, CategoryQuery, CategorySortKey, StatusFilter } from "./types";

/** Same limits as AdminCategoryQuery on the server: search ≤ 100 characters. */
const filterSchema = z.object({
  search: z.string().trim().max(100, "Use 100 characters or fewer."),
  status: z.enum(["all", "active", "inactive"]),
});
type FilterValues = z.infer<typeof filterSchema>;

const admin = [PortalRole.Admin] as const;

const statusOptions: { value: StatusFilter; label: string }[] = [
  { value: "all", label: "All statuses" },
  { value: "active", label: "Active" },
  { value: "inactive", label: "Inactive" },
];

/** The server's sort values: sortOrder, name, -name, -updatedAt. */
function toSortState(sort: string): SortState<CategorySortKey> {
  if (sort === "-name") return { key: "name", direction: "desc" };
  if (sort === "name") return { key: "name", direction: "asc" };
  if (sort === "-updatedAt") return { key: "updatedAt", direction: "desc" };
  return { key: "sortOrder", direction: "asc" };
}

function toSortParam({ key, direction }: SortState<CategorySortKey>): string {
  if (key === "name") return direction === "desc" ? "-name" : "name";
  if (key === "updatedAt") return "-updatedAt";
  return "sortOrder";
}

const dateFormat = new Intl.DateTimeFormat(undefined, { dateStyle: "medium" });

type Editing = { category: AdminCategory | null } | null;
type Toggle = { category: AdminCategory; active: boolean } | null;

export function CategoriesPage() {
  const [query, setQuery] = useState<CategoryQuery>({
    page: 1,
    pageSize: 20,
    status: "all",
    sort: "sortOrder",
  });
  const [editing, setEditing] = useState<Editing>(null);
  const [toggle, setToggle] = useState<Toggle>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const categories = useAdminCategories(query);
  const setActive = useSetCategoryActive();

  const filterForm = useForm<FilterValues>({
    resolver: zodResolver(filterSchema),
    defaultValues: { search: "", status: "all" },
  });
  const applyFilters = filterForm.handleSubmit((values) =>
    setQuery((current) => ({ ...current, page: 1, ...values })),
  );
  const clearFilters = () => {
    filterForm.reset();
    setQuery((current) => ({ ...current, page: 1, search: "", status: "all" }));
  };

  const openToggle = (category: AdminCategory) => {
    setActive.reset();
    setToggle({ category, active: !category.isActive });
  };
  const confirmToggle = () => {
    if (!toggle) return;
    setActive.mutate(toggle, {
      onSuccess: (saved) => {
        setToggle(null);
        setNotice(`${saved.name} is now ${saved.isActive ? "active" : "inactive"}.`);
      },
    });
  };

  const columns: DataTableColumn<AdminCategory, CategorySortKey>[] = [
    {
      id: "name",
      header: "Name",
      sortKey: "name",
      cell: (category) => (
        <>
          <Typography component="span" sx={{ fontWeight: 600, display: "block" }}>
            {category.name}
          </Typography>
          {category.description ? (
            <Typography component="span" variant="body2" color="text.secondary">
              {category.description}
            </Typography>
          ) : null}
        </>
      ),
    },
    {
      id: "status",
      header: "Status",
      cell: (category) => <ActiveChip active={category.isActive} />,
    },
    {
      id: "products",
      header: "Products (active)",
      align: "right",
      cell: (category) => `${category.productCount} (${category.activeProductCount})`,
    },
    {
      id: "sortOrder",
      header: "Display order",
      sortKey: "sortOrder",
      align: "right",
      cell: (c) => c.sortOrder,
    },
    {
      id: "updatedAt",
      header: "Last changed",
      sortKey: "updatedAt",
      cell: (category) => dateFormat.format(new Date(category.updatedAtUtc)),
    },
    {
      id: "actions",
      header: "Actions",
      align: "right",
      cell: (category) => (
        <Box sx={{ display: "flex", gap: 1, justifyContent: "flex-end", flexWrap: "wrap" }}>
          <PermissionAction allowed={admin}>
            {(disabled) => (
              <Button
                size="small"
                variant="outlined"
                disabled={disabled}
                aria-label={`Edit ${category.name}`}
                onClick={() => setEditing({ category })}
              >
                Edit
              </Button>
            )}
          </PermissionAction>
          <PermissionAction allowed={admin}>
            {(disabled) => (
              <Button
                size="small"
                variant="outlined"
                color={category.isActive ? "error" : "primary"}
                disabled={disabled}
                aria-label={`${category.isActive ? "Deactivate" : "Activate"} ${category.name}`}
                onClick={() => openToggle(category)}
              >
                {category.isActive ? "Deactivate" : "Activate"}
              </Button>
            )}
          </PermissionAction>
        </Box>
      ),
    },
  ];

  return (
    <>
      <PageHeader
        title="Product categories"
        description="Pooja Samagri categories, including inactive ones."
        actions={
          <PermissionAction allowed={admin}>
            {(disabled) => (
              <Button
                variant="contained"
                startIcon={<AddIcon />}
                disabled={disabled}
                onClick={() => setEditing({ category: null })}
              >
                New category
              </Button>
            )}
          </PermissionAction>
        }
      />
      {notice ? (
        <Alert severity="success" role="status" onClose={() => setNotice(null)} sx={{ mb: 2 }}>
          {notice}
        </Alert>
      ) : null}

      <SearchFilterBar label="Filter categories" onSubmit={applyFilters} onReset={clearFilters}>
        <FilterField grow={2}>
          <FormTextField
            control={filterForm.control}
            name="search"
            label="Search by name"
            size="small"
          />
        </FilterField>
        <FilterField>
          <FormTextField
            control={filterForm.control}
            name="status"
            label="Status"
            size="small"
            select
          >
            {statusOptions.map((option) => (
              <MenuItem key={option.value} value={option.value}>
                {option.label}
              </MenuItem>
            ))}
          </FormTextField>
        </FilterField>
      </SearchFilterBar>

      <Card>
        <DataTable
          label="Categories"
          columns={columns}
          rows={categories.data?.items}
          getRowId={(category) => category.id}
          isPending={categories.isPending}
          isFetching={categories.isFetching && !categories.isPending}
          error={categories.isError ? categories.error : undefined}
          onRetry={() => void categories.refetch()}
          emptyTitle="No categories found"
          emptyMessage="Try a different search or status, or create a category."
          sort={toSortState(query.sort)}
          onSortChange={(sort) =>
            setQuery((current) => ({ ...current, page: 1, sort: toSortParam(sort) }))
          }
          pagination={{
            page: query.page,
            pageSize: query.pageSize,
            totalCount: categories.data?.totalCount ?? 0,
            onPageChange: (page) => setQuery((current) => ({ ...current, page })),
            onPageSizeChange: (pageSize) =>
              setQuery((current) => ({ ...current, page: 1, pageSize })),
          }}
          minWidth={860}
        />
      </Card>

      {editing ? (
        <CategoryFormDialog
          key={editing.category?.id ?? "new"}
          category={editing.category}
          onClose={(saved) => {
            setEditing(null);
            if (saved) setNotice(`${saved.name} was saved.`);
          }}
        />
      ) : null}

      <ConfirmDialog
        open={toggle !== null}
        title={toggle?.active ? "Activate category?" : "Deactivate category?"}
        description={
          toggle ? (
            toggle.active ? (
              <>
                Activate <strong>{toggle.category.name}</strong>? Its approved, active products
                become visible to customers again.
              </>
            ) : (
              <>
                Deactivate <strong>{toggle.category.name}</strong>? Customers will no longer see the
                category or its {toggle.category.activeProductCount} active product(s). The products
                themselves are not changed.
              </>
            )
          ) : null
        }
        confirmLabel={toggle?.active ? "Activate" : "Deactivate"}
        tone={toggle?.active ? "default" : "danger"}
        pending={setActive.isPending}
        error={setActive.error}
        onConfirm={confirmToggle}
        onClose={() => setToggle(null)}
      />
    </>
  );
}
