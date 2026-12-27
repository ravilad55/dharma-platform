import AddIcon from "@mui/icons-material/Add";
import Alert from "@mui/material/Alert";
import Box from "@mui/material/Box";
import Button from "@mui/material/Button";
import Card from "@mui/material/Card";
import FormControlLabel from "@mui/material/FormControlLabel";
import Link from "@mui/material/Link";
import MenuItem from "@mui/material/MenuItem";
import Switch from "@mui/material/Switch";
import TextField from "@mui/material/TextField";
import { useState } from "react";
import { Link as RouterLink, useNavigate } from "react-router";

import { DataTable, type DataTableColumn } from "@/components/DataTable";
import { PageHeader } from "@/components/PageHeader";
import { formatDate } from "@/features/shops/format";

import { foodAdminApi } from "../api";
import { ApplicationDialog } from "../ApplicationDialog";
import { BusinessStatusChip } from "../FoodChips";
import { useBusinessesWithoutOwner, useFoodBusinesses } from "../hooks";
import { businessStatusLabels, labelOf, options, rejectionReasonLabels } from "../labels";
import type { FoodBusinessListItem, FoodBusinessQuery } from "../types";
import { businessPath } from "./paths";

const columns: DataTableColumn<FoodBusinessListItem>[] = [
  {
    id: "name",
    header: "Business",
    cell: (business) => (
      <Box sx={{ maxWidth: 320, overflowWrap: "anywhere" }}>
        <Link
          component={RouterLink}
          to={businessPath(business.id)}
          underline="hover"
          sx={{ fontWeight: 600 }}
        >
          {business.displayName}
        </Link>
      </Box>
    ),
  },
  {
    id: "legalName",
    header: "Legal name",
    cell: (business) => (
      <Box sx={{ maxWidth: 280, overflowWrap: "anywhere" }}>{business.legalName}</Box>
    ),
  },
  {
    id: "status",
    header: "Status",
    cell: (business) => (
      <BusinessStatusChip status={business.status} archived={business.isArchived} />
    ),
  },
  {
    id: "rejection",
    header: "Rejection reason",
    cell: (business) =>
      business.rejectionReason ? labelOf(rejectionReasonLabels, business.rejectionReason) : "—",
  },
  {
    id: "applied",
    header: "Applied on",
    cell: (business) => formatDate(business.appliedAtUtc),
  },
];

/** Businesses that lost their last owner who can sign in, for example by a deactivated account. */
function OwnerAlerts({ businesses }: { businesses: FoodBusinessListItem[] }) {
  const alerts = useBusinessesWithoutOwner().data ?? [];
  if (alerts.length === 0) return null;
  const nameOf = (id: string, index: number) =>
    businesses.find((business) => business.id === id)?.displayName ?? `business ${index + 1}`;
  return (
    <Alert severity="warning" role="note" sx={{ mb: 2 }}>
      {alerts.length === 1
        ? "One business has no owner who can sign in: "
        : `${alerts.length} businesses have no owner who can sign in: `}
      {alerts.map(({ businessId }, index) => (
        <span key={businessId}>
          {index > 0 ? ", " : ""}
          <Link component={RouterLink} to={businessPath(businessId)}>
            {nameOf(businessId, index)}
          </Link>
        </span>
      ))}
    </Alert>
  );
}

/** Administrators' list of food businesses and applications, oldest application first. */
export function FoodBusinessesPage() {
  const navigate = useNavigate();
  const [query, setQuery] = useState<FoodBusinessQuery>({
    status: "",
    archived: false,
    page: 1,
    pageSize: 20,
  });
  const [name, setName] = useState("");
  const [creating, setCreating] = useState(false);
  const businesses = useFoodBusinesses(query);
  const page = businesses.data;

  // The API has no search. A name is therefore looked for only when every result is on this page:
  // otherwise "nothing found" could be wrong.
  const complete =
    page !== undefined && !businesses.isPlaceholderData && page.items.length === page.totalCount;
  const term = complete ? name.trim().toLocaleLowerCase() : "";
  const rows = page?.items.filter(({ displayName, legalName }) =>
    `${displayName}\n${legalName}`.toLocaleLowerCase().includes(term),
  );

  if (page && !businesses.isPlaceholderData) {
    const lastPage = Math.max(1, Math.ceil(page.totalCount / query.pageSize));
    if (query.page > lastPage) setQuery({ ...query, page: lastPage });
  }

  return (
    <>
      <PageHeader
        title="Food businesses"
        description="Restaurants and cloud kitchens, with their applications."
        actions={
          <Button variant="contained" startIcon={<AddIcon />} onClick={() => setCreating(true)}>
            New application
          </Button>
        }
      />
      <OwnerAlerts businesses={page?.items ?? []} />
      <Card
        role="search"
        aria-label="Filter food businesses"
        sx={{ mb: 2, p: 2, display: "flex", flexWrap: "wrap", gap: 2, alignItems: "flex-start" }}
      >
        <Box sx={{ flex: "2 1 240px" }}>
          <TextField
            label="Find by name"
            size="small"
            value={name}
            disabled={page !== undefined && !complete}
            onChange={(event) => setName(event.target.value)}
            helperText={
              page !== undefined && !complete && !businesses.isPlaceholderData
                ? "Available when all results fit on one page. Choose a status or more rows per page."
                : "Display name or legal name."
            }
          />
        </Box>
        <Box sx={{ flex: "1 1 200px" }}>
          <TextField
            label="Status"
            size="small"
            select
            value={query.status}
            onChange={(event) =>
              setQuery((current) => ({
                ...current,
                page: 1,
                status: event.target.value as FoodBusinessQuery["status"],
              }))
            }
            slotProps={{ select: { displayEmpty: true }, inputLabel: { shrink: true } }}
          >
            <MenuItem value="">All statuses</MenuItem>
            {options(businessStatusLabels).map(({ value, label }) => (
              <MenuItem key={value} value={value}>
                {label}
              </MenuItem>
            ))}
          </TextField>
        </Box>
        <FormControlLabel
          control={
            <Switch
              checked={query.archived}
              onChange={(_, archived) => setQuery((current) => ({ ...current, page: 1, archived }))}
            />
          }
          label="Show archived ones"
        />
      </Card>
      <Card>
        <DataTable
          label="Food businesses"
          columns={columns}
          rows={rows}
          getRowId={(business) => business.id}
          isPending={businesses.isPending}
          isFetching={businesses.isFetching && !businesses.isPending}
          error={businesses.isError ? businesses.error : undefined}
          onRetry={() => void businesses.refetch()}
          emptyTitle="No food businesses found"
          emptyMessage="Change the filters, or enter an application."
          pagination={{
            page: query.page,
            pageSize: query.pageSize,
            totalCount: term ? (rows?.length ?? 0) : (page?.totalCount ?? 0),
            pageSizeOptions: [20, 50, 100],
            onPageChange: (next) => setQuery((current) => ({ ...current, page: next })),
            onPageSizeChange: (pageSize) =>
              setQuery((current) => ({ ...current, page: 1, pageSize })),
          }}
          minWidth={800}
        />
      </Card>
      {creating ? (
        <ApplicationDialog
          chooseOwner
          run={(input, ownerUserId) =>
            foodAdminApi.createBusiness({ ...input, ownerUserId: ownerUserId! })
          }
          onCreated={(id) => void navigate(businessPath(id))}
          onClose={() => setCreating(false)}
        />
      ) : null}
    </>
  );
}
