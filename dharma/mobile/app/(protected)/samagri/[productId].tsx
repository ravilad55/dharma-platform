import React, { useEffect, useState } from "react";
import { Pressable, ScrollView, StyleSheet, Text, useWindowDimensions, View } from "react-native";
import { Redirect, router, useLocalSearchParams } from "expo-router";
import { SafeAreaView, useSafeAreaInsets } from "react-native-safe-area-context";
import { useQueryClient } from "@tanstack/react-query";

import type { CartItem } from "../../../src/api/cart";
import type { ProductDetails } from "../../../src/api/catalog";
import { useAuthStore } from "../../../src/auth/store";
import { borderRadius, colors, DharmaButton, EmptyState, ErrorState, LineIcon, Skeleton, spacing } from "../../../src/design-system";
import { useCartQuantities } from "../../../src/features/cart/useCartQuantities";
import { ProductCarousel } from "../../../src/features/marketplace/ProductCarousel";
import { ProductGallery } from "../../../src/features/marketplace/ProductGallery";
import { QuantityStepper } from "../../../src/features/marketplace/QuantityStepper";
import { SectionHeader } from "../../../src/features/marketplace/SectionHeader";
import { ShopHeader } from "../../../src/features/marketplace/ShopHeader";
import { productListRoute } from "../../../src/features/marketplace/useCatalogue";
import { useCategoryProducts, useProduct } from "../../../src/features/marketplace/useProduct";
import { PendingOrderNotice } from "../../../src/features/orders/PendingOrderNotice";
import { formatPrice } from "../../../src/utils/money";

const MAX_IMAGE_SIZE = 480;

const goBack = () => (router.canGoBack() ? router.back() : router.replace("/(protected)/home"));

/** The image leaves room for the name and the price, also on a wide or a low screen. */
function useImageSize() {
  const { width, height } = useWindowDimensions();
  return Math.round(Math.min(width - spacing.md * 2, MAX_IMAGE_SIZE, Math.max(240, height * 0.45)));
}

export default function ProductDetailsScreen() {
  const params = useLocalSearchParams<{ productId?: string | string[] }>();
  const productId = (Array.isArray(params.productId) ? params.productId[0] : params.productId) ?? "";
  const status = useAuthStore((state) => state.status);
  const bootstrap = useAuthStore((state) => state.bootstrap);

  // Opened directly, without the start page that normally restores the session. Cart requests must wait for it.
  useEffect(() => {
    if (status === "bootstrapping") void bootstrap();
  }, [status, bootstrap]);

  if (status === "unauthenticated") return <Redirect href="/(public)/login" />;
  if (status === "bootstrapping") {
    return (
      <SafeAreaView style={styles.safeArea} edges={["top", "left", "right"]}>
        <LoadingProduct />
      </SafeAreaView>
    );
  }
  // Another product starts with its own quantity and messages.
  return <ProductView key={productId} productId={productId} />;
}

function ProductView({ productId }: { productId: string }) {
  const { query, missing, product } = useProduct(productId);
  const cart = useCartQuantities();

  return (
    <SafeAreaView style={styles.safeArea} edges={["top", "left", "right"]}>
      <View style={styles.header}>
        <ShopHeader title="Product Details" itemCount={cart.cart.data?.itemCount ?? 0} onBack={goBack} />
      </View>
      {product ? (
        <Details product={product} cart={cart} />
      ) : missing ? (
        <EmptyState testID="product-missing" title="This product is not available" message="It may be sold out or no longer part of our shop." icon={<LineIcon name="diya" color={colors.primary} />} actionLabel="View All Products" onAction={() => router.replace(productListRoute())} style={styles.fill} />
      ) : query.isError ? (
        <ErrorState testID="product-error" title="The product could not be loaded" message="Please check your connection." onRetry={() => void query.refetch()} style={styles.fill} />
      ) : (
        <LoadingProduct />
      )}
    </SafeAreaView>
  );
}

/** What the customer should know after the server has added the product. */
function addedText(line: CartItem | undefined, product: ProductDetails, quantity: number): string {
  const added = `Added ${quantity} to your cart.`;
  if (line?.priceChanged) return `${added} The price has changed since you first added this product. Please check it in your cart.`;
  if (line && line.currentUnitPrice !== product.price) return `${added} The price is now ${formatPrice(line.currentUnitPrice, product.currency)}.`;
  return added;
}

