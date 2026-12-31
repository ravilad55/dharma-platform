import AddIcon from "@mui/icons-material/Add";
import Box from "@mui/material/Box";
import Button from "@mui/material/Button";
import Card from "@mui/material/Card";
import Link from "@mui/material/Link";
import MenuItem from "@mui/material/MenuItem";
import TextField from "@mui/material/TextField";
import Typography from "@mui/material/Typography";
import { useEffect, useState } from "react";
import { Link as RouterLink, useSearchParams } from "react-router";

import { DataTable, type DataTableColumn } from "@/components/DataTable";
import { PageHeader } from "@/components/PageHeader";
import { options } from "@/features/food/labels";
import { formatPaise } from "@/features/food/menu/money";
import { formatDate } from "@/features/shops/format";

import { usePoojaCategories, usePoojas } from "./hooks";
import { statusLabels } from "./labels";
import { newPoojaPath, poojaPath } from "./paths";
import { PublicationChip, RevisionChip } from "./PoojaChips";
import { formatDuration, limits, pageSizes, readQuery, writeQuery } from "./rules";
import type { PoojaListItem, PoojaQuery, PoojaStatus } from "./types";

/** The Pooja catalogue for administrators, the latest change first. */
export function PoojasPage() {
  const [params, setParams] = useSearchParams();
  const query = readQuery(params);
  const poojas = usePoojas(query);
  const categories = usePoojaCategories();
  const page = poojas.data;
  const change = (next: Partial<PoojaQuery>) =>
    setParams(writeQuery({ ...query, page: 1, ...next }), { replace: true });

  const lastPage =
    page && !poojas.isPlaceholderData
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

  const columns: DataTableColumn<PoojaListItem>[] = [
    {
      id: "name",
      header: "Pooja",
      cell: ({ id, name, categoryId }) => (
        <Box sx={{ maxWidth: 320, overflowWrap: "anywhere" }}>
          <Link
            component={RouterLink}
            to={poojaPath(id)}
            underline="hover"
            sx={{ fontWeight: 600 }}
          >
            {name}
          </Link>
          <Typography variant="body2" color="text.secondary">
            {categories.data?.find((category) => category.id === categoryId)?.name}
          </Typography>
        </Box>
      ),
    },
    {
      id: "customers",
      header: "For customers",
      cell: ({ publication }) => <PublicationChip publication={publication} />,
    },
    {
      id: "revision",
      header: "Latest version",
      cell: ({ lastRevisionNumber, revisionStatus }) => (
        <Box sx={{ display: "flex", gap: 1, alignItems: "center" }}>
          {lastRevisionNumber}
          <RevisionChip status={revisionStatus} />
        </Box>
      ),
    },
    {
      id: "duration",
      header: "Duration",
      cell: ({ durationMinutes }) => formatDuration(durationMinutes),
    },
    {
      id: "pandits",
      header: "Pandits",
      align: "right",
      cell: ({ requiredPandits }) => requiredPandits,
    },
    {
      id: "price",
      header: "Base price",
      align: "right",
      cell: ({ basePriceMinor }) => formatPaise(basePriceMinor),
    },
    {
      id: "updated",
      header: "Last changed",
      cell: ({ updatedAtUtc }) => formatDate(updatedAtUtc),
    },
  ];

  return (
    <>
      <PageHeader
        title="Poojas"
        description="Services, prices and samagri checklists. Customers see only published versions."
        actions={
          <Button
            variant="contained"
            startIcon={<AddIcon />}
            component={RouterLink}
            to={newPoojaPath}
          >
            New Pooja
          </Button>
        }
      />
      <Card
        role="search"
        aria-label="Filter Poojas"
        sx={{ mb: 2, p: 2, display: "flex", flexWrap: "wrap", gap: 2, alignItems: "flex-start" }}
      >
        <SearchField
          // A new address, for example after "Back", brings its own text.
          key={query.search}
          value={query.search}
          onSearch={(search) => change({ search })}
        />
        <Filter
          label="Category"
          all="All categories"
          choices={(categories.data ?? []).map(({ id, name }) => ({ value: id, label: name }))}
          value={query.categoryId}
          onChange={(categoryId) => change({ categoryId })}
        />
        <Filter
          label="Status"
          all="All statuses"
          choices={options(statusLabels)}
          value={query.status}
          onChange={(status) => change({ status: status as PoojaStatus | "" })}
        />
      </Card>
      <Card>
        <DataTable
          label="Poojas"
          columns={columns}
          rows={page?.items}
          getRowId={(pooja) => pooja.id}
          isPending={poojas.isPending}
          isFetching={poojas.isFetching && !poojas.isPending}
          error={poojas.isError ? poojas.error : undefined}
          onRetry={() => void poojas.refetch()}
          emptyTitle="No Poojas found"
          emptyMessage="Change the search or the filters, or create a Pooja."
          pagination={{
            page: query.page,
            pageSize: query.pageSize,
            totalCount: page?.totalCount ?? 0,
            pageSizeOptions: pageSizes,
            onPageChange: (next) => change({ page: next }),
            onPageSizeChange: (pageSize) => change({ pageSize }),
          }}
          minWidth={900}
        />
      </Card>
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
        helperText="Name or short description."
        slotProps={{ htmlInput: { maxLength: limits.search, autoComplete: "off" } }}
      />
      <Button type="submit" variant="outlined">
        Search
      </Button>
    </Box>
  );
}

function Filter({
  label,
  all,
  choices,
  value,
  onChange,
}: {
  label: string;
  all: string;
  choices: { value: string; label: string }[];
  value: string;
  onChange: (value: string) => void;
}) {
  // A category of the address that is not loaded yet is no option, which MUI would complain about.
  const known = choices.some((choice) => choice.value === value) ? value : "";
  return (
    <Box sx={{ flex: "1 1 180px" }}>
      <TextField
        label={label}
        size="small"
        select
        value={known}
        onChange={(event) => onChange(event.target.value)}
        slotProps={{ select: { displayEmpty: true }, inputLabel: { shrink: true } }}
      >
        <MenuItem value="">{all}</MenuItem>
        {choices.map((choice) => (
          <MenuItem key={choice.value} value={choice.value}>
            {choice.label}
          </MenuItem>
        ))}
      </TextField>
    </Box>
  );
}
