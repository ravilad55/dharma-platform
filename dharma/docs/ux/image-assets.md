# Image assets of the customer app

The banner, the categories and the products of the seeded catalogue show real photographs that are bundled with the app. Drawings and AI-generated pictures are not used for them. A photo can be replaced under the same file name, without a change to the API or the database.

## Where an image comes from

| Place | First choice | Then | Last |
|---|---|---|---|
| Home banner | Bundled photo (`bannerPhoto`) | – | – |
| Category | Bundled photo for the category name (`categoryPhotos`) | Image of the first product of the category that has one | Diya icon |
| Product (Home, list, cart, order review) | Bundled photo for a seed reference (`catalog/….png`, `productImages.ts`) | Photo uploaded in the admin or partner portal, served by our own API | Diya icon, also if loading fails |

Code: `mobile/src/features/marketplace/marketplaceImages.ts` and `mobile/src/features/samagri/productImages.ts` (lists of bundled photos) and `mobile/src/features/samagri/ProductImage.tsx`. No image comes from another website, unless the catalogue itself holds such an address.

## Files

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
mobile/assets/pooja-samagri/
  brass-diya-set.jpg
  griha-pravesh-kit.jpg
  marigold-flowers.jpg
  sandalwood-incense.jpg
  satyanarayan-kit.jpg
```

| Image | Pixels | Ratio | Format | Size | Subject |
|---|---|---|---|---|---|
| Home banner | about 1200 × 1050 | 8:7 | JPEG, sRGB | at most 300 KB | Lit diya, thali or home mandir in warm light. The photo fills the right 58 % of the banner and fades into burgundy on its left third, where the text ends. Also shown on the first onboarding page |
| Category | 600 × 600 | 1:1 | JPEG, sRGB | at most 80 KB each | One typical product group, filling about 80 % of the frame |
| Product | 1200 × 1200 | 1:1 | JPEG, PNG or WebP | at most 300 KB (the API refuses more than 5 MB) | The product alone on white or very light grey, about 85 % of the frame |

Rules for all:

- Keep the subject inside the middle 70 %. The app crops to the frame and never stretches. The banner photo is about 220 × 193 points on a phone and becomes higher with large text, so the left third should hold nothing important.
- No text, price, logo, watermark or discount inside the picture. Text in a picture can neither be translated nor read aloud.
- File names in lower case, words joined with `-`.
- Only photos that we own or may use commercially. Keep the proof of the licence.

## Adding them

1. Put the files into the folders above.
2. Enter them in `marketplaceImages.ts`. `require` needs the fixed path of an existing file:

```ts
export const bannerPhoto: ImageSourcePropType = require("../../../assets/marketplace/banner/home-banner.jpg");

const categoryPhotos: Record<string, ImageSourcePropType> = {
  flowers: require("../../../assets/marketplace/categories/flowers.jpg"),
};
```

The key is the category name of the backend in lower case. If a category is renamed, its entry must be renamed too; until then the product image is shown.

The product photos are typical pictures, not pictures of the goods that a shop sends. The kit photos in particular do not show the contents of a kit. Before the release, each shop should upload photos of its own products in the admin or partner portal. An uploaded photo replaces the bundled one, because the product then no longer has a `catalog/…` reference.

## Sources and licences

All photos are published under CC0 1.0 (https://creativecommons.org/publicdomain/zero/1.0/): commercial use is allowed and no attribution is required. Retrieved on 2026-12-21, cropped, resized, and stripped of camera and location data.

| File | Photographer or account | Source |
|---|---|---|
| `banner/home-banner.jpg` | Framedtwinkles | https://commons.wikimedia.org/wiki/File:Lighting_incense!.jpg |
| `categories/kits.jpg` | romankhadka | https://wordpress.org/photos/photo/2136a0b3d1/ |
| `categories/diyas.jpg` | Hemant Kumar Chhapoliya | https://wordpress.org/photos/photo/65465bf4ba/ |
| `categories/flowers.jpg` | not recorded | https://stocksnap.io/photo/yellow-flowers-CPMOIDD6HK |
| `categories/incense.jpg`, `pooja-samagri/sandalwood-incense.jpg` | not recorded | https://www.rawpixel.com/image/5917370/image-public-domain-smoke-free |
| `categories/more.jpg` | mbigul | https://wordpress.org/photos/photo/9806b05cee/ |
| `pooja-samagri/griha-pravesh-kit.jpg` | manjil2008 | https://wordpress.org/photos/photo/3369b01fc4/ |
| `pooja-samagri/satyanarayan-kit.jpg` | suketdedhia | https://commons.wikimedia.org/wiki/File:Hindu_pooja_thali.jpg |
| `pooja-samagri/brass-diya-set.jpg` | mbigul | https://wordpress.org/photos/photo/9116a60f63/ |
| `pooja-samagri/marigold-flowers.jpg` | Hemant Kumar Chhapoliya | https://wordpress.org/photos/photo/6566ac09ea/ |

`sandalwood-incense.jpg` has 683 × 683 pixels, less than the size above: the source offers no larger file without an account.

## Logo

`mobile/assets/brand/`, as SVG, and as PNG where a store or a document needs one. The app itself draws the same shapes in `DharmaLogo.tsx`.

| File | Use |
|---|---|
| `logo.svg`, `logo.png` | Symbol and name on white |
| `logo-light.svg`, `logo-light.png` | Symbol and name on burgundy |
| `symbol.svg`, `symbol-light.svg` | Symbol alone, for example at a small size |
| `app-icon.svg`, `app-icon.png` | App icon on white, 1024 × 1024 |
| `app-icon-burgundy.svg`, `app-icon-burgundy.png` | App icon on burgundy, 1024 × 1024 |
| `android-foreground.svg`, `android-foreground.png` | Foreground of an adaptive Android icon, transparent, inside the safe area |

The app configuration does not use the icons yet. The symbol was redrawn from the logo that the product owner supplied on 2026-12-21. The letters are outlines of Cinzel Bold (SIL Open Font License 1.1), so the font is not shipped.