function Details({ product, cart }: { product: ProductDetails; cart: ReturnType<typeof useCartQuantities> }) {
  const queryClient = useQueryClient();
  const insets = useSafeAreaInsets();
  const imageSize = useImageSize();
  const [quantity, setQuantity] = useState(1);
  const [added, setAdded] = useState<string | null>(null);
  const related = useCategoryProducts(product.category?.id, product.id);

  const hasPrice = typeof product.price === "number" && Number.isFinite(product.price) && Boolean(product.currency);
  const canBuy = product.isAvailable && hasPrice;
  const description = product.description?.trim();
  const inCart = cart.quantityOf(product.id);
  const adding = cart.addingProductId === product.id;

  const add = () => {
    setAdded(null);
    const askAgain = () => void queryClient.invalidateQueries({ queryKey: ["product", product.id] });
    cart.addToCart(product.id, quantity, {
      onSuccess: (updated) => {
        const line = updated.items.find((item) => item.productId === product.id);
        setAdded(addedText(line, product, quantity));
        setQuantity(1);
        // The catalogue has another price than this screen.
        if (line && line.currentUnitPrice !== product.price) askAgain();
      },
      // The product may be gone.
      onError: askAgain,
    });
  };
  const changeQuantity = (next: number) => {
    setAdded(null);
    setQuantity(next);
  };

  return (
    <>
      <ScrollView testID="product-scroll" style={styles.fill} contentContainerStyle={styles.content} showsVerticalScrollIndicator={false}>
        <View style={styles.notice}>
          <PendingOrderNotice />
        </View>
        <ProductGallery images={product.imageUrl ? [product.imageUrl] : []} name={product.name} size={imageSize} />
        <View style={styles.summary}>
          {product.category?.name ? <Text style={styles.category}>{product.category.name}</Text> : null}
          <Text style={styles.name} accessibilityRole="header">{product.name}</Text>
          {hasPrice ? (
            <Text testID="product-price" style={styles.price}>{formatPrice(product.price, product.currency)}</Text>
          ) : (
            <Text style={styles.noPrice}>The price is not available at the moment.</Text>
          )}
          {product.isAvailable ? null : <Text testID="product-unavailable" style={styles.unavailable}>Out of Stock</Text>}
        </View>

        {canBuy ? (
          <View style={styles.quantityRow}>
            <View style={styles.quantityText}>
              <Text style={styles.quantityLabel}>Quantity</Text>
              {inCart > 0 ? <Text style={styles.inCart}>{inCart} in your cart</Text> : null}
            </View>
            <QuantityStepper quantity={quantity} disabled={cart.disabled} onChange={changeQuantity} />
          </View>
        ) : null}

        {description ? (
          <View style={styles.section} testID="product-description">
            <Text style={styles.sectionTitle} accessibilityRole="header">Description</Text>
            <Text style={styles.description}>{description}</Text>
          </View>
        ) : null}

        {product.category?.name || product.shopName ? (
          <View style={styles.section}>
            <Text style={styles.sectionTitle} accessibilityRole="header">Product Information</Text>
            {product.category?.name ? <Fact label="Category" value={product.category.name} /> : null}
            {product.shopName ? <Fact label="Sold by" value={product.shopName} /> : null}
          </View>
        ) : null}

        {related.length > 0 ? (
          <View style={styles.related} testID="related-products">
            <SectionHeader title={`More from ${product.category.name}`} onViewAll={() => router.push(productListRoute({ categoryId: product.category.id }))} />
            <ProductCarousel products={related} actions={cart} />
          </View>
        ) : null}
      </ScrollView>

      <View style={[styles.bar, { paddingBottom: Math.max(insets.bottom, 12) }]} testID="purchase-bar">
        {cart.errorMessage ? (
          <View style={[styles.message, styles.failure]} testID="add-error">
            <Text style={styles.failureText} accessibilityRole="alert" accessibilityLiveRegion="polite">{cart.errorMessage}</Text>
          </View>
        ) : added ? (
          <View style={[styles.message, styles.success]} testID="add-success">
            <Text style={styles.successText} accessibilityRole="alert" accessibilityLiveRegion="polite">{added}</Text>
            <Pressable accessibilityRole="button" accessibilityLabel="View cart" onPress={() => router.push("/(protected)/cart")} style={styles.viewCart}>
              <Text style={styles.viewCartText}>View Cart</Text>
            </Pressable>
          </View>
        ) : null}
        <View style={styles.barRow}>
          {canBuy ? (
            <View style={styles.barPrice}>
              <Text style={styles.barCaption}>{quantity === 1 ? "Price" : `Price for ${quantity}`}</Text>
              {/* Only a preview. The cart shows what the server calculates. */}
              <Text testID="bar-price" style={styles.barAmount}>{formatPrice((Math.round(product.price * 100) * quantity) / 100, product.currency)}</Text>
            </View>
          ) : null}
          <View style={styles.barButton}>
            <DharmaButton
              testID="add-to-cart"
              title={product.isAvailable ? "Add to Cart" : "Out of Stock"}
              accessibilityLabel={product.isAvailable ? `Add ${quantity} ${product.name} to cart` : "Out of Stock"}
              loading={adding}
              disabled={!adding && (cart.disabled || !canBuy)}
              onPress={add}
            />
          </View>
        </View>
      </View>
    </>
  );
}

