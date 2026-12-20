import type { ImageSourcePropType } from "react-native";

/**
 * Photos that are shipped with the app. Sizes, names and folders: docs/ux/image-assets.md. While an entry is missing, the screens use the
 * bundled drawing (banner) or the image of a product of the category.
 *
 * Banner:     require("../../../assets/marketplace/banner/home-banner.jpg")
 * Categories: flowers: require("../../../assets/marketplace/categories/flowers.jpg")
 */
export const bannerPhoto: ImageSourcePropType | undefined = undefined;

/** By the category name of the backend in lower case. A category that the backend adds later works without an entry. */
const categoryPhotos: Record<string, ImageSourcePropType> = {};

export const categoryPhoto = (categoryName: string): ImageSourcePropType | undefined => categoryPhotos[categoryName.trim().toLowerCase()];
