import ImageOutlinedIcon from "@mui/icons-material/ImageOutlined";
import Avatar from "@mui/material/Avatar";
import Box from "@mui/material/Box";
import Skeleton from "@mui/material/Skeleton";
import Typography from "@mui/material/Typography";
import { useQuery } from "@tanstack/react-query";
import { useEffect, useMemo, useState } from "react";

import { fetchApiImage, productImageSource } from "./imageSource";

/** Object URL for a blob, revoked when the blob changes or the component unmounts. */
function useObjectUrl(blob: Blob | undefined): string | undefined {
  const url = useMemo(() => (blob ? URL.createObjectURL(blob) : undefined), [blob]);
  useEffect(
    () => () => {
      if (url) URL.revokeObjectURL(url);
    },
    [url],
  );
  return url;
}

/**
 * A product image from `AdminProduct.imageUrl`. API images are fetched with the user's token; the
 * URL carries a version, so a fetched image is reused until the product's image changes. A missing
 * image, a failed download or an image only the mobile app can show falls back to a placeholder.
 */
export function ProductImage({
  imageUrl,
  alt,
  variant,
}: {
  imageUrl: string | null | undefined;
  alt: string;
  variant: "thumbnail" | "preview";
}) {
  const source = productImageSource(imageUrl);
  const image = useQuery({
    queryKey: ["product-image", source.kind === "api" ? source.path : null],
    queryFn: ({ signal }) => fetchApiImage(source.kind === "api" ? source.path : "", signal),
    enabled: source.kind === "api",
    staleTime: Infinity,
    retry: false,
  });
  const objectUrl = useObjectUrl(image.data);
  const [externalFailed, setExternalFailed] = useState(false);

  const src =
    source.kind === "api"
      ? objectUrl
      : source.kind === "external" && !externalFailed
        ? source.url
        : undefined;
  const loading = source.kind === "api" && image.isPending;

  if (variant === "thumbnail") {
    return (
      <Avatar
        variant="rounded"
        src={src}
        alt={src ? alt : ""}
        slotProps={{ img: { onError: () => setExternalFailed(true) } }}
        sx={{ width: 40, height: 40, bgcolor: "action.hover", color: "text.secondary" }}
      >
        <ImageOutlinedIcon fontSize="small" aria-hidden />
      </Avatar>
    );
  }

  if (loading) return <Skeleton variant="rounded" height={200} aria-label="Loading image" />;
  if (!src) {
    return (
      <Typography color="text.secondary">
        {imageUrl ? "The image could not be shown." : "This product has no image."}
      </Typography>
    );
  }
  return (
    <Box
      component="img"
      src={src}
      alt={alt}
      onError={() => setExternalFailed(true)}
      sx={{ maxWidth: "100%", maxHeight: 240, objectFit: "contain", borderRadius: 2 }}
    />
  );
}
