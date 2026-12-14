import Button from "@mui/material/Button";
import { Link } from "react-router";

import { PageHeader } from "@/components/PageHeader";

export function NotFoundPage() {
  return (
    <>
      <PageHeader
        title="Page not found"
        description="The page you are looking for does not exist."
      />
      <Button component={Link} to="/" variant="outlined">
        Go to dashboard
      </Button>
    </>
  );
}
