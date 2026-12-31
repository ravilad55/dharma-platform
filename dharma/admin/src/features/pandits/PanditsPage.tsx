import AddIcon from "@mui/icons-material/Add";
import Box from "@mui/material/Box";
import Button from "@mui/material/Button";
import Card from "@mui/material/Card";
import Link from "@mui/material/Link";
import MenuItem from "@mui/material/MenuItem";
import TextField from "@mui/material/TextField";
import { useEffect, useState } from "react";
import { Link as RouterLink, useNavigate, useSearchParams } from "react-router";

import { DataTable, type DataTableColumn } from "@/components/DataTable";
import { PageHeader } from "@/components/PageHeader";
import { labelOf, options } from "@/features/food/labels";
import { formatDate } from "@/features/shops/format";

import { usePandits } from "./hooks";
import { missingLabels, providerStatusLabels, verificationStatusLabels } from "./labels";
import { ProviderStatusChip, VerificationStatusChip } from "./PanditChips";
import { panditPath } from "./paths";
import { CreatePanditDialog } from "./ProfileDialogs";
import { pageSizes, readQuery, searchLimit, writeQuery } from "./rules";
import type { PanditListItem, PanditQuery } from "./types";

const columns: DataTableColumn<PanditListItem>[] = [
  {
    id: "name",
    header: "Pandit",
    cell: ({ id, displayName }) => (
      <Box sx={{ maxWidth: 320, overflowWrap: "anywhere" }}>
        <Link component={RouterLink} to={panditPath(id)} underline="hover" sx={{ fontWeight: 600 }}>
          {displayName}
        </Link>
      </Box>
    ),
  },
  { id: "place", header: "City and state", cell: ({ city, state }) => `${city}, ${state}` },
  {
    id: "status",
    header: "Status",
    cell: ({ providerStatus }) => <ProviderStatusChip status={providerStatus} />,
  },
  {
    id: "verification",
    header: "Verification",
    cell: ({ verificationStatus }) => <VerificationStatusChip status={verificationStatus} />,
  },
  {
    id: "missing",
    header: "Still missing",
    cell: ({ missing }) =>
      missing.length > 0 ? missing.map((code) => labelOf(missingLabels, code)).join(", ") : "—",
  },
  { id: "created", header: "Created on", cell: ({ createdAtUtc }) => formatDate(createdAtUtc) },
];

/** Administrators' list of Pandits, the newest first. */
export function PanditsPage() {
  const navigate = useNavigate();
  const [params, setParams] = useSearchParams();
  const query = readQuery(params);
  const [creating, setCreating] = useState(false);
  const pandits = usePandits(query);
  const page = pandits.data;
  const change = (next: Partial<PanditQuery>) =>
    setParams(writeQuery({ ...query, page: 1, ...next }), { replace: true });

  const lastPage =
    page && !pandits.isPlaceholderData
      ? Math.max(1, Math.ceil(page.totalCount / query.pageSize))
      : undefined;
  const beyond = lastPage !== undefined && query.page > lastPage;
  useEffect(() => {
    if (beyond) {
      setParams((current) => writeQuery({ ...readQuery(current), page: lastPage }), {
        replace: true,
      });
    }
  }, [beyond, lastPage, setParams]);

  return (
    <>
      <PageHeader
        title="Pandits"
        description="Profiles, verification and accounts of Pandits."
        actions={
          <Button variant="contained" startIcon={<AddIcon />} onClick={() => setCreating(true)}>
            New Pandit
          </Button>
        }
      />
      <Card
        role="search"
        aria-label="Filter Pandits"
        sx={{ mb: 2, p: 2, display: "flex", flexWrap: "wrap", gap: 2, alignItems: "flex-start" }}
      >
        <SearchField
          // A new address, for example after "Back", brings its own text.
          key={query.search}
          value={query.search}
          onSearch={(search) => change({ search })}
        />
        <StatusFilter
          label="Status"
          all="All statuses"
          labels={providerStatusLabels}
          value={query.providerStatus}
          onChange={(providerStatus) => change({ providerStatus })}
        />
        <StatusFilter
          label="Verification"
          all="All verifications"
          labels={verificationStatusLabels}
          value={query.verificationStatus}
          onChange={(verificationStatus) => change({ verificationStatus })}
        />
      </Card>
      <Card>
        <DataTable
          label="Pandits"
          columns={columns}
          rows={page?.items}
          getRowId={(pandit) => pandit.id}
          isPending={pandits.isPending}
          isFetching={pandits.isFetching && !pandits.isPending}
          error={pandits.isError ? pandits.error : undefined}
          onRetry={() => void pandits.refetch()}
          emptyTitle="No Pandits found"
          emptyMessage="Change the search or the filters, or create a Pandit."
          pagination={{
            page: query.page,
            pageSize: query.pageSize,
            totalCount: page?.totalCount ?? 0,
            pageSizeOptions: pageSizes,
            onPageChange: (next) => change({ page: next }),
            onPageSizeChange: (pageSize) => change({ pageSize }),
          }}
          minWidth={860}
        />
      </Card>
      {creating ? (
        <CreatePanditDialog
          onCreated={(id) => void navigate(panditPath(id))}
          onClose={() => setCreating(false)}
        />
      ) : null}
    </>
  );
}

/** Searches when the user presses Enter or the button, so that a half-typed word is not looked for. */
function SearchField({ value, onSearch }: { value: string; onSearch: (value: string) => void }) {
  const [text, setText] = useState(value);
  return (
    <Box
      component="form"
      sx={{ flex: "2 1 280px", display: "flex", gap: 1, alignItems: "flex-start" }}
      onSubmit={(event: React.FormEvent) => {
        event.preventDefault();
        onSearch(text.trim());
      }}
    >
      <TextField
        label="Search"
        size="small"
        value={text}
        onChange={(event) => setText(event.target.value)}
        helperText="Display name, city or state."
        slotProps={{ htmlInput: { maxLength: searchLimit, autoComplete: "off" } }}
      />
      <Button type="submit" variant="outlined">
        Search
      </Button>
    </Box>
  );
}

function StatusFilter<TCode extends string>({
  label,
  all,
  labels,
  value,
  onChange,
}: {
  label: string;
  all: string;
  labels: Record<TCode, string>;
  value: TCode | "";
  onChange: (value: TCode | "") => void;
}) {
  return (
    <Box sx={{ flex: "1 1 180px" }}>
      <TextField
        label={label}
        size="small"
        select
        value={value}
        onChange={(event) => onChange(event.target.value as TCode | "")}
        slotProps={{ select: { displayEmpty: true }, inputLabel: { shrink: true } }}
      >
        <MenuItem value="">{all}</MenuItem>
        {options(labels).map((option) => (
          <MenuItem key={option.value} value={option.value}>
            {option.label}
          </MenuItem>
        ))}
      </TextField>
    </Box>
  );
}
