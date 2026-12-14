import { zodResolver } from "@hookform/resolvers/zod";
import { useForm } from "react-hook-form";
import { z } from "zod";

import { FormDialog } from "@/components/FormDialog";
import { FormTextField } from "@/components/FormTextField";
import { applyServerFieldErrors } from "@/components/serverFieldErrors";

import { useSaveCategory } from "./hooks";
import type { AdminCategory } from "./types";

/** Same limits as CategoryAdministrationService: name ≤ 100, description ≤ 500, order 0–9999. */
const categorySchema = z.object({
  name: z.string().trim().min(1, "Name is required.").max(100, "Use 100 characters or fewer."),
  description: z.string().trim().max(500, "Use 500 characters or fewer."),
  sortOrder: z
    .string()
    .trim()
    .regex(/^\d{1,4}$/, "Enter a whole number from 0 to 9999."),
});
type CategoryValues = z.infer<typeof categorySchema>;

const fields = ["name", "description", "sortOrder"] as const;

export function CategoryFormDialog({
  category,
  onClose,
}: {
  /** The category to edit, or null to create one. */
  category: AdminCategory | null;
  onClose: (saved?: AdminCategory) => void;
}) {
  const save = useSaveCategory();
  const form = useForm<CategoryValues>({
    resolver: zodResolver(categorySchema),
    defaultValues: {
      name: category?.name ?? "",
      description: category?.description ?? "",
      sortOrder: String(category?.sortOrder ?? 0),
    },
  });

  const submit = form.handleSubmit((values) =>
    save.mutate(
      {
        category,
        input: {
          name: values.name,
          description: values.description || null,
          sortOrder: Number(values.sortOrder),
        },
      },
      {
        onSuccess: (saved) => onClose(saved),
        onError: (error) => applyServerFieldErrors(error, form.setError, fields),
      },
    ),
  );

  return (
    <FormDialog
      open
      title={category ? `Edit ${category.name}` : "New category"}
      submitLabel={category ? "Save changes" : "Create category"}
      pending={save.isPending}
      error={save.error}
      onSubmit={submit}
      onClose={() => onClose()}
    >
      <FormTextField control={form.control} name="name" label="Name" required />
      <FormTextField
        control={form.control}
        name="description"
        label="Description"
        multiline
        minRows={2}
      />
      <FormTextField
        control={form.control}
        name="sortOrder"
        label="Display order"
        slotProps={{ htmlInput: { inputMode: "numeric" } }}
        helperText="Lower numbers are shown first."
      />
    </FormDialog>
  );
}
