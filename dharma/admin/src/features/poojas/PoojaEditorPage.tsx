import { zodResolver } from "@hookform/resolvers/zod";
import DeleteOutlineIcon from "@mui/icons-material/DeleteOutlined";
import Alert from "@mui/material/Alert";
import Box from "@mui/material/Box";
import Button from "@mui/material/Button";
import FormControlLabel from "@mui/material/FormControlLabel";
import IconButton from "@mui/material/IconButton";
import MenuItem from "@mui/material/MenuItem";
import Stack from "@mui/material/Stack";
import Switch from "@mui/material/Switch";
import Typography from "@mui/material/Typography";
import { type ReactNode, useState } from "react";
import {
  type Control,
  Controller,
  type FieldPath,
  useFieldArray,
  useForm,
  useWatch,
} from "react-hook-form";
import { Link as RouterLink, useNavigate, useParams } from "react-router";

import { getErrorMessage } from "@/api/errors";
import { FormTextField } from "@/components/FormTextField";
import { PageBreadcrumbs } from "@/components/PageBreadcrumbs";
import { PageHeader } from "@/components/PageHeader";
import { EmptyState, ErrorState, TableSkeleton } from "@/components/StateViews";
import { bringIntoView } from "@/features/food/bringIntoView";
import { options } from "@/features/food/labels";
import { MoveButtons } from "@/features/food/menu/MoveButtons";
import { isStale } from "@/features/food/rules";
import { Section } from "@/features/food/Section";

import { poojaApi } from "./api";
import { usePooja, usePoojaCategories, usePoojaChange } from "./hooks";
import { arrangementLabels, supplierLabels } from "./labels";
import { poojaPath, poojasPath } from "./paths";
import { ProductPicker } from "./ProductPicker";
import {
  type ContentForm,
  contentSchema,
  isPoojaOutcomeUnknown,
  limits,
  newCharge,
  newSamagriItem,
  serverFieldErrors,
  toContentInput,
  toForm,
} from "./rules";
import type { AdminPooja, PoojaContentInput } from "./types";

type FormControl = Control<ContentForm>;

export function NewPoojaPage() {
  return <Editor />;
}

export function EditPoojaPage() {
  const { poojaId = "" } = useParams();
  return <LoadedEditor key={poojaId} poojaId={poojaId} />;
}

function LoadedEditor({ poojaId }: { poojaId: string }) {
  const query = usePooja(poojaId);
  // The form starts from what the server says now, not from what an earlier page still remembers.
  const [ready, setReady] = useState<AdminPooja | null>(null);
  if (!ready && query.isFetchedAfterMount && query.data && !query.isError) setReady(query.data);
  if (ready) {
    const { status } = ready.working ?? {};
    if (ready.publication !== "archived" && (status === "draft" || status === "rejected")) {
      return <Editor pooja={ready} />;
    }
    return (
      <>
        <Crumbs pooja={ready} />
        <EmptyState
          title="This version cannot be edited"
          message="Only a draft or a rejected version can be edited. Withdraw a submitted or approved version first, or start a new version of a published Pooja."
        />
      </>
    );
  }
  return (
    <>
      <Crumbs />
      {query.isError ? (
        <ErrorState
          title="Could not load this Pooja"
          error={query.error}
          onRetry={() => void query.refetch()}
        />
      ) : (
        <TableSkeleton label="Loading the Pooja" />
      )}
    </>
  );
}

const nameOf = (pooja: AdminPooja) => (pooja.working ?? pooja.live)?.name ?? "Pooja";

function Crumbs({ pooja }: { pooja?: AdminPooja }) {
  return (
    <PageBreadcrumbs
      parents={[
        { label: "Poojas", to: poojasPath },
        ...(pooja ? [{ label: nameOf(pooja), to: poojaPath(pooja.id) }] : []),
      ]}
      current={pooja ? "Edit" : "Pooja"}
    />
  );
}

