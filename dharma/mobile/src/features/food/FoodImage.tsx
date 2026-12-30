import React, { useState } from "react";
import { Image, StyleSheet, View } from "react-native";

import { colors, LineIcon, type LineIconName } from "../../design-system";
import { resolveRemoteProductImageUri } from "../samagri/remoteProductImage";

/** The one form in which the food API gives the address of a processed picture. Everything else is not a picture for customers. */
const processedPicture = /^\/api\/v1\/food\/outlets\/[0-9a-f-]{36}\/menu\/items\/[0-9a-f-]{36}\/image\?v=[0-9a-z]+$/i;

export function foodImageUri(imageUrl: string | null | undefined, size: "small" | "large"): string | undefined {
  return imageUrl && processedPicture.test(imageUrl) ? resolveRemoteProductImageUri(`${imageUrl}&size=${size}`) : undefined;
}

type FoodImageProps = {
  imageUrl?: string | null;
  size: "small" | "large";
  /** When the dish was loaded. After a newer answer, a picture that failed is tried again. */
  loadedAt?: number;
  icon?: LineIconName;
};

/** The processed picture, or a neutral drawing: without a picture, and also if it is not available (404, 503) or there is no connection. Fills its parent. */
export function FoodImage({ imageUrl, size, loadedAt = 0, icon = "bowl" }: FoodImageProps) {
  const [failed, setFailed] = useState<{ uri: string; loadedAt: number } | null>(null);
  const uri = foodImageUri(imageUrl, size);
  if (uri && !(failed?.uri === uri && failed.loadedAt === loadedAt)) {
    return <Image key={`${uri} ${loadedAt}`} testID="food-photo" source={{ uri }} style={styles.image} resizeMode="cover" onError={() => setFailed({ uri, loadedAt })} accessible={false} />;
  }
  return (
    <View testID="food-placeholder" style={styles.placeholder}>
      <LineIcon name={icon} size={size === "large" ? 64 : 34} color={colors.primary} />
    </View>
  );
}

const styles = StyleSheet.create({
  image: { width: "100%", height: "100%" },
  placeholder: { flex: 1, width: "100%", alignItems: "center", justifyContent: "center", backgroundColor: colors.primaryLight },
});
