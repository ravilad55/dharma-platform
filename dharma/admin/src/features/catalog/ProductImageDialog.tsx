import Alert from "@mui/material/Alert";
import Box from "@mui/material/Box";
import Button from "@mui/material/Button";
import CircularProgress from "@mui/material/CircularProgress";
import Dialog from "@mui/material/Dialog";
import DialogActions from "@mui/material/DialogActions";
import DialogContent from "@mui/material/DialogContent";
import DialogTitle from "@mui/material/DialogTitle";
import Stack from "@mui/material/Stack";
import Typography from "@mui/material/Typography";
import { useId, useState } from "react";

import { FormErrorAlert } from "@/components/FormErrorAlert";

import { useProductAction, useUploadProductImage } from "./hooks";
import { acceptedImageTypes, validateImageFile } from "./imageRules";
import { ProductImage } from "./ProductImage";
import type { AdminProduct, ProductScope } from "./types";

export function ProductImageDialog({
  scope,
  product,
  onClose,
}: {
  scope: ProductScope;
  product: AdminProduct;
  onClose: (saved?: AdminProduct) => void;
}) {
  const titleId = useId();
  const inputId = useId();
  const [file, setFile] = useState<File | null>(null);
  const [fileError, setFileError] = useState<string | null>(null);
  const upload = useUploadProductImage(scope);
  const remove = useProductAction(scope);
  const pending = upload.isPending || remove.isPending;

  const close = () => {
    if (!pending) onClose();
  };
  const choose = (chosen: File | undefined) => {
    upload.reset();
    setFile(chosen ?? null);
    setFileError(chosen ? validateImageFile(chosen) : null);
  };
  const submit = () => {
    if (!file || fileError) return;
    upload.mutate({ product, file }, { onSuccess: (saved) => onClose(saved) });
  };
  const removeImage = () =>
    remove.mutate({ kind: "removeImage", product }, { onSuccess: (saved) => onClose(saved) });

  return (
    <Dialog open onClose={close} aria-labelledby={titleId} fullWidth maxWidth="sm">
      <DialogTitle id={titleId}>Image for {product.name}</DialogTitle>
      <DialogContent>
        <FormErrorAlert error={upload.error ?? remove.error} />
        <Stack spacing={2}>
          {scope.kind === "shop" && product.approvalStatus === "approved" ? (
            <Alert severity="info" role="note">
              Changing the image of an approved product sends it back for review.
            </Alert>
          ) : null}
          <ProductImage
            imageUrl={product.imageUrl}
            alt={`Current image of ${product.name}`}
            variant="preview"
          />
          <Box>
            <Typography component="label" htmlFor={inputId} sx={{ display: "block", mb: 1 }}>
              New image (JPEG, PNG or WebP, up to 5 MB)
            </Typography>
            <input
              id={inputId}
              type="file"
              accept={acceptedImageTypes.join(",")}
              disabled={pending}
              aria-invalid={fileError ? true : undefined}
              aria-describedby={fileError ? `${inputId}-error` : undefined}
              onChange={(event) => choose(event.target.files?.[0])}
            />
            {fileError ? (
              <Typography id={`${inputId}-error`} color="error" variant="body2" sx={{ mt: 1 }}>
                {fileError}
              </Typography>
            ) : null}
          </Box>
        </Stack>
      </DialogContent>
      <DialogActions sx={{ px: 3, pb: 2 }}>
        {product.imageUrl ? (
          <Button color="error" onClick={removeImage} disabled={pending} sx={{ mr: "auto" }}>
            Remove image
          </Button>
        ) : null}
        <Button onClick={close} disabled={pending}>
          Cancel
        </Button>
        <Button
          variant="contained"
          onClick={submit}
          disabled={pending || !file || Boolean(fileError)}
          startIcon={upload.isPending ? <CircularProgress size={16} color="inherit" /> : undefined}
        >
          Upload image
        </Button>
      </DialogActions>
    </Dialog>
  );
}
