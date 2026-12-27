import Box from "@mui/material/Box";
import Card from "@mui/material/Card";
import Typography from "@mui/material/Typography";
import { Fragment, type ReactNode, useId } from "react";

/** One titled card of a detail page, with its actions beside the title. */
export function Section({
  title,
  actions,
  flush = false,
  children,
}: {
  title: string;
  actions?: ReactNode;
  /** For a table, which reaches the edges of the card. */
  flush?: boolean;
  children: ReactNode;
}) {
  const id = useId();
  return (
    <Card component="section" aria-labelledby={id} sx={{ mb: 2 }}>
      <Box
        sx={{
          display: "flex",
          flexWrap: "wrap",
          gap: 1,
          alignItems: "center",
          px: 2,
          pt: 2,
          pb: 1,
        }}
      >
        <Typography id={id} variant="h2" sx={{ flex: "1 1 200px" }}>
          {title}
        </Typography>
        {actions}
      </Box>
      <Box sx={flush ? undefined : { px: 2, pb: 2 }}>{children}</Box>
    </Card>
  );
}

/** Names and values. An empty value is a dash, so that nothing looks forgotten. */
export function Facts({ items }: { items: [label: string, value: ReactNode][] }) {
  return (
    <Box
      component="dl"
      sx={{
        m: 0,
        display: "grid",
        gridTemplateColumns: { xs: "1fr", sm: "200px 1fr" },
        columnGap: 2,
        rowGap: { xs: 0, sm: 1 },
      }}
    >
      {items.map(([label, value]) => (
        <Fragment key={label}>
          <Typography component="dt" color="text.secondary">
            {label}
          </Typography>
          <Typography
            component="dd"
            sx={{ m: 0, mb: { xs: 1, sm: 0 }, overflowWrap: "anywhere", whiteSpace: "pre-line" }}
          >
            {value === null || value === undefined || value === "" ? "—" : value}
          </Typography>
        </Fragment>
      ))}
    </Box>
  );
}
