import React, { useState } from "react";
import { FlatList, StyleSheet, Text, View } from "react-native";

import { borderRadius, colors } from "../../design-system";
import { ProductImage } from "../samagri/ProductImage";

const MAX_DOTS = 8;

/** The images of a product, one per page, in a square. Indicators appear from two images on. Without an image the placeholder is shown. */
export function ProductGallery({ images, name, size }: { images: string[]; name: string; size: number }) {
  const [page, setPage] = useState(0);
  const frame = { width: size, height: size };

  if (images.length < 2) {
    return (
      <View testID="product-gallery" accessible accessibilityRole="image" accessibilityLabel={name} style={[styles.frame, frame]}>
        <ProductImage imageReference={images[0]} showLoading />
      </View>
    );
  }
  const current = Math.min(page, images.length - 1);
  return (
    <View testID="product-gallery" style={[styles.frame, frame]}>
      <FlatList
        testID="gallery-pages"
        horizontal
        pagingEnabled
        showsHorizontalScrollIndicator={false}
        data={images}
        keyExtractor={(image, index) => `${index}-${image}`}
        getItemLayout={(_, index) => ({ length: size, offset: size * index, index })}
        onScroll={(event) => setPage(Math.max(0, Math.round(event.nativeEvent.contentOffset.x / size)))}
        scrollEventThrottle={32}
        renderItem={({ item, index }) => (
          <View accessible accessibilityRole="image" accessibilityLabel={`${name}, image ${index + 1} of ${images.length}`} style={frame}>
            <ProductImage imageReference={item} showLoading />
          </View>
        )}
      />
      <View style={styles.indicator} pointerEvents="none">
        {images.length <= MAX_DOTS ? (
          images.map((image, index) => <View key={`${index}-${image}`} testID={index === current ? "gallery-dot-active" : "gallery-dot"} style={[styles.dot, index === current && styles.dotActive]} />)
        ) : (
          <Text style={styles.counter} maxFontSizeMultiplier={1.3}>{current + 1} / {images.length}</Text>
        )}
      </View>
    </View>
  );
}

const styles = StyleSheet.create({
  frame: { alignSelf: "center", overflow: "hidden", borderRadius: borderRadius.lg, backgroundColor: colors.warmCreamLight },
  indicator: { position: "absolute", bottom: 12, alignSelf: "center", flexDirection: "row", alignItems: "center", gap: 6, paddingHorizontal: 10, paddingVertical: 6, borderRadius: borderRadius.full, backgroundColor: colors.white },
  dot: { width: 7, height: 7, borderRadius: 4, backgroundColor: colors.borderHover },
  dotActive: { width: 18, backgroundColor: colors.primary },
  counter: { fontFamily: "Inter", fontSize: 12, fontWeight: "700", color: colors.text },
});
