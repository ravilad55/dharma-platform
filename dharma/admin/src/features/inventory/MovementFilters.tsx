import { zodResolver } from "@hookform/resolvers/zod";
import MenuItem from "@mui/material/MenuItem";
import { useForm } from "react-hook-form";
import { z } from "zod";

import { FormTextField } from "@/components/FormTextField";
import { FilterField, SearchFilterBar } from "@/components/SearchFilterBar";

import { movementTypeLabels, toOffsetDateTime } from "./format";
import { type KnownMovementType, knownMovementTypes } from "./types";

const invalidTime = "Enter a valid date and time.";

/** Same rules as InventoryMovementQuery on the server: known types, exact times, from before to. */
const filterSchema = z
  .object({
    type: z.union([z.literal(""), z.enum(knownMovementTypes)]),
    from: z.string(),
    to: z.string(),
  })
  .superRefine((values, context) => {
    const from = values.from ? toOffsetDateTime(values.from) : null;
    const to = values.to ? toOffsetDateTime(values.to) : null;
    if (values.from && !from)
      context.addIssue({ code: "custom", path: ["from"], message: invalidTime });
    if (values.to && !to) context.addIssue({ code: "custom", path: ["to"], message: invalidTime });
    if (from && to && new Date(from).getTime() >= new Date(to).getTime()) {
      context.addIssue({
        code: "custom",
        path: ["to"],
        message: "The end must be later than the start.",
      });
    }
  });
type FilterValues = z.infer<typeof filterSchema>;

const emptyFilters: FilterValues = { type: "", from: "", to: "" };

export interface AppliedMovementFilters {
  types: KnownMovementType[];
  /** Offset-aware ISO 8601, inclusive. */
  from?: string;
  /** Offset-aware ISO 8601, exclusive. */
  to?: string;
}

/**
 * The filters the movement history supports (doc 28 §19.9). Times are entered in the browser's local
 * time and sent with its offset; nothing is sent until the range is valid.
 */
export function MovementFilters({
  onApply,
}: {
  onApply: (filters: AppliedMovementFilters) => void;
}) {
  const form = useForm<FilterValues>({
    resolver: zodResolver(filterSchema),
    defaultValues: emptyFilters,
  });

  const apply = form.handleSubmit((values) =>
    onApply({
      types: values.type ? [values.type] : [],
      from: values.from ? (toOffsetDateTime(values.from) ?? undefined) : undefined,
      to: values.to ? (toOffsetDateTime(values.to) ?? undefined) : undefined,
    }),
  );
  const clear = () => {
    form.reset(emptyFilters);
    onApply({ types: [] });
  };

  return (
    <SearchFilterBar label="Filter movements" onSubmit={apply} onReset={clear}>
      <FilterField>
        <FormTextField control={form.control} name="type" label="Movement type" size="small" select>
          <MenuItem value="">All types</MenuItem>
          {knownMovementTypes.map((type) => (
            <MenuItem key={type} value={type}>
              {movementTypeLabels[type]}
            </MenuItem>
          ))}
        </FormTextField>
      </FilterField>
      <FilterField>
        <FormTextField
          control={form.control}
          name="from"
          label="From"
          type="datetime-local"
          size="small"
          fullWidth
          helperText="Included"
          slotProps={{ inputLabel: { shrink: true } }}
        />
      </FilterField>
      <FilterField>
        <FormTextField
          control={form.control}
          name="to"
          label="To"
          type="datetime-local"
          size="small"
          fullWidth
          helperText="Not included"
          slotProps={{ inputLabel: { shrink: true } }}
        />
      </FilterField>
    </SearchFilterBar>
  );
}
