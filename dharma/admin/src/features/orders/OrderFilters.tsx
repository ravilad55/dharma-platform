import { zodResolver } from "@hookform/resolvers/zod";
import MenuItem from "@mui/material/MenuItem";
import { useForm } from "react-hook-form";
import { z } from "zod";

import { FormTextField } from "@/components/FormTextField";
import { FilterField, SearchFilterBar } from "@/components/SearchFilterBar";
import { useAllShops } from "@/features/catalog/hooks";

import { dayProblems, emptyFilters, type OrderFilterValues } from "./filters";
import { statusLabel } from "./format";
import { searchProblem } from "./rules";
import { orderStatuses } from "./types";

const filterSchema = z
  .object({
    search: z.string().trim(),
    status: z.custom<OrderFilterValues["status"]>((value) => typeof value === "string"),
    from: z.string(),
    to: z.string(),
    shopId: z.string(),
  })
  .superRefine((values, context) => {
    const problems = {
      search: searchProblem(values.search),
      ...dayProblems(values.from, values.to),
    };
    for (const [field, message] of Object.entries(problems)) {
      if (message) context.addIssue({ code: "custom", path: [field], message });
    }
  });

/** The filter form. It shows the filters in use and changes them only when they are applied. */
export function OrderFilters({
  values,
  isAdmin,
  onApply,
}: {
  values: OrderFilterValues;
  isAdmin: boolean;
  onApply: (values: OrderFilterValues) => void;
}) {
  const form = useForm<OrderFilterValues>({
    resolver: zodResolver(filterSchema),
    defaultValues: values,
    values,
  });
  const shops = useAllShops(isAdmin);
  const listed = shops.data?.some((shop) => shop.id === values.shopId);

  const clear = () => {
    form.reset(emptyFilters);
    onApply(emptyFilters);
  };

  return (
    <SearchFilterBar
      label="Filter orders"
      onSubmit={form.handleSubmit((applied) => onApply(applied))}
      onReset={clear}
    >
      <FilterField grow={2}>
        <FormTextField
          control={form.control}
          name="search"
          label="Search by order number"
          size="small"
          slotProps={{ htmlInput: { autoComplete: "off", spellCheck: false } }}
        />
      </FilterField>
      <FilterField>
        <FormTextField control={form.control} name="status" label="Status" size="small" select>
          <MenuItem value="">All statuses</MenuItem>
          {orderStatuses.map((status) => (
            <MenuItem key={status} value={String(status)}>
              {statusLabel(status)}
            </MenuItem>
          ))}
        </FormTextField>
      </FilterField>
      {isAdmin ? (
        <FilterField>
          <FormTextField
            control={form.control}
            name="shopId"
            label="Shop"
            size="small"
            select
            disabled={shops.isPending || shops.isError}
            helperText={shops.isError ? "Shops could not be loaded." : undefined}
          >
            <MenuItem value="">All shops</MenuItem>
            {values.shopId && !listed ? (
              <MenuItem value={values.shopId}>Selected shop</MenuItem>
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
          control={form.control}
          name="from"
          label="Placed from"
          type="date"
          size="small"
          slotProps={{ inputLabel: { shrink: true } }}
        />
      </FilterField>
      <FilterField>
        <FormTextField
          control={form.control}
          name="to"
          label="Placed until"
          type="date"
          size="small"
          slotProps={{ inputLabel: { shrink: true } }}
        />
      </FilterField>
    </SearchFilterBar>
  );
}
