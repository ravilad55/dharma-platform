# UI phase 2, product details: evidence

- `screenshots/`: web build of the app in Chrome, with API answers from the test script (shapes of the API contracts, products of the development seeder). No real backend and no phone was involved. `browser-checks.txt` lists the checks; its two console errors are the 404 and 409 answers that the script gives on purpose.
- Files with `invented-product` show products and a test photo made up for the check. `13-out-of-stock…` uses `isAvailable: false`, which the API can express but does not send today: it answers 404 instead (`08-not-available`).
- There is no screenshot of several images, because the API has one image per product. `tests/features/product-gallery.test.tsx` covers the gallery with several.
- `regression-browser-checks.txt`: the 42 checks of phase 1.1, run again on this version.
- `jest.txt`, `eslint.txt`, `typecheck.txt`, `android-export.txt`: complete output.
- In the browser the drawings lack their brown background, because several open screens use the same SVG gradient name.
- `15-large-text…` simulates a system font size of 130 %.
