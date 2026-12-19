import Alert from "@mui/material/Alert";
import Box from "@mui/material/Box";
import Typography from "@mui/material/Typography";
import { Fragment, type ReactNode, useEffect, useRef, useState } from "react";
import type { FieldPath, FieldValues, UseFormReturn } from "react-hook-form";

import { getErrorCode, getErrorMessage } from "@/api/errors";
import { ConfirmDialog } from "@/components/ConfirmDialog";
import { FormDialog } from "@/components/FormDialog";
import { applyServerFieldErrors } from "@/components/serverFieldErrors";

import type { InventoryItem } from "./types";
import type {
  OperationRequest,
  StockOperationControl,
  StockOperationOutcome,
} from "./useStockOperation";

export interface SummaryRow {
  label: string;
  value: ReactNode;
}

/** What the confirmation step shows and, once confirmed, sends. */
export interface StockChangeReview {
  request: OperationRequest;
  /** The unit of the change, for the pending notice. */
  unit: string;
  summary: SummaryRow[];
}

/** A message for one field of the form. */
export interface FieldProblem<TValues extends FieldValues> {
  field: FieldPath<TValues>;
  message: string;
  /** Shown above the form instead of the general message when the stock changed before sending. */
  notice?: string;
}

/** A refusal that concerns one field. `clear` empties it: the value must be entered again (a recount). */
export type RefusalField<TValues extends FieldValues> = FieldProblem<TValues> & { clear?: boolean };

/** Outcomes the drawer handles once the dialog is closed. */
export type SettledOutcome = Extract<
  StockOperationOutcome,
  {
    kind:
      "success" | "uncertain" | "conflict" | "rejected" | "pending-exists" | "stale" | "changed";
  }
>;

type ConfirmNotice = { severity: "warning" | "error"; message: string };

/** Messages for attempts that created and sent nothing; the confirmation stays open. */
function noticeOf(outcome: StockOperationOutcome): ConfirmNotice | null {
  switch (outcome.kind) {
    case "locked":
      return {
        severity: "warning",
        message:
          "The stock of this product is being changed in another tab or window right now. Nothing was sent from here. Wait until it is finished there, then confirm again.",
      };
    case "unavailable":
      return {
        severity: "error",
        message:
          "This browser cannot keep stock changes safe between tabs (it lacks Web Locks or blocks local storage), so nothing was sent. Use a current browser with site storage allowed.",
      };
    case "check-failed":
      return {
        severity: "error",
        message: `The current stock could not be checked, so nothing was sent. ${getErrorMessage(outcome.error)}`,
      };
    case "storage-failed":
      return {
        severity: "error",
        message:
          "The request could not be saved in this browser before sending, so nothing was sent. Free some site storage and try again.",
      };
    default:
      return null;
  }
}

/** Answers that mean the stock is not what the form assumed: the dialog closes and the drawer explains. */
const staleStockCodes = new Set(["inventory_already_configured", "inventory_not_configured"]);

export function SummaryList({ rows }: { rows: SummaryRow[] }) {
  return (
    <Box
      component="dl"
      sx={{
        m: 0,
        display: "grid",
        gridTemplateColumns: { xs: "1fr", sm: "minmax(140px, auto) 1fr" },
        columnGap: 2,
        rowGap: { xs: 0.25, sm: 0.75 },
      }}
    >
      {rows.map(({ label, value }) => (
        <Fragment key={label}>
          <Typography component="dt" variant="body2" color="text.secondary">
            {label}
          </Typography>
          <Typography
            component="dd"
            variant="body2"
            sx={{ m: 0, mb: { xs: 1, sm: 0 }, color: "text.primary", overflowWrap: "anywhere" }}
          >
            {value}
          </Typography>
        </Fragment>
      ))}
    </Box>
  );
}

/**
 * The two steps of a stock change: the form, then a summary that must be confirmed. Only confirming sends;
 * the request key is created then, by `control.start`, and nowhere else. A definitive refusal returns to the
 * form with the server's field messages, and the corrected request gets a new key. Any other outcome is
 * handed to `onSettled`: success, and the outcomes the drawer keeps as an unresolved request.
 */
