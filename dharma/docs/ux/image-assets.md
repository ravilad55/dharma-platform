# Image assets of the customer app

The app works without any of these files: it then shows the bundled drawings and the images of the catalogue. Photos can be added one at a time, without a change to the API or the database.

## Where an image comes from

| Place | First choice | Then | Last |
|---|---|---|---|
| Home banner | Bundled photo (`bannerPhoto`) | Bundled drawing of the diya set | – |
| Category | Bundled photo for the category name (`categoryPhotos`) | Image of the first product of the category that has one | Diya icon |
| Product (Home, list, cart, order review) | Bundled drawing for a seed reference (`catalog/….png`) | Photo uploaded in the admin or partner portal, served by our own API | Diya icon, also if loading fails |

Code: `mobile/src/features/marketplace/marketplaceImages.ts` (list of bundled photos) and `mobile/src/features/samagri/ProductImage.tsx`. No image comes from another website, unless the catalogue itself holds such an address.

## Files to supply

```text
mobile/assets/marketplace/
  banner/
    home-banner.jpg
  categories/
    kits.jpg
    diyas.jpg
    flowers.jpg
    incense.jpg
    more.jpg
```

| Image | Pixels | Ratio | Format | Size | Subject |
|---|---|---|---|---|---|
| Home banner | 1200 × 1200 | 1:1 | JPEG, sRGB | at most 250 KB | Lit diya or thali on a warm, plain background. Only the right 38 % of the banner shows the photo; the headline stands on burgundy beside it |
| Category | 600 × 600 | 1:1 | JPEG, sRGB | at most 80 KB each | One typical product group, filling about 80 % of the frame |
| Product | 1200 × 1200 | 1:1 | JPEG, PNG or WebP | at most 300 KB (the API refuses more than 5 MB) | The product alone on white or very light grey, about 85 % of the frame |

Rules for all:

- Keep the subject inside the middle 70 %. The app crops to the frame and never stretches. The banner frame is upright on phones (about 136 × 176 points, higher with large text) and rounded on the left, so left and right edges are cut.
- No text, price, logo, watermark or discount inside the picture. Text in a picture can neither be translated nor read aloud.
- File names in lower case, words joined with `-`.
- Only photos that we own or may use commercially. Keep the proof of the licence.

## Adding them

1. Put the files into the folders above.
2. Enter them in `marketplaceImages.ts`. `require` needs the fixed path of an existing file:

```ts
export const bannerPhoto: ImageSourcePropType | undefined = require("../../../assets/marketplace/banner/home-banner.jpg");

const categoryPhotos: Record<string, ImageSourcePropType> = {
  flowers: require("../../../assets/marketplace/categories/flowers.jpg"),
};
```

The key is the category name of the backend in lower case. If a category is renamed, its entry must be renamed too; until then the product image is shown.

Product photos are not bundled. They are uploaded in the admin or partner portal and replace the drawing, because the product then no longer has a `catalog/…` reference.
