import React, { createElement, useState } from "react";
import { ActivityIndicator, Image, type ImageSourcePropType, StyleSheet, View } from "react-native";

import { colors, LineIcon } from "../../design-system";
import { getLocalProductImage } from "./productImages";
import { resolveRemoteProductImageUri } from "./remoteProductImage";

type ProductImageProps = {
  imageReference?: string | null;
  /** A photo from the app itself. Comes before the image reference. */
  photo?: ImageSourcePropType;
  /** Show that an uploaded photo is on its way, for a large image. */
  showLoading?: boolean;
};

/**
 * A bundled photo, bundled artwork, the uploaded photo, or a neutral placeholder, also if the photo cannot be loaded. Fills its parent, which
 * sets the ratio; the image is cropped, never stretched.
 */
export function ProductImage({ imageReference, photo, showLoading = false }: ProductImageProps) {
  const [failedUri, setFailedUri] = useState<string>();
  const [loadedUri, setLoadedUri] = useState<string>();
  if (photo) return <Image testID="bundled-photo" source={photo} style={styles.image} resizeMode="cover" accessible={false} />;
  const local = getLocalProductImage(imageReference);
  if (local) return createElement(local, { width: "100%", height: "100%", preserveAspectRatio: "xMidYMid slice" });
  const uri = resolveRemoteProductImageUri(imageReference);
  if (uri && uri !== failedUri) {
    const image = <Image testID="product-photo" source={{ uri }} style={styles.image} resizeMode="cover" onLoad={() => setLoadedUri(uri)} onError={() => setFailedUri(uri)} accessible={false} />;
    if (!showLoading) return image;
    return (
      <View style={styles.image}>
        {image}
        {loadedUri === uri ? null : <ActivityIndicator testID="image-loading" color={colors.primary} style={styles.loading} />}
      </View>
    );
  }
  return (
    <View testID="image-placeholder" style={styles.placeholder}>
      <LineIcon name="diya" size={36} color={colors.primary} />
    </View>
  );
}

const styles = StyleSheet.create({
  image: { width: "100%", height: "100%" },
  loading: { position: "absolute", top: 0, right: 0, bottom: 0, left: 0 },
  placeholder: { flex: 1, width: "100%", alignItems: "center", justifyContent: "center", backgroundColor: colors.warmCreamLight },
});
