import { zodResolver } from "@hookform/resolvers/zod";
import Box from "@mui/material/Box";
import Button from "@mui/material/Button";
import Card from "@mui/material/Card";
import Chip from "@mui/material/Chip";
import MenuItem from "@mui/material/MenuItem";
import Stack from "@mui/material/Stack";
import Typography from "@mui/material/Typography";
import { useState } from "react";
import { useForm } from "react-hook-form";
import { z } from "zod";

import { ConfirmDialog } from "@/components/ConfirmDialog";
import { DataTable, type DataTableColumn, type SortState } from "@/components/DataTable";
import { FormTextField } from "@/components/FormTextField";
import { InfoNotice } from "@/components/InfoNotice";
import { PageHeader } from "@/components/PageHeader";
import { PermissionAction } from "@/components/PermissionGate";
import { FilterField, SearchFilterBar } from "@/components/SearchFilterBar";
import { useAuth } from "@/features/auth/authContext";
import { administratorExtras, PortalRole, roleLabels } from "@/features/auth/roles";

import { useAdminUsers, useChangeRole } from "./hooks";
import type { AdminUser, AdminUserQuery, AdminUserSortKey, RoleChange } from "./types";

/** Same limits as AdminUserQuery on the server: search ≤ 100 characters. */
const filterSchema = z.object({
  search: z.string().trim().max(100, "Use 100 characters or fewer."),
  role: z.string(),
});
type FilterValues = z.infer<typeof filterSchema>;

/** Roles an administrator can grant or remove (the server accepts only these). */
const manageableRoles = [
  PortalRole.Admin,
  PortalRole.PoojaShop,
  PortalRole.ContentApprover,
  PortalRole.BookingContact,
] as const;
const admin = [PortalRole.Admin] as const;

const roleFilterOptions = [
  { value: "", label: "All roles" },
  { value: PortalRole.Admin, label: roleLabels.ADMIN },
  { value: PortalRole.PoojaShop, label: roleLabels.POOJA_SHOP },
  { value: PortalRole.ContentApprover, label: roleLabels.CONTENT_APPROVER },
  { value: PortalRole.BookingContact, label: roleLabels.BOOKING_CONTACT },
  { value: "CUSTOMER", label: "Customer" },
];

function roleLabel(code: string): string {
  return code in roleLabels
    ? roleLabels[code as PortalRole]
    : code === "CUSTOMER"
      ? "Customer"
      : code;
}

function toSortState(sort: string): SortState<AdminUserSortKey> {
  const direction = sort.startsWith("-") ? "desc" : "asc";
  const key = sort.replace(/^-/, "") === "name" ? "name" : "createdAt";
  return { key, direction };
}

function toSortParam({ key, direction }: SortState<AdminUserSortKey>): string {
  return direction === "desc" ? `-${key}` : key;
}

const dateFormat = new Intl.DateTimeFormat(undefined, { dateStyle: "medium" });

