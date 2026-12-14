import { render, screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { AxiosError, AxiosHeaders } from "axios";

import { DataTable, type DataTableColumn } from "./DataTable";

interface Row {
  id: string;
  name: string;
}

const columns: DataTableColumn<Row, "name">[] = [
  { id: "name", header: "Name", sortKey: "name", cell: (row) => row.name },
  { id: "id", header: "Id", cell: (row) => row.id },
];

function renderTable(props: Partial<Parameters<typeof DataTable<Row, "name">>[0]> = {}) {
  const onSortChange = vi.fn();
  const onPageChange = vi.fn();
  const onPageSizeChange = vi.fn();
  render(
    <DataTable<Row, "name">
      label="Users"
      columns={columns}
      rows={[
        { id: "1", name: "Asha" },
        { id: "2", name: "Ravi" },
      ]}
      getRowId={(row) => row.id}
      isPending={false}
      emptyTitle="No users"
      sort={{ key: "name", direction: "asc" }}
      onSortChange={onSortChange}
      pagination={{
        page: 1,
        pageSize: 10,
        totalCount: 25,
        onPageChange,
        onPageSizeChange,
      }}
      {...props}
    />,
  );
  return { onSortChange, onPageChange, onPageSizeChange };
}

describe("DataTable", () => {
  it("renders rows and reports server sorting and paging changes", async () => {
    const user = userEvent.setup();
    const { onSortChange, onPageChange } = renderTable();

    const table = screen.getByRole("table", { name: "Users" });
    expect(within(table).getByRole("cell", { name: "Asha" })).toBeInTheDocument();
    expect(screen.getByRole("columnheader", { name: /Name/ })).toHaveAttribute(
      "aria-sort",
      "ascending",
    );
    // Only columns with a sort key are sortable.
    expect(
      within(screen.getByRole("columnheader", { name: "Id" })).queryByRole("button"),
    ).toBeNull();

    await user.click(screen.getByRole("button", { name: /Name/ }));
    expect(onSortChange).toHaveBeenCalledWith({ key: "name", direction: "desc" });

    await user.click(screen.getByRole("button", { name: /next page/i }));
    expect(onPageChange).toHaveBeenCalledWith(2);
  });

  it("shows a loading state while the first page loads", () => {
    renderTable({ rows: undefined, isPending: true });
    expect(screen.getByRole("status", { name: "Loading users" })).toBeInTheDocument();
    expect(screen.queryByRole("table")).toBeNull();
  });

  it("shows the empty state when there are no rows", () => {
    renderTable({ rows: [] });
    expect(screen.getByText("No users")).toBeInTheDocument();
    expect(screen.queryByRole("table")).toBeNull();
  });

  it("shows a safe error with retry", async () => {
    const user = userEvent.setup();
    const onRetry = vi.fn();
    renderTable({
      rows: undefined,
      error: new AxiosError("Network Error", "ERR_NETWORK", { headers: new AxiosHeaders() }),
      onRetry,
    });
    expect(screen.getByRole("alert")).toHaveTextContent(/Unable to reach the Dharma server/);
    await user.click(screen.getByRole("button", { name: "Try again" }));
    expect(onRetry).toHaveBeenCalledOnce();
  });
});
