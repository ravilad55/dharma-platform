import ErrorOutlineIcon from "@mui/icons-material/ErrorOutlineOutlined";
import InboxOutlinedIcon from "@mui/icons-material/InboxOutlined";
import Box from "@mui/material/Box";
import Button from "@mui/material/Button";
import Skeleton from "@mui/material/Skeleton";
import Stack from "@mui/material/Stack";
import Typography from "@mui/material/Typography";
import type { ReactNode } from "react";

import { getErrorMessage } from "@/api/errors";

function StateLayout({
  icon,
  title,
  message,
  action,
}: {
  icon: ReactNode;
  title: string;
  message?: string;
  action?: ReactNode;
}) {
  return (
    <Stack spacing={1.5} sx={{ alignItems: "center", py: 6, px: 2, textAlign: "center" }}>
      <Box sx={{ color: "text.secondary", "& svg": { fontSize: 40 } }} aria-hidden>
        {icon}
      </Box>
      <Typography variant="h3" component="p">
        {title}
      </Typography>
      {message ? <Typography color="text.secondary">{message}</Typography> : null}
      {action}
    </Stack>
  );
}

export function ErrorState({
  error,
  onRetry,
  title = "Could not load data",
}: {
  error: unknown;
  onRetry?: () => void;
  title?: string;
}) {
  return (
    <Box role="alert">
      <StateLayout
        icon={<ErrorOutlineIcon />}
        title={title}
        message={getErrorMessage(error)}
        action={
          onRetry ? (
            <Button variant="outlined" onClick={onRetry}>
              Try again
            </Button>
          ) : undefined
        }
      />
    </Box>
  );
}

export function EmptyState({ title, message }: { title: string; message?: string }) {
  return <StateLayout icon={<InboxOutlinedIcon />} title={title} message={message} />;
}

export function TableSkeleton({ rows = 5, label = "Loading" }: { rows?: number; label?: string }) {
  return (
    <Stack spacing={1} role="status" aria-label={label} sx={{ p: 2 }}>
      {Array.from({ length: rows }, (_, index) => (
        <Skeleton key={index} variant="rounded" height={40} />
      ))}
    </Stack>
  );
}
