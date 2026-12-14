import LinearProgress from "@mui/material/LinearProgress";
import Table from "@mui/material/Table";
import TableBody from "@mui/material/TableBody";
import TableCell from "@mui/material/TableCell";
import TableContainer from "@mui/material/TableContainer";
import TableHead from "@mui/material/TableHead";
import TablePagination from "@mui/material/TablePagination";
import TableRow from "@mui/material/TableRow";
import TableSortLabel from "@mui/material/TableSortLabel";
import type { CSSProperties, ReactNode } from "react";

import { EmptyState, ErrorState, TableSkeleton } from "./StateViews";

const visuallyHidden: CSSProperties = {
  border: 0,
  clip: "rect(0 0 0 0)",
  height: 1,
  margin: -1,
  overflow: "hidden",
  padding: 0,
  position: "absolute",
  whiteSpace: "nowrap",
  width: 1,
};

export type SortDirection = "asc" | "desc";

export interface SortState<TKey extends string = string> {
  key: TKey;
  direction: SortDirection;
}

export interface DataTableColumn<TRow, TSortKey extends string = string> {
  id: string;
  header: ReactNode;
  cell: (row: TRow) => ReactNode;
  /** Server sort key. Columns without one are not sortable. */
  sortKey?: TSortKey;
  align?: "left" | "right" | "center";
}

export interface DataTablePagination {
  /** 1-based page, matching the Dharma API. */
  page: number;
  pageSize: number;
  totalCount: number;
  pageSizeOptions?: number[];
  onPageChange: (page: number) => void;
  onPageSizeChange: (pageSize: number) => void;
}

export interface DataTableProps<TRow, TSortKey extends string = string> {
  /** Accessible name of the table, also used for the loading label. */
  label: string;
  columns: DataTableColumn<TRow, TSortKey>[];
  rows: TRow[] | undefined;
  getRowId: (row: TRow) => string;
  isPending: boolean;
  isFetching?: boolean;
  error?: unknown;
  onRetry?: () => void;
  emptyTitle: string;
  emptyMessage?: string;
  sort?: SortState<TSortKey>;
  onSortChange?: (sort: SortState<TSortKey>) => void;
  pagination?: DataTablePagination;
  minWidth?: number;
}

/**
 * Server-driven table: the caller owns paging and sorting state and passes the page of rows it
 * received. Loading, error (with retry) and empty states use the shared state views.
 */
export function DataTable<TRow, TSortKey extends string = string>({
  label,
  columns,
  rows,
  getRowId,
  isPending,
  isFetching = false,
  error,
  onRetry,
  emptyTitle,
  emptyMessage,
  sort,
  onSortChange,
  pagination,
  minWidth = 640,
}: DataTableProps<TRow, TSortKey>) {
  if (isPending) return <TableSkeleton label={`Loading ${label.toLowerCase()}`} />;
  if (error) return <ErrorState error={error} onRetry={onRetry} />;
  if (!rows || rows.length === 0) return <EmptyState title={emptyTitle} message={emptyMessage} />;

  const toggleSort = (key: TSortKey) => {
    if (!onSortChange) return;
    const direction: SortDirection = sort?.key === key && sort.direction === "asc" ? "desc" : "asc";
    onSortChange({ key, direction });
  };

  return (
    <>
      {isFetching ? <LinearProgress aria-label={`Refreshing ${label.toLowerCase()}`} /> : null}
      <TableContainer>
        <Table aria-label={label} sx={{ minWidth }}>
          <TableHead>
            <TableRow>
              {columns.map((column) => {
                const active = column.sortKey !== undefined && sort?.key === column.sortKey;
                return (
                  <TableCell
                    key={column.id}
                    align={column.align}
                    sortDirection={active ? sort?.direction : false}
                  >
                    {column.sortKey !== undefined && onSortChange ? (
                      <TableSortLabel
                        active={active}
                        direction={active ? sort?.direction : "asc"}
                        onClick={() => toggleSort(column.sortKey as TSortKey)}
                      >
                        {column.header}
                        {active ? (
                          <span style={visuallyHidden}>
                            {sort?.direction === "desc" ? "sorted descending" : "sorted ascending"}
                          </span>
                        ) : null}
                      </TableSortLabel>
                    ) : (
                      column.header
                    )}
                  </TableCell>
                );
              })}
            </TableRow>
          </TableHead>
          <TableBody>
            {rows.map((row) => (
              <TableRow key={getRowId(row)} hover>
                {columns.map((column) => (
                  <TableCell key={column.id} align={column.align}>
                    {column.cell(row)}
                  </TableCell>
                ))}
              </TableRow>
            ))}
          </TableBody>
        </Table>
      </TableContainer>
      {pagination ? (
        <TablePagination
          component="div"
          count={pagination.totalCount}
          page={pagination.page - 1}
          rowsPerPage={pagination.pageSize}
          rowsPerPageOptions={pagination.pageSizeOptions ?? [10, 20, 50]}
          onPageChange={(_, page) => pagination.onPageChange(page + 1)}
          onRowsPerPageChange={(event) => pagination.onPageSizeChange(Number(event.target.value))}
        />
      ) : null}
    </>
  );
}