/** The whole content of a draft. It is saved as a whole, with the version that was opened. */
function Editor({ pooja }: { pooja?: AdminPooja }) {
  const navigate = useNavigate();
  const working = pooja?.working ?? null;
  const change = usePoojaChange((input: PoojaContentInput) =>
    pooja ? poojaApi.updateDraft(pooja, input) : poojaApi.create(input),
  );
  const form = useForm<ContentForm>({
    resolver: zodResolver(contentSchema),
    defaultValues: toForm(working),
  });
  const { control } = form;
  const stale = isStale(change.error);
  // Nothing but the list can tell whether a lost answer had created the Pooja.
  const uncertain = !pooja && isPoojaOutcomeUnknown(change.error);
  const back = pooja ? poojaPath(pooja.id) : poojasPath;

  const submit = form.handleSubmit((values) =>
    change.mutate(toContentInput(values), {
      onSuccess: ({ id }) => void navigate(poojaPath(id)),
      onError: (error) => {
        for (const [field, message] of serverFieldErrors(error)) {
          form.setError(field as FieldPath<ContentForm>, { type: "server", message });
        }
      },
    }),
  );

  return (
    <>
      {pooja ? (
        <Crumbs pooja={pooja} />
      ) : (
        <PageBreadcrumbs parents={[{ label: "Poojas", to: poojasPath }]} current="New Pooja" />
      )}
      <PageHeader
        title={pooja && working ? `Edit version ${working.number}` : "New Pooja"}
        description="Customers see nothing of a draft. It has to be approved and published first."
      />
      <form noValidate onSubmit={(event) => void submit(event)}>
        <BasicsSection control={control} />
        <PriceSection control={control} />
        <SamagriSection control={control} />
        {stale || uncertain ? (
          <Alert
            ref={bringIntoView}
            severity="warning"
            sx={{ mb: 2 }}
            action={
              <Button color="inherit" size="small" component={RouterLink} to={back}>
                Show the latest
              </Button>
            }
          >
            {stale
              ? "Somebody else changed this after you opened it, so your change was not saved. Copy what you want to keep, then look at the latest data."
              : "No answer arrived, so the Pooja may have been created already. Look for it in the list before you try again."}
          </Alert>
        ) : change.error ? (
          <Alert ref={bringIntoView} severity="error" sx={{ mb: 2 }}>
            {getErrorMessage(change.error)}
          </Alert>
        ) : form.formState.isSubmitted && !form.formState.isValid ? (
          <Alert severity="error" sx={{ mb: 2 }}>
            Please check the highlighted fields.
          </Alert>
        ) : null}
        <Box sx={{ display: "flex", gap: 1, justifyContent: "flex-end" }}>
          <Button component={RouterLink} to={back} disabled={change.isPending}>
            Cancel
          </Button>
          <Button
            type="submit"
            variant="contained"
            disabled={change.isPending || stale || uncertain}
          >
            Save draft
          </Button>
        </Box>
      </form>
    </>
  );
}

function BasicsSection({ control }: { control: FormControl }) {
  const categories = usePoojaCategories();
  const field = (
    name: FieldPath<ContentForm>,
    label: string,
    more: Partial<Parameters<typeof FormTextField<ContentForm>>[0]> = {},
  ) => <FormTextField control={control} name={name} label={label} {...more} />;
  return (
    <Section title="Service">
      <Stack spacing={2} sx={{ pt: 1 }}>
        {categories.isError ? (
          <Alert
            severity="error"
            action={
              <Button color="inherit" size="small" onClick={() => void categories.refetch()}>
                Try again
              </Button>
            }
          >
            The categories could not be loaded.
          </Alert>
        ) : !categories.data ? (
          <TableSkeleton label="Loading the categories" rows={1} />
        ) : categories.data.length === 0 ? (
          <Alert severity="info">
            There is no category yet. A content approver has to create one first.
          </Alert>
        ) : (
          field("categoryId", "Category", {
            required: true,
            select: true,
            children: categories.data.map(({ id, name, isActive }) => (
              <MenuItem key={id} value={id}>
                {isActive ? name : `${name} (inactive)`}
              </MenuItem>
            )),
          })
        )}
        {field("name", "Name", { required: true })}
        {field("shortDescription", "Short description", {
          required: true,
          helperText: "One or two sentences for lists, at most 300 characters.",
        })}
        {field("description", "Description", { required: true, multiline: true, minRows: 4 })}
        {field("instructions", "Instructions for the customer", {
          multiline: true,
          minRows: 3,
          helperText: "Optional. What the customer prepares.",
        })}
        {field("locationNotes", "Requirements for the place", {
          multiline: true,
          minRows: 2,
          helperText: "Optional. For example open air, or space for a fire.",
        })}
        <Row>
          {field("durationMinutes", "Duration in minutes", {
            required: true,
            helperText: "In steps of 15.",
            slotProps: { htmlInput: { inputMode: "numeric" } },
          })}
          {field("requiredPandits", "Number of Pandits", {
            required: true,
            helperText: "At least 1. Pandits are not assigned here.",
            slotProps: { htmlInput: { inputMode: "numeric" } },
          })}
          {field("displayOrder", "Display order", {
            required: true,
            helperText: "Small numbers come first.",
            slotProps: { htmlInput: { inputMode: "numeric" } },
          })}
        </Row>
        {field("languages", "Languages", {
          helperText: "Optional. Separate languages with commas, for example Marathi, Sanskrit.",
        })}
        <Typography variant="body2" color="text.secondary">
          Do not enter phone numbers, email addresses or numbers of identity documents in any field.
        </Typography>
      </Stack>
    </Section>
  );
}