export function AccessControlPage() {
  const { user: currentUser } = useAuth();
  const [query, setQuery] = useState<AdminUserQuery>({ page: 1, pageSize: 20, sort: "-createdAt" });
  const [pending, setPending] = useState<RoleChange | null>(null);
  const users = useAdminUsers(query);
  const changeRole = useChangeRole();

  const filterForm = useForm<FilterValues>({
    resolver: zodResolver(filterSchema),
    defaultValues: { search: "", role: "" },
  });

  const applyFilters = filterForm.handleSubmit((values) =>
    setQuery((current) => ({ ...current, page: 1, search: values.search, role: values.role })),
  );
  const clearFilters = () => {
    filterForm.reset();
    setQuery((current) => ({ ...current, page: 1, search: "", role: "" }));
  };

  const openChange = (change: RoleChange) => {
    changeRole.reset();
    setPending(change);
  };
  const closeChange = () => setPending(null);
  const confirmChange = () => {
    if (!pending) return;
    changeRole.mutate(pending, { onSuccess: () => setPending(null) });
  };

  const columns: DataTableColumn<AdminUser, AdminUserSortKey>[] = [
    {
      id: "name",
      header: "Name",
      sortKey: "name",
      cell: (user) => (
        <Typography component="span" sx={{ fontWeight: 600 }}>
          {user.displayName ?? "Unnamed user"}
          {user.id === currentUser?.id ? " (you)" : ""}
        </Typography>
      ),
    },
    { id: "phone", header: "Phone", cell: (user) => user.maskedPhone },
    {
      id: "status",
      header: "Status",
      cell: (user) => (
        <Chip
          size="small"
          variant="outlined"
          label={user.isActive ? "Active" : "Inactive"}
          color={user.isActive ? "success" : "default"}
        />
      ),
    },
    {
      id: "roles",
      header: "Roles",
      cell: (user) =>
        user.roles.length === 0 ? (
          <Typography component="span" color="text.secondary">
            None
          </Typography>
        ) : (
          <Stack direction="row" spacing={0.5} sx={{ flexWrap: "wrap", gap: 0.5 }}>
            {user.roles.map((code) => (
              <Chip key={code} size="small" label={roleLabel(code)} />
            ))}
          </Stack>
        ),
    },
    {
      id: "createdAt",
      header: "Joined",
      sortKey: "createdAt",
      cell: (user) => dateFormat.format(new Date(user.createdAtUtc)),
    },
    {
      id: "actions",
      header: "Actions",
      align: "right",
      cell: (user) => (
        <Box sx={{ display: "flex", gap: 1, justifyContent: "flex-end", flexWrap: "wrap" }}>
          {manageableRoles.map((code) => {
            const has = user.roles.includes(code);
            const action = has ? "remove" : "assign";
            const blockedReason =
              action === "assign" && user.id === currentUser?.id
                ? "You cannot grant roles to yourself."
                : action === "assign" && !user.isActive
                  ? "Roles cannot be granted to an inactive account."
                  : action === "assign" &&
                      administratorExtras.includes(code) &&
                      !user.roles.includes(PortalRole.Admin)
                    ? "Only an administrator can have this right. Grant that role first."
                    : undefined;
            const label = `${has ? "Remove" : "Grant"} ${roleLabels[code]}`;
            return (
              <PermissionAction key={code} allowed={admin} blockedReason={blockedReason}>
                {(disabled) => (
                  <Button
                    size="small"
                    variant="outlined"
                    color={has ? "error" : "primary"}
                    disabled={disabled}
                    aria-label={`${label} for ${user.displayName ?? user.maskedPhone}`}
                    onClick={() => openChange({ user, roleCode: code, action })}
                  >
                    {label}
                  </Button>
                )}
              </PermissionAction>
            );
          })}
        </Box>
      ),
    },
  ];

  const pendingName = pending ? (pending.user.displayName ?? pending.user.maskedPhone) : "";
  const isSelfRemoval = pending?.action === "remove" && pending.user.id === currentUser?.id;

  return (
    <>
      <PageHeader
        title="Roles & permissions"
        description="Grant and remove administrator, Pooja shop owner and content approver access."
      />
      <InfoNotice>
        Changes apply on the user&apos;s next request and are recorded in the audit log. You cannot
        grant roles to yourself, and at least one active administrator must remain.
      </InfoNotice>

      <SearchFilterBar label="Filter users" onSubmit={applyFilters} onReset={clearFilters}>
        <FilterField grow={2}>
          <FormTextField
            control={filterForm.control}
            name="search"
            label="Search by name or full phone (+91…)"
            size="small"
          />
        </FilterField>
        <FilterField>
          <FormTextField control={filterForm.control} name="role" label="Role" size="small" select>
            {roleFilterOptions.map((option) => (
              <MenuItem key={option.value} value={option.value}>
                {option.label}
              </MenuItem>
            ))}
          </FormTextField>
        </FilterField>
      </SearchFilterBar>

      <Card>
        <DataTable
          label="Users"
          columns={columns}
          rows={users.data?.items}
          getRowId={(user) => user.id}
          isPending={users.isPending}
          isFetching={users.isFetching && !users.isPending}
          error={users.isError ? users.error : undefined}
          onRetry={() => void users.refetch()}
          emptyTitle="No users found"
          emptyMessage="Try a different search or role."
          sort={toSortState(query.sort)}
          onSortChange={(sort) =>
            setQuery((current) => ({ ...current, page: 1, sort: toSortParam(sort) }))
          }
          pagination={{
            page: query.page,
            pageSize: query.pageSize,
            totalCount: users.data?.totalCount ?? 0,
            onPageChange: (page) => setQuery((current) => ({ ...current, page })),
            onPageSizeChange: (pageSize) =>
              setQuery((current) => ({ ...current, page: 1, pageSize })),
          }}
          minWidth={900}
        />
      </Card>

      <ConfirmDialog
        open={pending !== null}
        title={pending?.action === "assign" ? "Grant role?" : "Remove role?"}
        description={
          pending ? (
            <>
              {pending.action === "assign" ? "Grant" : "Remove"}{" "}
              <strong>{roleLabel(pending.roleCode)}</strong>{" "}
              {pending.action === "assign" ? "to" : "from"} <strong>{pendingName}</strong>?
              {isSelfRemoval ? " You will lose this access immediately." : ""}
            </>
          ) : null
        }
        confirmLabel={pending?.action === "assign" ? "Grant role" : "Remove role"}
        tone={pending?.action === "remove" ? "danger" : "default"}
        pending={changeRole.isPending}
        error={changeRole.error}
        onConfirm={confirmChange}
        onClose={closeChange}
      />
    </>
  );
}
