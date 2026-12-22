import Alert from "@mui/material/Alert";
import Box from "@mui/material/Box";
import Button from "@mui/material/Button";
import Card from "@mui/material/Card";
import CardActionArea from "@mui/material/CardActionArea";
import Skeleton from "@mui/material/Skeleton";
import Typography from "@mui/material/Typography";

import { getErrorMessage } from "@/api/errors";
import { colors } from "@/theme/tokens";

import { statusLabel } from "./format";
import { type KnownOrderStatus, orderStatuses, type OrderSummary } from "./types";

const countFormat = new Intl.NumberFormat("en-IN");

/**
 * The server's counts for the chosen search, days and shop. Each card also filters the list by its status. A count that
 * the server did not send is shown as a dash, never as 0.
 */
export function OrderSummaryCards({
  summary,
  isPending,
  error,
  onRetry,
  selected,
  onSelect,
}: {
  summary: OrderSummary | undefined;
  isPending: boolean;
  error: unknown;
  onRetry: () => void;
  selected: KnownOrderStatus | undefined;
  onSelect: (status: KnownOrderStatus | undefined) => void;
}) {
  const cards: { status: KnownOrderStatus | undefined; label: string; count?: number }[] = [
    { status: undefined, label: "Total orders", count: summary?.totalCount },
    ...orderStatuses.map((status) => ({
      status,
      label: statusLabel(status),
      count: summary?.statuses.find((entry) => entry.status === status)?.count,
    })),
  ];

  return (
    <Box component="section" aria-label="Order summary" aria-busy={isPending} sx={{ mb: 2 }}>
      {error ? (
        <Alert
          severity="error"
          sx={{ mb: 1.5 }}
          action={
            <Button color="inherit" size="small" onClick={onRetry}>
              Try again
            </Button>
          }
        >
          The order counts could not be loaded. {getErrorMessage(error)}
        </Alert>
      ) : null}
      <Box
        sx={{
          display: "grid",
          gap: 1.5,
          gridTemplateColumns: {
            xs: "repeat(2, minmax(0, 1fr))",
            sm: "repeat(4, minmax(0, 1fr))",
            xl: "repeat(8, minmax(0, 1fr))",
          },
        }}
      >
        {cards.map(({ status, label, count }) => {
          const active = status === selected;
          return (
            <Card
              key={label}
              sx={{
                borderColor: active ? "primary.main" : undefined,
                bgcolor: active ? colors.primaryLight : undefined,
              }}
            >
              <CardActionArea
                aria-pressed={active}
                onClick={() => onSelect(active ? undefined : status)}
                sx={{ height: "100%", px: 2, py: 1.5 }}
              >
                <Typography
                  component="span"
                  variant="body2"
                  sx={{
                    display: "block",
                    fontWeight: 600,
                    color: active ? "primary.main" : "text.secondary",
                  }}
                >
                  {label}
                </Typography>
                <Typography component="span" variant="h2" sx={{ display: "block", mt: 0.5 }}>
                  {isPending ? (
                    <Skeleton component="span" width={48} />
                  ) : count === undefined ? (
                    "—"
                  ) : (
                    countFormat.format(count)
                  )}
                </Typography>
              </CardActionArea>
            </Card>
          );
        })}
      </Box>
    </Box>
  );
}
