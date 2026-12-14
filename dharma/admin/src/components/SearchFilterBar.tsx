import Box from "@mui/material/Box";
import Button from "@mui/material/Button";
import Card from "@mui/material/Card";
import type { FormEventHandler, ReactNode } from "react";

/**
 * Search and filter form shell. Fields are passed as children (usually FormTextField bound to a
 * React Hook Form + Zod schema); submit applies the filters and the optional reset clears them.
 */
export function SearchFilterBar({
  label,
  onSubmit,
  onReset,
  children,
  submitLabel = "Apply filters",
}: {
  /** Accessible name of the search landmark, e.g. "Filter users". */
  label: string;
  onSubmit: FormEventHandler<HTMLFormElement>;
  onReset?: () => void;
  children: ReactNode;
  submitLabel?: string;
}) {
  return (
    <Card sx={{ mb: 2, p: 2 }}>
      <Box
        component="form"
        role="search"
        aria-label={label}
        noValidate
        onSubmit={onSubmit}
        sx={{ display: "flex", flexWrap: "wrap", gap: 2, alignItems: "flex-start" }}
      >
        {children}
        <Box sx={{ display: "flex", gap: 1 }}>
          <Button type="submit" variant="contained">
            {submitLabel}
          </Button>
          {onReset ? (
            <Button type="button" variant="text" onClick={onReset}>
              Clear
            </Button>
          ) : null}
        </Box>
      </Box>
    </Card>
  );
}

/** Flexible slot for one field inside SearchFilterBar. */
export function FilterField({ grow = 1, children }: { grow?: number; children: ReactNode }) {
  return <Box sx={{ flex: `${grow} 1 200px` }}>{children}</Box>;
}
