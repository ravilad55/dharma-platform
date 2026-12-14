import Card from "@mui/material/Card";
import Table from "@mui/material/Table";
import TableBody from "@mui/material/TableBody";
import TableCell from "@mui/material/TableCell";
import TableContainer from "@mui/material/TableContainer";
import TableHead from "@mui/material/TableHead";
import TableRow from "@mui/material/TableRow";

import { InfoNotice } from "@/components/InfoNotice";
import { PageHeader } from "@/components/PageHeader";
import { EmptyState, ErrorState, TableSkeleton } from "@/components/StateViews";

import { useProductCategories } from "./hooks";

export function CategoriesPage() {
  const categories = useProductCategories();

  return (
    <>
      <PageHeader
        title="Product categories"
        description="Pooja Samagri categories shown to customers."
      />
      <InfoNotice>
        Read-only. Only active categories are listed, because the API exposes the customer-facing
        list only. Creating, editing and deactivating categories requires admin endpoints that do
        not exist yet.
      </InfoNotice>
      <Card>
        {categories.isPending ? (
          <TableSkeleton label="Loading categories" />
        ) : categories.isError ? (
          <ErrorState error={categories.error} onRetry={() => void categories.refetch()} />
        ) : categories.data.length === 0 ? (
          <EmptyState title="No categories" message="No active product categories are published." />
        ) : (
          <TableContainer>
            <Table aria-label="Product categories">
              <TableHead>
                <TableRow>
                  <TableCell>Name</TableCell>
                  <TableCell>Description</TableCell>
                  <TableCell align="right">Display order</TableCell>
                </TableRow>
              </TableHead>
              <TableBody>
                {categories.data.map((category) => (
                  <TableRow key={category.id} hover>
                    <TableCell sx={{ fontWeight: 600 }}>{category.name}</TableCell>
                    <TableCell>{category.description ?? "—"}</TableCell>
                    <TableCell align="right">{category.sortOrder}</TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          </TableContainer>
        )}
      </Card>
    </>
  );
}
