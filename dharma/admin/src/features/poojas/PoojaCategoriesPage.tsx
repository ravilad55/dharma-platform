import { zodResolver } from "@hookform/resolvers/zod";
import AddIcon from "@mui/icons-material/Add";
import Alert from "@mui/material/Alert";
import Box from "@mui/material/Box";
import Button from "@mui/material/Button";
import Card from "@mui/material/Card";
import Chip from "@mui/material/Chip";
import Typography from "@mui/material/Typography";
import { useState } from "react";
import { useForm } from "react-hook-form";

import { DataTable, type DataTableColumn } from "@/components/DataTable";
import { FormTextField } from "@/components/FormTextField";
import { PageHeader } from "@/components/PageHeader";
import { applyServerFieldErrors } from "@/components/serverFieldErrors";
import { ChangeDialog, type CloseDialog } from "@/features/food/ChangeDialog";
import { useNotice } from "@/features/food/useNotice";

import { poojaCategoryApi } from "./api";
import { useIsContentApprover, usePoojaCategories, usePoojaChange } from "./hooks";
import { categoryFields, categorySchema, type CategoryValues, toCategoryInput } from "./rules";
import { StepDialog } from "./StepDialog";
import type { PoojaCategory, PoojaCategoryInput } from "./types";

type Open = { action: "edit" | "toggle"; category: PoojaCategory } | { action: "new" };

const poojas = (count: number) => (count === 1 ? "1 published Pooja" : `${count} published Poojas`);

/** Categories of the Pooja catalogue. They are never deleted, only deactivated. */
export function PoojaCategoriesPage() {
  const categories = usePoojaCategories();
  const mayChange = useIsContentApprover();
  const [dialog, setDialog] = useState<Open | null>(null);
  const { notice, notify } = useNotice();
  const close: CloseDialog = (message) => {
    setDialog(null);
    notify(message);
  };

  const columns: DataTableColumn<PoojaCategory>[] = [
    {
      id: "name",
      header: "Category",
      cell: ({ name, description }) => (
        <Box sx={{ maxWidth: 420, overflowWrap: "anywhere" }}>
          <Typography component="span" sx={{ fontWeight: 600, display: "block" }}>
            {name}
          </Typography>
          {description ? (
            <Typography component="span" variant="body2" color="text.secondary">
              {description}
            </Typography>
          ) : null}
        </Box>
      ),
    },
    {
      id: "status",
      header: "Status",
      cell: ({ isActive }) => (
        <Chip
          size="small"
          variant="outlined"
          color={isActive ? "success" : "default"}
          label={isActive ? "Active" : "Inactive"}
        />
      ),
    },
    {
      id: "poojas",
      header: "Published Poojas",
      align: "right",
      cell: ({ publishedPoojas }) => publishedPoojas,
    },
    {
      id: "order",
      header: "Display order",
      align: "right",
      cell: ({ displayOrder }) => displayOrder,
    },
    ...(mayChange
      ? [
          {
            id: "actions",
            header: "Actions",
            align: "right",
            cell: (category) => (
              <Box sx={{ display: "flex", gap: 1, justifyContent: "flex-end" }}>
                <Button
                  size="small"
                  variant="outlined"
                  aria-label={`Edit ${category.name}`}
                  onClick={() => setDialog({ action: "edit", category })}
                >
                  Edit
                </Button>
                <Button
                  size="small"
                  variant="outlined"
                  color={category.isActive ? "error" : "primary"}
                  aria-label={`${category.isActive ? "Deactivate" : "Activate"} ${category.name}`}
                  onClick={() => setDialog({ action: "toggle", category })}
                >
                  {category.isActive ? "Deactivate" : "Activate"}
                </Button>
              </Box>
            ),
          } satisfies DataTableColumn<PoojaCategory>,
        ]
      : []),
  ];

  return (
    <>
      <PageHeader
        title="Pooja categories"
        description="How customers find Poojas. Separate from the product categories of the shop."
        actions={
          mayChange ? (
            <Button
              variant="contained"
              startIcon={<AddIcon />}
              onClick={() => setDialog({ action: "new" })}
            >
              New category
            </Button>
          ) : undefined
        }
      />
      {mayChange ? null : (
        <Alert severity="info" role="note" sx={{ mb: 2 }}>
          Customers see a change of a category at once, so only a content approver can change
          categories.
        </Alert>
      )}
      <Card>
        <DataTable
          label="Pooja categories"
          columns={columns}
          rows={categories.data}
          getRowId={(category) => category.id}
          isPending={categories.isPending}
          isFetching={categories.isFetching && !categories.isPending}
          error={categories.isError ? categories.error : undefined}
          onRetry={() => void categories.refetch()}
          emptyTitle="No categories yet"
          emptyMessage="A Pooja needs a category before it can be written."
        />
      </Card>
      {dialog?.action === "new" ? <CategoryDialog onClose={close} /> : null}
      {dialog?.action === "edit" ? (
        <CategoryDialog category={dialog.category} onClose={close} />
      ) : null}
      {dialog?.action === "toggle" ? (
        <ToggleDialog category={dialog.category} onClose={close} />
      ) : null}
      {notice}
    </>
  );
}