export function StockChangeDialog<TValues extends FieldValues>({
  title,
  confirmTitle,
  confirmIntro,
  confirmLabel,
  form,
  serverFields,
  item,
  toReview,
  stockProblem,
  refusalFields,
  refusalNotices,
  control,
  onSettled,
  onClose,
  children,
}: {
  title: string;
  confirmTitle: string;
  confirmIntro: ReactNode;
  confirmLabel: string;
  form: UseFormReturn<TValues>;
  serverFields: readonly FieldPath<TValues>[];
  /** The stock as last read; the confirmation is checked against its version before anything is sent. */
  item: InventoryItem;
  toReview: (values: TValues, item: InventoryItem) => StockChangeReview;
  /**
   * Whether the stock can take the change at all (units reserved for orders, the most that can be on hand), checked
   * before the confirmation is shown, and again when the stock changed before sending. The server decides in any case.
   */
  stockProblem?: (values: TValues, item: InventoryItem) => FieldProblem<TValues> | null;
  /** Refusal codes that concern one field, with the message to show on it (the form-level alert explains). */
  refusalFields?: Readonly<Partial<Record<string, RefusalField<TValues>>>>;
  /** Refusal codes explained above the form in words of this operation, instead of the general error message. */
  refusalNotices?: Readonly<Partial<Record<string, string>>>;
  control: StockOperationControl;
  onSettled: (outcome: SettledOutcome) => void;
  onClose: () => void;
  children: ReactNode;
}) {
  const [review, setReview] = useState<
    (StockChangeReview & { reviewedVersion: string | null }) | null
  >(null);
  const [notice, setNotice] = useState<ConfirmNotice | null>(null);
  const [formNotice, setFormNotice] = useState<string | null>(null);
  const [sending, setSending] = useState(false);
  const [failure, setFailure] = useState<unknown>(null);
  const mounted = useRef(true);
  // A second click in the same tick, before React disables the button, must not start anything.
  const confirming = useRef(false);
  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);

  const submitForm = form.handleSubmit((values) => {
    setFailure(null);
    setNotice(null);
    setFormNotice(null);
    const problem = stockProblem?.(values, item);
    if (problem) {
      form.setError(
        problem.field,
        { type: "stock", message: problem.message },
        { shouldFocus: true },
      );
      return;
    }
    setReview({ ...toReview(values, item), reviewedVersion: item.version });
  });

  const confirm = async () => {
    if (review === null || confirming.current) return;
    confirming.current = true;
    setSending(true);
    setNotice(null);
    const outcome = await control.start(review.request, review.unit, review.reviewedVersion);
    confirming.current = false;
    if (!mounted.current) return;
    setSending(false);
    switch (outcome.kind) {
      case "ignored":
        return;
      case "stale":
        if (!outcome.stillApplies) {
          onSettled(outcome);
          return;
        }
        {
          // The current stock may no longer allow the change: back to the form, which shows the new figures.
          const problem = stockProblem?.(form.getValues(), outcome.item);
          if (problem) {
            setReview(null);
            setFormNotice(
              problem.notice ??
                "The stock of this product changed since you opened this form, for example in another tab, and it no longer allows this change. Nothing was sent.",
            );
            form.setError(problem.field, { type: "stock", message: problem.message });
            return;
          }
        }
        // Shown again with the stock as it is now; no key exists yet, and only a new confirmation sends.
        setReview({
          ...toReview(form.getValues(), outcome.item),
          reviewedVersion: outcome.item.version,
        });
        setNotice({
          severity: "warning",
          message:
            "The stock of this product changed since you opened this form, for example in another tab. Check the figures below, which are current, and confirm again. Nothing was sent.",
        });
        return;
      case "rejected": {
        const code = getErrorCode(outcome.error);
        if (code !== undefined && staleStockCodes.has(code)) {
          onSettled(outcome);
          return;
        }
        // Back to the form with the server's messages on the fields; only a field the refusal names is emptied.
        setReview(null);
        const refusedNotice = code === undefined ? undefined : refusalNotices?.[code];
        if (refusedNotice !== undefined) setFormNotice(refusedNotice);
        else setFailure(outcome.error);
        applyServerFieldErrors(outcome.error, form.setError, serverFields);
        const refused = code === undefined ? undefined : refusalFields?.[code];
        if (refused) {
          if (refused.clear) form.resetField(refused.field);
          form.setError(refused.field, { type: "server", message: refused.message });
        }
        return;
      }
      case "success":
      case "uncertain":
      case "conflict":
      case "pending-exists":
      case "changed":
        onSettled(outcome);
        return;
      default:
        setNotice(noticeOf(outcome));
    }
  };

  if (review !== null) {
    return (
      <ConfirmDialog
        open
        title={confirmTitle}
        description={
          <>
            {notice ? (
              <Alert severity={notice.severity} role="alert" sx={{ mb: 2 }}>
                {notice.message}
              </Alert>
            ) : null}
            <Box sx={{ mb: 2 }}>{confirmIntro}</Box>
            <SummaryList rows={review.summary} />
          </>
        }
        confirmLabel={confirmLabel}
        cancelLabel="Back"
        pending={sending}
        onConfirm={() => void confirm()}
        onClose={() => {
          setNotice(null);
          setReview(null);
        }}
      />
    );
  }

  return (
    <FormDialog
      open
      title={title}
      submitLabel="Review"
      error={failure}
      onSubmit={(event) => void submitForm(event)}
      onClose={onClose}
    >
      {formNotice ? (
        <Alert severity="warning" role="alert">
          {formNotice}
        </Alert>
      ) : null}
      {children}
    </FormDialog>
  );
}
