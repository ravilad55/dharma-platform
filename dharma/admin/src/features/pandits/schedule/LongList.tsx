import Box from "@mui/material/Box";
import Button from "@mui/material/Button";
import Chip from "@mui/material/Chip";
import TextField from "@mui/material/TextField";
import Typography from "@mui/material/Typography";
import { useId, useState } from "react";

import { counted } from "./rules";

export interface ListItem {
  key: string;
  text: string;
  /** Beside the text, for example that a Pooja is not published. */
  note?: string;
}

const shownAtFirst = 24;

/**
 * A list that can have 200 entries. It always says how many there are and how many of them are shown, so that a part is
 * never taken for the whole. With `onRemove`, every entry is a button that takes it away.
 */
export function LongList({
  label,
  one,
  items,
  empty,
  onRemove,
}: {
  label: string;
  /** What one entry is, for counting: "PIN code". */
  one: string;
  items: ListItem[];
  empty: string;
  onRemove?: (key: string) => void;
}) {
  const id = useId();
  const [search, setSearch] = useState("");
  const [all, setAll] = useState(false);
  const isLong = items.length > shownAtFirst;
  // A search that was typed while the list was long must not hide entries of a short one.
  const term = isLong ? search.trim().toLowerCase() : "";
  const found = term ? items.filter(({ text }) => text.toLowerCase().includes(term)) : items;
  const shown = all ? found : found.slice(0, shownAtFirst);
  if (items.length === 0) return <Typography color="text.secondary">{empty}</Typography>;
  return (
    <Box role="group" aria-labelledby={id}>
      <Typography id={id} variant="body2" color="text.secondary" sx={{ mb: 1 }}>
        {label}: {counted(items.length, one)}
        {term ? `, ${found.length} found` : ""}
        {shown.length < found.length ? `, the first ${shown.length} are shown` : ""}
      </Typography>
      {isLong ? (
        <TextField
          label={`Find a ${one}`}
          size="small"
          value={search}
          onChange={(event) => setSearch(event.target.value)}
          onKeyDown={(event) => {
            // Inside a form, Enter would save it.
            if (event.key === "Enter") event.preventDefault();
          }}
          slotProps={{ htmlInput: { autoComplete: "off", maxLength: 100 } }}
          sx={{ mb: 1 }}
        />
      ) : null}
      <Box
        component="ul"
        aria-labelledby={id}
        sx={{ m: 0, p: 0, listStyle: "none", display: "flex", flexWrap: "wrap", gap: 1 }}
      >
        {shown.map(({ key, text, note }) => {
          const content = note ? `${text} · ${note}` : text;
          return (
            <Box component="li" key={key} sx={{ maxWidth: "100%" }}>
              {onRemove ? (
                <Chip
                  component="button"
                  type="button"
                  variant="outlined"
                  clickable
                  label={`${content}  ×`}
                  aria-label={`Remove ${text}`}
                  onClick={() => onRemove(key)}
                />
              ) : (
                <Chip variant="outlined" label={content} />
              )}
            </Box>
          );
        })}
      </Box>
      {found.length > shownAtFirst ? (
        <Button size="small" sx={{ mt: 1 }} onClick={() => setAll(!all)}>
          {all ? "Show fewer" : `Show all ${found.length}`}
        </Button>
      ) : null}
    </Box>
  );
}
