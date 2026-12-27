import Breadcrumbs from "@mui/material/Breadcrumbs";
import Link from "@mui/material/Link";
import Typography from "@mui/material/Typography";
import { Link as RouterLink } from "react-router";

/** The way back up from a detail page. The last entry is the page itself and no link. */
export function PageBreadcrumbs({
  parents,
  current,
}: {
  parents: { label: string; to: string }[];
  current: string;
}) {
  return (
    <Breadcrumbs aria-label="Breadcrumb" sx={{ mb: 1, overflowWrap: "anywhere" }}>
      {parents.map(({ label, to }) => (
        <Link key={to} component={RouterLink} to={to} underline="hover">
          {label}
        </Link>
      ))}
      <Typography aria-current="page" color="text.secondary">
        {current}
      </Typography>
    </Breadcrumbs>
  );
}
