import { zodResolver } from "@hookform/resolvers/zod";
import Alert from "@mui/material/Alert";
import FormControlLabel from "@mui/material/FormControlLabel";
import MenuItem from "@mui/material/MenuItem";
import Switch from "@mui/material/Switch";
import { Controller, useForm } from "react-hook-form";
import { z } from "zod";

import { FormDialog } from "@/components/FormDialog";
import { FormTextField } from "@/components/FormTextField";
import { applyServerFieldErrors } from "@/components/serverFieldErrors";

import { useAllShops, useCategoryOptions, useSaveProduct } from "./hooks";
import type { AdminProduct, ProductScope } from "./types";

/**
 * Same rules as ProductAdministrationService: name ≤ 200, description ≤ 2000, SKU ≤ 100 of letters,
 * digits, '-', '_', '.', and a price above 0 and at most 1,000,000 with two decimals.
 */
const productSchema = z.object({
  shopId: z.string(),
  categoryId: z.string().min(1, "Choose a category."),
  name: z.string().trim().min(1, "Name is required.").max(200, "Use 200 characters or fewer."),
  description: z.string().trim().max(2000, "Use 2000 characters or fewer."),
  sku: z
    .string()
    .trim()
    .min(1, "SKU is required.")
    .max(100, "Use 100 characters or fewer.")
    .regex(
      /^[A-Za-z0-9][A-Za-z0-9._-]*$/,
      "Use letters, digits, '-', '_' or '.', starting with a letter or digit.",
    ),
  price: z
    .string()
    .trim()
    .regex(/^\d{1,7}(\.\d{1,2})?$/, "Enter an amount with at most two decimals, e.g. 149.50.")
    .refine((value) => {
      const amount = Number(value);
      return amount > 0 && amount <= 1_000_000;
    }, "Price must be more than 0 and at most 1,000,000."),
  isAvailable: z.boolean(),
});
type ProductValues = z.infer<typeof productSchema>;

const fields = ["shopId", "categoryId", "name", "description", "sku", "price"] as const;

export function ProductFormDialog({
  scope,
  product,
  onClose,
}: {
  scope: ProductScope;
  /** The product to edit, or null to create one. */
  product: AdminProduct | null;
  onClose: (saved?: AdminProduct) => void;
}) {
  const isAdmin = scope.kind === "admin";
  const choosesShop = isAdmin && product === null;
  const save = useSaveProduct(scope);
  const categories = useCategoryOptions(scope);
  const shops = useAllShops(choosesShop);

  const form = useForm<ProductValues>({
    resolver: zodResolver(
      choosesShop
        ? productSchema.extend({ shopId: z.string().min(1, "Choose a shop.") })
        : productSchema,
    ),
    defaultValues: {
      shopId: "",
      categoryId: product?.categoryId ?? "",
      name: product?.name ?? "",
      description: product?.description ?? "",
      sku: product?.sku ?? "",
      price: product ? product.price.toFixed(2) : "",
      isAvailable: product?.isAvailable ?? true,
    },
  });

  const submit = form.handleSubmit((values) =>
    save.mutate(
      {
        product,
        input: {
          categoryId: values.categoryId,
          name: values.name,
          description: values.description || null,
          sku: values.sku,
          price: Number(values.price),
          isAvailable: values.isAvailable,
          shopId: choosesShop ? values.shopId : undefined,
        },
      },
      {
        onSuccess: (saved) => onClose(saved),
        onError: (error) => applyServerFieldErrors(error, form.setError, fields),
      },
    ),
  );

  // The product's current category stays selectable even if it has since been deactivated.
  const categoryOptions = [...(categories.data ?? [])];
  if (product && !categoryOptions.some((category) => category.id === product.categoryId)) {
    categoryOptions.unshift({
      id: product.categoryId,
      name: `${product.categoryName} (inactive)`,
      description: null,
      sortOrder: -1,
    });
  }

  return (
    <FormDialog
      open
      title={product ? `Edit ${product.name}` : "New product"}
      submitLabel={product ? "Save changes" : "Create product"}
      pending={save.isPending}
      error={save.error}
      onSubmit={submit}
      onClose={() => onClose()}
    >
      {!isAdmin ? (
        <Alert severity="info" role="note">
          {product
            ? "Changes to the name, description, category or image of an approved product send it back for review. Price, SKU and availability changes apply immediately."
            : "New products are reviewed by Dharma before customers can see them."}
        </Alert>
      ) : null}
      {choosesShop ? (
        <FormTextField
          control={form.control}
          name="shopId"
          label="Shop"
          select
          required
          disabled={shops.isPending || shops.isError}
          helperText={shops.isError ? "Shops could not be loaded. Close and try again." : undefined}
        >
          {(shops.data ?? []).map((shop) => (
            <MenuItem key={shop.id} value={shop.id}>
              {shop.name}
              {shop.isActive ? "" : " (inactive)"}
            </MenuItem>
          ))}
        </FormTextField>
      ) : null}
      <FormTextField
        control={form.control}
        name="categoryId"
        label="Category"
        select
        required
        disabled={categories.isPending || categories.isError}
        helperText={
          categories.isError ? "Categories could not be loaded. Close and try again." : undefined
        }
      >
        {categoryOptions.map((category) => (
          <MenuItem key={category.id} value={category.id}>
            {category.name}
          </MenuItem>
        ))}
      </FormTextField>
      <FormTextField control={form.control} name="name" label="Name" required />
      <FormTextField
        control={form.control}
        name="sku"
        label="SKU"
        required
        helperText="Unique within the shop."
      />
      <FormTextField
        control={form.control}
        name="price"
        label="Price (INR)"
        required
        slotProps={{ htmlInput: { inputMode: "decimal" } }}
      />
      <FormTextField
        control={form.control}
        name="description"
        label="Description"
        multiline
        minRows={3}
      />
      <Controller
        name="isAvailable"
        control={form.control}
        render={({ field }) => (
          <FormControlLabel
            control={
              <Switch
                checked={field.value}
                onChange={(event) => field.onChange(event.target.checked)}
                onBlur={field.onBlur}
                slotProps={{ input: { ref: field.ref } }}
              />
            }
            label="Available to order"
          />
        )}
      />
    </FormDialog>
  );
}
