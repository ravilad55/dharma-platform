import Autocomplete from "@mui/material/Autocomplete";
import Box from "@mui/material/Box";
import TextField from "@mui/material/TextField";
import Typography from "@mui/material/Typography";
import { type Ref, useState } from "react";

import { useDebouncedValue } from "@/features/shops/useDebouncedValue";

import { productResultSize, useShopProducts } from "./hooks";
import { limits } from "./rules";
import type { LinkedProduct } from "./types";

const describe = ({ name, shopName }: LinkedProduct) => `${name} (${shopName})`;

/** Links a checklist item to a product of the shop. The shop keeps its price and stock; nothing is ordered. */
export function ProductPicker({
  value,
  onChange,
  onBlur,
  inputRef,
  error,
}: {
  value: LinkedProduct | null;
  onChange: (product: LinkedProduct | null) => void;
  onBlur: () => void;
  inputRef: Ref<HTMLInputElement>;
  error?: string;
}) {
  const [inputValue, setInputValue] = useState(value ? describe(value) : "");
  const [term, setTerm] = useState("");
  const search = useDebouncedValue(term.trim().slice(0, limits.search), 300);
  const products = useShopProducts(search);
  const found = (products.data?.items ?? []).map(
    ({ id, name, shopName, isCustomerVisible }): LinkedProduct => ({
      id,
      name,
      shopName,
      isVisibleToCustomers: isCustomerVisible,
    }),
  );
  // The chosen product stays an option even when the latest search does not return it.
  const choices = value && !found.some(({ id }) => id === value.id) ? [value, ...found] : found;
  const total = products.data?.totalCount ?? 0;

  return (
    <Autocomplete
      options={choices}
      value={value}
      onChange={(_, next) => onChange(next)}
      inputValue={inputValue}
      onInputChange={(_, next, reason) => {
        setInputValue(next);
        // Only typing is a search, as in the picker of shop owners.
        setTerm(reason === "input" ? next : "");
      }}
      onBlur={onBlur}
      getOptionLabel={describe}
      getOptionKey={({ id }) => id}
      isOptionEqualToValue={(option, selected) => option.id === selected.id}
      filterOptions={(candidates) => candidates}
      loading={products.isFetching}
      loadingText="Searching…"
      noOptionsText="No active product matches."
      renderOption={({ key, ...optionProps }, product) => (
        <Box component="li" key={key} {...optionProps}>
          <Box sx={{ minWidth: 0 }}>
            <Typography component="span" sx={{ display: "block" }}>
              {product.name}
            </Typography>
            <Typography component="span" variant="body2" color="text.secondary">
              {product.shopName}
              {product.isVisibleToCustomers ? "" : " · customers do not see it now"}
            </Typography>
          </Box>
        </Box>
      )}
      renderInput={(params) => (
        <TextField
          {...params}
          label="Product in the shop"
          inputRef={inputRef}
          error={Boolean(error) || products.isError}
          helperText={
            error ??
            (products.isError
              ? "Products could not be loaded. Change the search to try again."
              : total > productResultSize
                ? `Showing the first ${productResultSize} of ${total}. Type a name.`
                : "Optional. Price and stock stay in the shop.")
          }
        />
      )}
    />
  );
}
