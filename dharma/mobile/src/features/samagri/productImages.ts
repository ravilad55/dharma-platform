import type { ImageSourcePropType } from "react-native";

/** Photos for the products of the seeded catalogue, by their image reference. A photo uploaded in a portal has another reference and replaces them. */
const localProductImages: Record<string, ImageSourcePropType> = {
  "catalog/brass-diya-set.png": require("../../../assets/pooja-samagri/brass-diya-set.jpg"),
  "catalog/griha-pravesh-kit.png": require("../../../assets/pooja-samagri/griha-pravesh-kit.jpg"),
  "catalog/marigold-flowers.png": require("../../../assets/pooja-samagri/marigold-flowers.jpg"),
  "catalog/sandalwood-incense.png": require("../../../assets/pooja-samagri/sandalwood-incense.jpg"),
  "catalog/satyanarayan-kit.png": require("../../../assets/pooja-samagri/satyanarayan-kit.jpg"),
};

export function getLocalProductImage(imageReference?: string | null) {
  if (!imageReference) return undefined;
  return localProductImages[imageReference];
}
