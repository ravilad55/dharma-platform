import { zodResolver } from "@hookform/resolvers/zod";
import Box from "@mui/material/Box";
import Button from "@mui/material/Button";
import Card from "@mui/material/Card";
import Chip from "@mui/material/Chip";
import LinearProgress from "@mui/material/LinearProgress";
import MenuItem from "@mui/material/MenuItem";
import Table from "@mui/material/Table";
import TableBody from "@mui/material/TableBody";
import TableCell from "@mui/material/TableCell";
import TableContainer from "@mui/material/TableContainer";
import TableHead from "@mui/material/TableHead";
import TablePagination from "@mui/material/TablePagination";
import TableRow from "@mui/material/TableRow";
import { useState } from "react";
import { useForm } from "react-hook-form";
import { z } from "zod";

import { FormTextField } from "@/components/FormTextField";
import { InfoNotice } from "@/components/InfoNotice";
import { PageHeader } from "@/components/PageHeader";
import { EmptyState, ErrorState, TableSkeleton } from "@/components/StateViews";

import { formatMoney } from "./format";
import { useProductCategories, useProducts } from "./hooks";
import type { ProductQuery } from "./types";

/** Same limits as ProductsController: search ≤ 100 characters, pageSize 1–100. */
const filterSchema = z.object({
  search: z.string().trim().max(100, "Use 100 characters or fewer."),
  categoryId: z.string(),
});
type FilterValues = z.infer<typeof filterSchema>;

const pageSizeOptions = [10, 20, 50];

export function ProductsPage() {
  const [query, setQuery] = useState<ProductQuery>({ page: 1, pageSize: 20 });
  const products = useProducts(query);
  const categories = useProductCategories();

  const filterForm = useForm<FilterValues>({
    resolver: zodResolver(filterSchema),
    defaultValues: { search: "", categoryId: "" },
  });

  const applyFilters = filterForm.handleSubmit((values) =>
    setQuery((current) => ({
      ...current,
      page: 1,
      search: values.search,
      categoryId: values.categoryId,
    })),
  );

  return (
    <>
      <PageHeader title="Products" description="Pooja Samagri products across all shops." />
      <InfoNotice>
        Read-only. Only active, available products from active shops are listed, because the API
        exposes the customer-facing catalog only. Hidden or unavailable products, stock and editing
        require admin endpoints that do not exist yet.
      </InfoNotice>

      <Card sx={{ mb: 2, p: 2 }}>
        <Box
          component="form"
          role="search"
          aria-label="Filter products"
          noValidate
          onSubmit={applyFilters}
          sx={{ display: "flex", flexWrap: "wrap", gap: 2, alignItems: "flex-start" }}
        >
          <Box sx={{ flex: "2 1 240px" }}>
            <FormTextField
              control={filterForm.control}
              name="search"
              label="Search by name or description"
              size="small"
            />
          </Box>
          <Box sx={{ flex: "1 1 200px" }}>
            <FormTextField
              control={filterForm.control}
              name="categoryId"
              label="Category"
              size="small"
              select
              disabled={categories.isPending || categories.isError}
              helperText={categories.isError ? "Categories could not be loaded." : undefined}
            >
              <MenuItem value="">All categories</MenuItem>
              {(categories.data ?? []).map((category) => (
                <MenuItem key={category.id} value={category.id}>
                  {category.name}
                </MenuItem>
              ))}
            </FormTextField>
          </Box>
          <Button type="submit" variant="contained">
            Apply filters
          </Button>
        </Box>
      </Card>

      <Card>
        {products.isFetching && !products.isPending ? (
          <LinearProgress aria-label="Refreshing products" />
        ) : null}
        {products.isPending ? (
          <TableSkeleton label="Loading products" />
        ) : products.isError ? (
          <ErrorState error={products.error} onRetry={() => void products.refetch()} />
        ) : products.data.items.length === 0 ? (
          <EmptyState title="No products found" message="Try a different search or category." />
        ) : (
          <>
            <TableContainer>
              <Table aria-label="Products" sx={{ minWidth: 640 }}>
                <TableHead>
                  <TableRow>
                    <TableCell>Product</TableCell>
                    <TableCell>Category</TableCell>
                    <TableCell>Shop</TableCell>
                    <TableCell align="right">Price</TableCell>
                    <TableCell>Status</TableCell>
                  </TableRow>
                </TableHead>
                <TableBody>
                  {products.data.items.map((product) => (
                    <TableRow key={product.id} hover>
                      <TableCell sx={{ fontWeight: 600 }}>{product.name}</TableCell>
                      <TableCell>{product.category.name}</TableCell>
                      <TableCell>{product.shopName}</TableCell>
                      <TableCell align="right">
                        {formatMoney(product.price, product.currency)}
                      </TableCell>
                      <TableCell>
                        <Chip
                          size="small"
                          label={product.isAvailable ? "Available" : "Unavailable"}
                          color={product.isAvailable ? "success" : "default"}
                          variant="outlined"
                        />
                      </TableCell>
                    </TableRow>
                  ))}
                </TableBody>
              </Table>
            </TableContainer>
            <TablePagination
              component="div"
              count={products.data.totalCount}
              page={query.page - 1}
              rowsPerPage={query.pageSize}
              rowsPerPageOptions={pageSizeOptions}
              onPageChange={(_, page) => setQuery((current) => ({ ...current, page: page + 1 }))}
              onRowsPerPageChange={(event) =>
                setQuery((current) => ({
                  ...current,
                  page: 1,
                  pageSize: Number(event.target.value),
                }))
              }
            />
          </>
        )}
      </Card>
    </>
  );
}