function Fact({ label, value }: { label: string; value: string }) {
  return (
    <View style={styles.fact} accessible accessibilityLabel={`${label}: ${value}`}>
      <Text style={styles.factLabel}>{label}</Text>
      <Text style={styles.factValue}>{value}</Text>
    </View>
  );
}

function LoadingProduct() {
  const size = useImageSize();
  return (
    <View testID="product-loading" style={styles.loading}>
      <Skeleton width={size} height={size} radius={borderRadius.lg} style={styles.loadingImage} accessibilityLabel="Loading product" />
      <Skeleton width="30%" height={14} />
      <Skeleton width="75%" height={26} />
      <Skeleton width="35%" height={30} />
      <Skeleton width="100%" height={48} />
    </View>
  );
}

const styles = StyleSheet.create({
  safeArea: { flex: 1, backgroundColor: colors.white },
  fill: { flex: 1 },
  header: { paddingHorizontal: spacing.md },
  notice: { paddingHorizontal: spacing.md },
  content: { paddingBottom: spacing.lg },
  summary: { paddingHorizontal: spacing.md, paddingTop: spacing.lg },
  category: { fontFamily: "Inter", fontSize: 13, fontWeight: "600", color: colors.textMuted },
  name: { fontFamily: "Inter", fontSize: 24, lineHeight: 31, fontWeight: "800", color: colors.text, marginTop: spacing.xs },
  price: { fontFamily: "Inter", fontSize: 28, fontWeight: "800", color: colors.primary, marginTop: spacing.sm },
  noPrice: { fontFamily: "Inter", fontSize: 15, color: colors.textMuted, marginTop: spacing.sm },
  unavailable: { alignSelf: "flex-start", overflow: "hidden", fontFamily: "Inter", fontSize: 14, fontWeight: "700", color: colors.errorText, backgroundColor: colors.errorLight, borderRadius: borderRadius.full, paddingHorizontal: 12, paddingVertical: 6, marginTop: 12 },
  quantityRow: { flexDirection: "row", flexWrap: "wrap", alignItems: "center", justifyContent: "space-between", gap: spacing.sm, marginHorizontal: spacing.md, marginTop: spacing.lg, paddingVertical: spacing.md, borderTopWidth: 1, borderBottomWidth: 1, borderColor: colors.border },
  quantityText: { flexShrink: 1 },
  quantityLabel: { fontFamily: "Inter", fontSize: 16, fontWeight: "700", color: colors.text },
  inCart: { fontFamily: "Inter", fontSize: 13, fontWeight: "600", color: colors.greenText, marginTop: 2 },
  section: { paddingHorizontal: spacing.md, marginTop: spacing.lg },
  sectionTitle: { fontFamily: "Inter", fontSize: 18, fontWeight: "700", color: colors.text, marginBottom: spacing.sm },
  description: { fontFamily: "Inter", fontSize: 15, lineHeight: 23, color: colors.text },
  fact: { flexDirection: "row", gap: spacing.md, paddingVertical: 6 },
  factLabel: { width: 96, fontFamily: "Inter", fontSize: 14, color: colors.textMuted },
  factValue: { flex: 1, fontFamily: "Inter", fontSize: 14, fontWeight: "600", color: colors.text },
  related: { marginTop: spacing.lg },
  bar: { gap: 12, paddingHorizontal: spacing.md, paddingTop: 12, borderTopWidth: 1, borderTopColor: colors.border, backgroundColor: colors.white },
  barRow: { flexDirection: "row", alignItems: "center", gap: spacing.md },
  barPrice: { flexShrink: 1, minWidth: 84 },
  barCaption: { fontFamily: "Inter", fontSize: 12, color: colors.textMuted },
  barAmount: { fontFamily: "Inter", fontSize: 20, fontWeight: "800", color: colors.text },
  barButton: { flex: 1, minWidth: 150 },
  message: { borderRadius: borderRadius.md, paddingHorizontal: 12, paddingVertical: spacing.xs, minHeight: 48, flexDirection: "row", alignItems: "center", gap: spacing.sm },
  success: { backgroundColor: colors.greenLight },
  successText: { flex: 1, fontFamily: "Inter", fontSize: 14, lineHeight: 20, fontWeight: "600", color: colors.greenText },
  failure: { backgroundColor: colors.errorLight },
  failureText: { flex: 1, fontFamily: "Inter", fontSize: 14, lineHeight: 20, fontWeight: "600", color: colors.errorText },
  viewCart: { minHeight: 44, minWidth: 44, justifyContent: "center" },
  viewCartText: { fontFamily: "Inter", fontSize: 14, fontWeight: "700", color: colors.primary },
  loading: { paddingHorizontal: spacing.md, gap: 14 },
  loadingImage: { alignSelf: "center", marginBottom: spacing.sm },
});
