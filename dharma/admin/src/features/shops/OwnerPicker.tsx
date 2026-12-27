import Autocomplete from "@mui/material/Autocomplete";
import Box from "@mui/material/Box";
import TextField from "@mui/material/TextField";
import Typography from "@mui/material/Typography";
import { type Ref, useState } from "react";

import { useAdminUsers } from "@/features/access-control/hooks";
import type { AdminUser } from "@/features/access-control/types";
import { PortalRole } from "@/features/auth/roles";

import { describeUser } from "./format";
import { shopLimits } from "./rules";
import { useDebouncedValue } from "./useDebouncedValue";

/** One page of matches; a longer list is narrowed by typing, not by loading every user. */
const resultSize = 20;

/**
 * Searches the users who hold the Pooja shop owner role, on the server, by name or by full phone
 * number. Deactivated accounts and `excludedUserId` are shown but cannot be chosen. The server
 * checks the chosen user again when the shop is saved, so this list only guides the choice. Phones
 * arrive masked. With `anyAccount` it searches every Dharma account, for the members of food businesses.
 */
export function OwnerPicker({
  value,
  onChange,
  onBlur,
  inputRef,
  label = "Owner",
  error,
  excludedUserId,
  excludedReason = "owns this shop now",
  anyAccount = false,
}: {
  value: AdminUser | null;
  onChange: (owner: AdminUser | null) => void;
  onBlur?: () => void;
  inputRef?: Ref<HTMLInputElement>;
  label?: string;
  error?: string;
  excludedUserId?: string | null;
  excludedReason?: string;
  anyAccount?: boolean;
}) {
  const [inputValue, setInputValue] = useState(value ? describeUser(value) : "");
  const [term, setTerm] = useState("");
  const search = useDebouncedValue(term.trim().slice(0, shopLimits.search), 300);
  const users = useAdminUsers({
    search,
    role: anyAccount ? undefined : PortalRole.PoojaShop,
    sort: "name",
    page: 1,
    pageSize: resultSize,
  });

  const found = users.data?.items ?? [];
  // The chosen owner stays an option even when the latest search does not return them.
  const options = value && !found.some((user) => user.id === value.id) ? [value, ...found] : found;
  const total = users.data?.totalCount ?? 0;

  const unavailable = (user: AdminUser) =>
    !user.isActive ? "account deactivated" : user.id === excludedUserId ? excludedReason : null;

  return (
    <Autocomplete
      options={options}
      value={value}
      onChange={(_, next) => onChange(next)}
      inputValue={inputValue}
      onInputChange={(_, next, reason) => {
        setInputValue(next);
        // Only typing is a search. Choosing a user fills the input with their label, and leaving the
        // field without choosing empties it: both end the search, so the next opening lists everyone.
        setTerm(reason === "input" ? next : "");
      }}
      onBlur={onBlur}
      getOptionLabel={describeUser}
      getOptionKey={(user) => user.id}
      isOptionEqualToValue={(option, selected) => option.id === selected.id}
      getOptionDisabled={(user) => unavailable(user) !== null}
      filterOptions={(candidates) => candidates}
      loading={users.isFetching}
      loadingText="Searching…"
      noOptionsText={
        anyAccount
          ? "No account matches."
          : search
            ? "No Pooja shop owner matches."
            : "No user has this role yet."
      }
      renderOption={({ key, ...optionProps }, user) => {
        const reason = unavailable(user);
        return (
          <Box
            component="li"
            key={key}
            {...optionProps}
            // MUI keeps the mouse and the arrow keys off a disabled option, but not a click sent by a
            // script or by assistive technology.
            onClick={reason ? undefined : optionProps.onClick}
          >
            <Box sx={{ minWidth: 0 }}>
              <Typography component="span" sx={{ display: "block" }}>
                {user.displayName ?? "Unnamed user"}
              </Typography>
              <Typography component="span" variant="body2" color="text.secondary">
                {user.maskedPhone}
                {reason ? ` · ${reason}` : ""}
              </Typography>
            </Box>
          </Box>
        );
      }}
      renderInput={(params) => (
        <TextField
          {...params}
          label={label}
          required
          inputRef={inputRef}
          error={Boolean(error) || users.isError}
          helperText={
            error ??
            (users.isError
              ? "Users could not be loaded. Change the search to try again."
              : total > resultSize
                ? `Showing the first ${resultSize} of ${total}. Type a name, or a full phone number with country code.`
                : anyAccount
                  ? "Existing Dharma accounts. Search by name, or by full phone number with country code."
                  : "Users with the Pooja shop owner role. Search by name, or by full phone number with country code.")
          }
        />
      )}
    />
  );
}
