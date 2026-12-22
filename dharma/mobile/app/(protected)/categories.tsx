import React from "react";
import { ScrollView, StyleSheet, useWindowDimensions, View } from "react-native";
import { router } from "expo-router";
import { SafeAreaView } from "react-native-safe-area-context";

import { borderRadius, colors, DharmaButton, EmptyState, ErrorState, Skeleton, spacing } from "../../src/design-system";
import { CategoryCard } from "../../src/features/marketplace/CategoryCard";
import { categoryImage } from "../../src/features/marketplace/homeSections";
import { MarketplaceTabBar } from "../../src/features/marketplace/MarketplaceTabBar";
import { TabHeader } from "../../src/features/marketplace/TabHeader";
import { productListRoute, useCatalogue } from "../../src/features/marketplace/useCatalogue";

const GAP = 12;

export default function CategoriesScreen() {
  const { width } = useWindowDimensions();
  const { categories, products } = useCatalogue();
  const columns = Math.max(2, Math.floor((width - spacing.md * 2 + GAP) / (200 + GAP)));
  const cellWidth = Math.floor((width - spacing.md * 2 - GAP * (columns - 1)) / columns);

  return (
    <SafeAreaView style={styles.safeArea} edges={["top", "left", "right"]}>
      <TabHeader title="Categories" subtitle="Pooja samagri for every ritual" />
      <ScrollView style={styles.fill} contentContainerStyle={styles.content} showsVerticalScrollIndicator={false}>
        {categories.isPending ? (
          <View style={styles.grid} testID="categories-loading">
            {[0, 1, 2, 3, 4, 5].map((index) => <Skeleton key={index} width={cellWidth} height={Math.round(cellWidth * 0.8) + 44} radius={borderRadius.lg} />)}
          </View>
        ) : !categories.data ? (
          <ErrorState testID="categories-error" title="Categories could not be loaded" message="Please check your connection." onRetry={() => void categories.refetch()} />
        ) : categories.data.length === 0 ? (
          <EmptyState testID="categories-empty" title="No categories yet" message="Please come back later." />
        ) : (
          <>
            <View style={styles.grid}>
              {categories.data.map((category) => (
                <CategoryCard large key={category.id} category={category} imageReference={categoryImage(category.id, products.data?.items ?? [])} onPress={() => router.push(productListRoute({ categoryId: category.id }))} style={{ width: cellWidth }} />
              ))}
            </View>
            <View style={styles.all}>
              <DharmaButton title="View All Products" variant="outline" size="medium" onPress={() => router.push(productListRoute())} />
            </View>
          </>
        )}
      </ScrollView>
      <MarketplaceTabBar activeTab="categories" />
    </SafeAreaView>
  );
}

const styles = StyleSheet.create({
  safeArea: { flex: 1, backgroundColor: colors.white },
  fill: { flex: 1 },
  content: { flexGrow: 1, paddingTop: spacing.sm, paddingBottom: spacing.lg },
  grid: { flexDirection: "row", flexWrap: "wrap", columnGap: GAP, rowGap: spacing.md, paddingHorizontal: spacing.md },
  all: { marginHorizontal: spacing.md, marginTop: spacing.lg },
});
