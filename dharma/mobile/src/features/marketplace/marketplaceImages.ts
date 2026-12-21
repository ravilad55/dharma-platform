import type { ImageSourcePropType } from "react-native";

/**
 * Photos that are shipped with the app. Sizes, names, folders and licences: docs/ux/image-assets.md. A category without an entry shows the
 * image of one of its products.
 */
export const bannerPhoto: ImageSourcePropType = require("../../../assets/marketplace/banner/home-banner.jpg");

/** By the category name of the backend in lower case. A category that the backend adds later works without an entry. */
const categoryPhotos: Record<string, ImageSourcePropType> = {
  kits: require("../../../assets/marketplace/categories/kits.jpg"),
  diyas: require("../../../assets/marketplace/categories/diyas.jpg"),
  flowers: require("../../../assets/marketplace/categories/flowers.jpg"),
  incense: require("../../../assets/marketplace/categories/incense.jpg"),
  more: require("../../../assets/marketplace/categories/more.jpg"),
};

export const categoryPhoto = (categoryName: string): ImageSourcePropType | undefined => categoryPhotos[categoryName.trim().toLowerCase()];