function CategoryDialog({ category, onClose }: { category?: PoojaCategory; onClose: CloseDialog }) {
  // Creating again after a lost answer is safe: the name is unique, so a second one is refused.
  const change = usePoojaChange((input: PoojaCategoryInput) =>
    category ? poojaCategoryApi.update(category, input) : poojaCategoryApi.create(input),
  );
  const form = useForm<CategoryValues>({
    resolver: zodResolver(categorySchema),
    defaultValues: {
      name: category?.name ?? "",
      description: category?.description ?? "",
      displayOrder: String(category?.displayOrder ?? 0),
    },
  });
  return (
    <ChangeDialog
      title={category ? `Edit ${category.name}` : "New category"}
      submitLabel={category ? "Save category" : "Create category"}
      change={change}
      onSubmit={form.handleSubmit((values) =>
        change.mutate(toCategoryInput(values), {
          onSuccess: () =>
            onClose(category ? "The category was saved." : "The category was created, inactive."),
          onError: (error) => applyServerFieldErrors(error, form.setError, categoryFields),
        }),
      )}
      onClose={onClose}
    >
      <Alert severity="info" role="note">
        {category
          ? category.isActive
            ? "This category is active. Customers see the change at once, without a further approval."
            : "This category is inactive. Customers do not see it."
          : "The category starts inactive. Customers see it after you activate it."}
      </Alert>
      <FormTextField control={form.control} name="name" label="Name" required />
      <FormTextField
        control={form.control}
        name="description"
        label="Description"
        multiline
        minRows={2}
        helperText="Optional. Customers can read it."
      />
      <FormTextField
        control={form.control}
        name="displayOrder"
        label="Display order"
        required
        helperText="Small numbers come first."
        slotProps={{ htmlInput: { inputMode: "numeric" } }}
      />
    </ChangeDialog>
  );
}

function ToggleDialog({ category, onClose }: { category: PoojaCategory; onClose: CloseDialog }) {
  const { name, isActive, publishedPoojas } = category;
  return (
    <StepDialog
      title={`${isActive ? "Deactivate" : "Activate"} ${name}?`}
      submitLabel={isActive ? "Deactivate" : "Activate"}
      tone={isActive ? "danger" : "default"}
      run={() => poojaCategoryApi.setActive(category, !isActive)}
      done={isActive ? "The category is inactive." : "The category is active."}
      onClose={onClose}
    >
      {isActive
        ? `Customers stop seeing this category and its ${poojas(publishedPoojas)} at once. The Poojas stay published and come back when you activate the category again.`
        : `Customers see this category and its ${poojas(publishedPoojas)}.`}
    </StepDialog>
  );
}
