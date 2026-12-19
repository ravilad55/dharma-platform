import { zodResolver } from "@hookform/resolvers/zod";
import Box from "@mui/material/Box";
import FormControlLabel from "@mui/material/FormControlLabel";
import FormHelperText from "@mui/material/FormHelperText";
import MenuItem from "@mui/material/MenuItem";
import Switch from "@mui/material/Switch";
import { useId } from "react";
import { useForm } from "react-hook-form";
import { z } from "zod";

import { FormTextField } from "@/components/FormTextField";
import { FilterField, SearchFilterBar } from "@/components/SearchFilterBar";

import { movementTypeLabels, toOffsetDateTime } from "./format";
import { type KnownMovementType, knownMovementTypes, reservationMovementTypes } from "./types";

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
  includeReservations: boolean;
}

const isReservationType = (type: FilterValues["type"]) =>
  type !== "" && reservationMovementTypes.includes(type);

/**
 * The filters the movement history supports (doc 28 §19.9). Times are entered in the browser's local
 * time and sent with its offset; nothing is sent until the range is valid.
 *
 * "Show reservations" acts at once, without the other fields. The server refuses the types Reserved and
 * Released without it (doc 28-B §10.4), so choosing one of them switches it on, and switching it off gives
 * such a type up.
 */
export function MovementFilters({
  includeReservations,
  onIncludeReservationsChange,
  onApply,
}: {
  includeReservations: boolean;
  onIncludeReservationsChange: (include: boolean) => void;
  onApply: (filters: AppliedMovementFilters) => void;
}) {
  const helpId = useId();
  const form = useForm<FilterValues>({
    resolver: zodResolver(filterSchema),
    defaultValues: emptyFilters,
  });

  const apply = form.handleSubmit((values) =>
    onApply({
      types: values.type ? [values.type] : [],
      from: values.from ? (toOffsetDateTime(values.from) ?? undefined) : undefined,
      to: values.to ? (toOffsetDateTime(values.to) ?? undefined) : undefined,
      includeReservations: includeReservations || isReservationType(values.type),
    }),
  );
  const toggleReservations = (include: boolean) => {
    if (!include && isReservationType(form.getValues("type"))) form.setValue("type", "");
    onIncludeReservationsChange(include);
  };
  const clear = () => {
    form.reset(emptyFilters);
    onApply({ types: [], includeReservations: false });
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
      <Box sx={{ flexBasis: "100%", order: 1 }}>
        <FormControlLabel
          control={
            <Switch
              checked={includeReservations}
              onChange={(event) => toggleReservations(event.target.checked)}
              slotProps={{ input: { "aria-describedby": helpId } }}
            />
          }
          label="Show reservations"
        />
        <FormHelperText id={helpId} sx={{ mt: 0 }}>
          Units reserved for orders and released again. Dispatched units are always shown.
        </FormHelperText>
      </Box>
    </SearchFilterBar>
  );
}
