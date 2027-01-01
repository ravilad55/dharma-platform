import Autocomplete from "@mui/material/Autocomplete";
import Box from "@mui/material/Box";
import TextField from "@mui/material/TextField";
import Typography from "@mui/material/Typography";
import { useState } from "react";

import { labelOf } from "@/features/food/labels";
import { usePoojas } from "@/features/poojas/hooks";
import { publicationLabels } from "@/features/poojas/labels";
import { limits as poojaLimits } from "@/features/poojas/rules";
import type { PoojaPublication } from "@/features/poojas/types";
import { useDebouncedValue } from "@/features/shops/useDebouncedValue";

export interface FoundPooja {
  poojaId: string;
  name: string;
  isPublished: boolean;
}

type Option = FoundPooja & { publication?: PoojaPublication };

const resultSize = 20;

/** Looks up a Pooja in the existing catalogue. An archived one is shown, but cannot be chosen. */
export function PoojaSearch({
  label,
  value,
  onChange,
  onlyPublished,
  collects = false,
  chosen = [],
  error,
  helperText,
}: {
  label: string;
  value: FoundPooja | null;
  onChange: (pooja: FoundPooja | null) => void;
  onlyPublished: boolean;
  /** Every choice goes straight into a list, so the field is empty again for the next one. */
  collects?: boolean;
  /** Ids that are in the list already. */
  chosen?: string[];
  error?: string;
  helperText?: string;
}) {
  const [inputValue, setInputValue] = useState(value?.name ?? "");
  const [term, setTerm] = useState("");
  const search = useDebouncedValue(term.trim().slice(0, poojaLimits.search), 300);
  const found = usePoojas({
    search,
    categoryId: "",
    status: onlyPublished ? "published" : "",
    page: 1,
    pageSize: resultSize,
  });
  const options: Option[] = (found.data?.items ?? []).map(({ id, name, publication }) => ({
    poojaId: id,
    name,
    isPublished: publication === "published",
    publication,
  }));
  // The chosen Pooja stays an option even when the latest search does not return it.
  const choices: Option[] =
    value && !options.some(({ poojaId }) => poojaId === value.poojaId)
      ? [value, ...options]
      : options;
  const total = found.data?.totalCount ?? 0;
  return (
    <Autocomplete
      options={choices}
      value={choices.find(({ poojaId }) => poojaId === value?.poojaId) ?? null}
      onChange={(_, next) =>
        onChange(next && { poojaId: next.poojaId, name: next.name, isPublished: next.isPublished })
      }
      inputValue={inputValue}
      onInputChange={(_, next, reason) => {
        setInputValue(collects && reason !== "input" ? "" : next);
        setTerm(reason === "input" ? next : "");
      }}
      getOptionLabel={({ name }) => name}
      getOptionKey={({ poojaId }) => poojaId}
      getOptionDisabled={({ poojaId, publication }) =>
        publication === "archived" || chosen.includes(poojaId)
      }
      isOptionEqualToValue={(option, selected) => option.poojaId === selected.poojaId}
      filterOptions={(candidates) => candidates}
      loading={found.isFetching}
      loadingText="Searching…"
      noOptionsText={onlyPublished ? "No published Pooja matches." : "No Pooja matches."}
      renderOption={({ key, ...optionProps }, { poojaId, name, publication }) => (
        <Box component="li" key={key} {...optionProps}>
          <Box sx={{ minWidth: 0 }}>
            <Typography component="span" sx={{ display: "block" }}>
              {name}
            </Typography>
            <Typography component="span" variant="body2" color="text.secondary">
              {[
                publication ? labelOf(publicationLabels, publication) : "",
                chosen.includes(poojaId) ? "in the list already" : "",
              ]
                .filter(Boolean)
                .join(" · ")}
            </Typography>
          </Box>
        </Box>
      )}
      renderInput={(params) => (
        <TextField
          {...params}
          label={label}
          error={Boolean(error) || found.isError}
          helperText={
            error ??
            (found.isError
              ? "Poojas could not be loaded. Change the search to try again."
              : total > resultSize
                ? `Showing the first ${resultSize} of ${total}. Type a name.`
                : helperText)
          }
        />
      )}
    />
  );
}
