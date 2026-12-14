import { zodResolver } from "@hookform/resolvers/zod";
import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { useForm } from "react-hook-form";
import { z } from "zod";

import { FormTextField } from "./FormTextField";
import { FilterField, SearchFilterBar } from "./SearchFilterBar";

const schema = z.object({ search: z.string().trim().max(5, "Use 5 characters or fewer.") });

function Filters({ onApply, onClear }: { onApply: (search: string) => void; onClear: () => void }) {
  const form = useForm({ resolver: zodResolver(schema), defaultValues: { search: "" } });
  return (
    <SearchFilterBar
      label="Filter users"
      onSubmit={form.handleSubmit((values) => onApply(values.search))}
      onReset={() => {
        form.reset();
        onClear();
      }}
    >
      <FilterField>
        <FormTextField control={form.control} name="search" label="Search" />
      </FilterField>
    </SearchFilterBar>
  );
}

describe("SearchFilterBar", () => {
  it("applies valid filters, shows validation errors and clears", async () => {
    const user = userEvent.setup();
    const onApply = vi.fn();
    const onClear = vi.fn();
    render(<Filters onApply={onApply} onClear={onClear} />);

    const search = screen.getByRole("search", { name: "Filter users" });
    expect(search).toBeInTheDocument();

    await user.type(screen.getByLabelText("Search"), "toolong");
    await user.click(screen.getByRole("button", { name: "Apply filters" }));
    expect(await screen.findByText("Use 5 characters or fewer.")).toBeInTheDocument();
    expect(onApply).not.toHaveBeenCalled();

    await user.clear(screen.getByLabelText("Search"));
    await user.type(screen.getByLabelText("Search"), " diya ");
    await user.click(screen.getByRole("button", { name: "Apply filters" }));
    expect(onApply).toHaveBeenCalledWith("diya");

    await user.click(screen.getByRole("button", { name: "Clear" }));
    expect(onClear).toHaveBeenCalledOnce();
    expect(screen.getByLabelText("Search")).toHaveValue("");
  });
});
