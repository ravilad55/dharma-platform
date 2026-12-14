import Button from "@mui/material/Button";
import { Link } from "react-router";

import { PageHeader } from "@/components/PageHeader";

export function ForbiddenPage() {
  return (
    <>
      <PageHeader
        title="Access denied"
        description="Your role does not include access to this page."
      />
      <Button component={Link} to="/" variant="outlined">
        Go to dashboard
      </Button>
    </>
  );
}
