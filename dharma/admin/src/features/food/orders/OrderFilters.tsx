import { zodResolver } from "@hookform/resolvers/zod";
import MenuItem from "@mui/material/MenuItem";
import { useForm } from "react-hook-form";
import { z } from "zod";

import { FormTextField } from "@/components/FormTextField";
import { FilterField, SearchFilterBar } from "@/components/SearchFilterBar";

import { options } from "../labels";
import { emptyFilters, type FoodOrderFilterValues, timeProblems } from "./filters";
import { fulfilmentLabels, paymentMethodLabels } from "./labels";
import { referenceProblem } from "./rules";

export interface OutletChoice {
  id: string;
  name: string;
}

const schema = z
  .object({
    outletId: z.string(),
    fulfilment: z.string(),
    paymentMethod: z.string(),
    reference: z.string().trim(),
    from: z.string(),
    to: z.string(),
  })
  .superRefine((values, context) => {
    const problems = {
      reference: referenceProblem(values.reference),
      ...timeProblems(values.from, values.to),
    };
    for (const [field, message] of Object.entries(problems)) {
      if (message) context.addIssue({ code: "custom", path: [field], message });
    }
  });

/** It shows the filters in use, and changes them only when they are applied. */
export function OrderFilters({
  values: { outletId, fulfilment, paymentMethod, reference, from, to },
  outlets,
  showPayment,
  onApply,
}: {
  values: FoodOrderFilterValues;
  outlets?: OutletChoice[];
  showPayment: boolean;
  onApply: (values: FoodOrderFilterValues) => void;
}) {
  const values = { outletId, fulfilment, paymentMethod, reference, from, to };
  const form = useForm<FoodOrderFilterValues>({
    resolver: zodResolver(schema),
    defaultValues: values,
    values,
  });
  const select = (
    name: "outletId" | "fulfilment" | "paymentMethod",
    label: string,
    all: string,
    choices: { value: string; label: string }[],
  ) => (
    <FilterField>
      <FormTextField control={form.control} name={name} label={label} size="small" select>
        <MenuItem value="">{all}</MenuItem>
        {choices.map((choice) => (
          <MenuItem key={choice.value} value={choice.value}>
            {choice.label}
          </MenuItem>
        ))}
      </FormTextField>
    </FilterField>
  );
  const time = (name: "from" | "to", label: string) => (
    <FilterField>
      <FormTextField
        control={form.control}
        name={name}
        label={label}
        type="datetime-local"
        size="small"
        slotProps={{ inputLabel: { shrink: true } }}
      />
    </FilterField>
  );
  const listed = outlets?.some(({ id }) => id === outletId);

  return (
    <SearchFilterBar
      label="Filter orders"
      onSubmit={form.handleSubmit((applied) => onApply(applied))}
      onReset={() => {
        form.reset(emptyFilters);
        onApply(emptyFilters);
      }}
    >
      <FilterField>
        <FormTextField
          control={form.control}
          name="reference"
          label="Order reference"
          size="small"
          slotProps={{ htmlInput: { autoComplete: "off", spellCheck: false } }}
        />
      </FilterField>
      {outlets
        ? select("outletId", "Outlet", "All outlets", [
            ...outlets.map(({ id, name }) => ({ value: id, label: name })),
            ...(outletId && !listed ? [{ value: outletId, label: "Selected outlet" }] : []),
          ])
        : null}
      {select("fulfilment", "Delivery or takeaway", "Both", options(fulfilmentLabels))}
      {showPayment
        ? select("paymentMethod", "Payment", "All payments", options(paymentMethodLabels))
        : null}
      {time("from", "Received from")}
      {time("to", "Received until")}
    </SearchFilterBar>
  );
}
