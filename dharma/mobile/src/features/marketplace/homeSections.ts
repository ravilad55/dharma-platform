import type { Product, ProductCategory } from "../../api/catalog";

/**
 * The catalogue has no marks for daily or festival products, so these sections pick real products by the words in their name, description
 * or category. A section without a match is not shown.
 */
const dailyWords = ["wick", "wicks", "batti", "camphor", "kapoor", "kapur", "incense", "agarbatti", "dhoop", "kumkum", "sindoor", "haldi", "turmeric", "chandan", "diya", "diyas", "ghee", "oil", "flower", "flowers", "daily"];
const festivalWords = ["festival", "festivals", "festive", "diwali", "deepavali", "navratri", "dussehra", "holi", "ganesh", "ganpati", "janmashtami", "rakhi", "raksha", "pongal", "onam", "shivratri", "ugadi"];

const hasWord = (text: string | undefined | null, words: string[]) => (text ?? "").toLowerCase().split(/[^\p{L}\p{N}]+/u).some((word) => words.includes(word));
const matches = (product: Product, words: string[]) => [product.name, product.shortDescription, product.category?.name].some((text) => hasWord(text, words));

export const selectDailyEssentials = (products: Product[], limit = 6) => products.filter((product) => matches(product, dailyWords)).slice(0, limit);
export const selectFestivalProducts = (products: Product[], limit = 10) => products.filter((product) => matches(product, festivalWords)).slice(0, limit);

/** The image of a category's first product that has one. Categories have no image of their own. */
export const categoryImage = (categoryId: string, products: Product[]) => products.find((product) => product.category?.id === categoryId && product.imageUrl)?.imageUrl;

export function findCategories(categories: ProductCategory[], text: string) {
  const search = text.trim().toLowerCase();
  return search ? categories.filter((category) => category.name.toLowerCase().includes(search)) : [];
}