function PriceSection({ control }: { control: FormControl }) {
  const { fields, append, move, remove } = useFieldArray({ control, name: "charges" });
  return (
    <Section title="Price">
      <Stack spacing={2} sx={{ pt: 1 }}>
        <Box sx={{ maxWidth: 320 }}>
          <FormTextField
            control={control}
            name="basePrice"
            label="Base price in ₹"
            required
            slotProps={{ htmlInput: { inputMode: "decimal" } }}
          />
        </Box>
        <Typography variant="body2" color="text.secondary">
          For the whole Pooja, for all Pandits together. Everything that every customer has to pay
          belongs in the base price; the charges below are extras that a customer can choose.
        </Typography>
        {fields.map((entry, index) => (
          <Entry
            key={entry.id}
            title={`Charge ${index + 1}`}
            index={index}
            count={fields.length}
            onMove={move}
            onRemove={() => remove(index)}
          >
            <Row>
              <FormTextField
                control={control}
                name={`charges.${index}.name`}
                label="Name"
                required
              />
              <FormTextField
                control={control}
                name={`charges.${index}.amount`}
                label="Amount in ₹"
                required
                slotProps={{ htmlInput: { inputMode: "decimal" } }}
              />
            </Row>
            <FormTextField
              control={control}
              name={`charges.${index}.description`}
              label="Description"
              required
              multiline
              helperText="What the customer gets for it."
            />
          </Entry>
        ))}
        <Box>
          <Button
            variant="outlined"
            size="small"
            disabled={fields.length >= limits.charges}
            onClick={() => append(newCharge)}
          >
            Add an optional charge
          </Button>
        </Box>
      </Stack>
    </Section>
  );
}

function SamagriSection({ control }: { control: FormControl }) {
  const { fields, append, move, remove } = useFieldArray({ control, name: "samagri" });
  const arrangement = useWatch({ control, name: "samagriArrangement" });
  return (
    <Section title="Samagri">
      <Stack spacing={2} sx={{ pt: 1 }}>
        <FormTextField
          control={control}
          name="samagriArrangement"
          label="Arrangement"
          select
          required
          helperText="The rule for the whole Pooja. Single items can have another supplier."
        >
          {options(arrangementLabels).map(({ value, label }) => (
            <MenuItem key={value} value={value}>
              {label}
            </MenuItem>
          ))}
        </FormTextField>
        {fields.map((entry, index) => (
          <Entry
            key={entry.id}
            title={`Item ${index + 1}`}
            index={index}
            count={fields.length}
            onMove={move}
            onRemove={() => remove(index)}
          >
            <Row>
              <FormTextField
                control={control}
                name={`samagri.${index}.name`}
                label="Name"
                required
              />
              <FormTextField
                control={control}
                name={`samagri.${index}.quantity`}
                label="Quantity"
                slotProps={{ htmlInput: { inputMode: "decimal" } }}
              />
              <FormTextField
                control={control}
                name={`samagri.${index}.unit`}
                label="Unit"
                helperText="For example g, pieces or litres."
              />
            </Row>
            <Row>
              <FormTextField
                control={control}
                name={`samagri.${index}.suppliedBy`}
                label="Supplied by"
                select
                required
              >
                {options(supplierLabels).map(({ value, label }) => (
                  <MenuItem key={value} value={value}>
                    {label}
                  </MenuItem>
                ))}
              </FormTextField>
              <Controller
                control={control}
                name={`samagri.${index}.product`}
                render={({ field: { value, onChange, onBlur, ref }, fieldState }) => (
                  <ProductPicker
                    value={value}
                    onChange={onChange}
                    onBlur={onBlur}
                    inputRef={ref}
                    error={fieldState.error?.message}
                  />
                )}
              />
            </Row>
            <FormTextField
              control={control}
              name={`samagri.${index}.description`}
              label="Description"
              multiline
            />
            <Controller
              control={control}
              name={`samagri.${index}.isMandatory`}
              render={({ field }) => (
                <FormControlLabel
                  label="Required for the Pooja"
                  control={
                    <Switch
                      checked={field.value}
                      onChange={(_, checked) => field.onChange(checked)}
                      onBlur={field.onBlur}
                    />
                  }
                />
              )}
            />
          </Entry>
        ))}
        <Box>
          <Button
            variant="outlined"
            size="small"
            disabled={fields.length >= limits.samagri}
            onClick={() => append(newSamagriItem(arrangement))}
          >
            Add an item
          </Button>
        </Box>
      </Stack>
    </Section>
  );
}

function Row({ children }: { children: ReactNode }) {
  return (
    <Box
      sx={{
        display: "grid",
        gap: 2,
        alignItems: "start",
        gridTemplateColumns: { xs: "1fr", sm: "repeat(auto-fit, minmax(180px, 1fr))" },
      }}
    >
      {children}
    </Box>
  );
}

/** One charge or item. The order here is the order for customers. */
function Entry({
  title,
  index,
  count,
  onMove,
  onRemove,
  children,
}: {
  title: string;
  index: number;
  count: number;
  onMove: (from: number, to: number) => void;
  onRemove: () => void;
  children: ReactNode;
}) {
  return (
    <Box
      role="group"
      aria-label={title}
      sx={{ border: 1, borderColor: "divider", borderRadius: 1, p: 2 }}
    >
      <Box sx={{ display: "flex", alignItems: "center", mb: 1 }}>
        <Typography variant="h3" sx={{ flex: 1 }}>
          {title}
        </Typography>
        <MoveButtons name={title} index={index} count={count} onMove={onMove} />
        <IconButton aria-label={`Remove ${title}`} onClick={onRemove}>
          <DeleteOutlineIcon fontSize="small" />
        </IconButton>
      </Box>
      <Stack spacing={2}>{children}</Stack>
    </Box>
  );
}
