# Step 3C: pictures of dishes, privacy and processing

27 December 2026. Branch `feature/admin-panel-project`, nothing committed. Status: **finished, awaits your review.** Steps 3D and 3E have not been started.

## 1. Summary

- **Only processed pictures are stored.** Every upload is decoded and encoded again into two new WebP files. Place, camera data and all other hidden parts are gone, and the original is not kept.
- **Customers get a picture only through the API**, and only of dishes that the public menu shows at that moment.
- **Production still has no picture storage.** Uploads answer 503 there, and customers get no picture address.
- **One new library: SkiaSharp 4.159.0.** No migration, no change in the app or in Pooja Samagri.
- **Tests:** 2,691 backend and 832 portal tests passed, 0 failed, 1 skipped as before. 10 browser checks passed.

## 2. How it works

```mermaid
flowchart LR
    U[Upload, in memory only] --> C[Type from the content, at most 5 MB]
    C --> D[Width and height, not moving]
    D --> P[Decode, turn upright, onto white]
    P --> S[Small and large WebP]
    S --> K[Exact form checked]
    K --> F[(Private storage)]
    F --> V[Dish on the public menu?]
    V --> R[Exact form checked again, then sent]
```

| Your point | Result |
|---|---|
| 1, 2. Check content, type, dimensions, size; refuse bad files | Yes, section 3 |
| 3, 4. Encode again, remove metadata | Yes, section 4 |
| 5. Two sizes | Small and large, section 3 |
| 6. No originals | Kept neither in the storage nor in a temporary file of the server |
| 7. Replacement and copy independent | Each picture has files of its own. Removing one leaves the copy |
| 8. A failure leaves no unsafe reference | The dish is changed only after both processed files are stored. On failure both are deleted and the old picture stays |
| 9. Customers only see public dishes | Same rules and same code as the public menu |
| 10. Missing, unsafe or unavailable | 404, the menu stays usable. Every file is checked again before it is sent |
| 11. Library checked before use | Section 5 |

**Files are named so that old uploads cannot slip through.** Processed pictures have a new form of key. The old form can no longer be read, shown or copied, only deleted.

## 3. Formats, sizes and limits

| Topic | Value |
|---|---|
| Accepted | JPEG, PNG, WebP; at most 5 MB; at least 200 × 200 and at most 40 million pixels; not moving |
| Small | WebP, at most 320 wide and 480 high |
| Large | WebP, at most 960 wide and 1440 high |
| Typical result | A detailed 1600 × 1200 picture: 40 KB small, 160 KB large |
| Refused | 400 `image_required`, `image_unreadable`, `image_dimensions`, `image_animated`; 413 `image_too_large`; 415 `image_type_unsupported` |
| Time | 0.1 to 0.3 seconds on the test computer, also for the largest size |
| Memory | About 160 MB for the largest picture. At most two are processed at once |

Customer API: `GET /api/v1/food/outlets/{outletId}/menu/items/{itemId}/image?size=small|large`. Dishes in the menu now have `imageUrl`.

## 4. Metadata: before and after

Inspected with **Pillow**, a different program from the one that processes the pictures. All files are invented.

| Upload | Before | After, both sizes |
|---|---|---|
| Phone photo, JPEG | GPS, camera, IPTC, XMP, comment, attached script; marker text 5 times | None, marker 0 times, turned upright |
| JPEG made with Pillow | GPS, camera, comment, colour profile; marker 2 times | None, marker 0 times |
| PNG, two files | GPS, text, XMP, colour profile, attached data; marker 4 and 3 times | None, marker 0 times |
| WebP, two files | GPS, XMP; marker 2 times and once | None, marker 0 times |

16 uploads were accepted and gave 32 files: **no file has anything hidden left.** They also covered CMYK, grey, 16-bit, palette, transparent and progressive pictures. Six bad files were refused. The same run on Linux gave exactly the same 32 files.

**What stays:** everything that can be **seen**. A street sign, a face or a phone number in the photo is still public. The portal now says so.

## 5. Library

| Topic | SkiaSharp 4.159.0, published 2 December 2026 |
|---|---|
| Licence | MIT. No cost, also commercially; the licence text must be kept with copies |
| Maintenance | Microsoft with Uno Platform. New versions about every two to four weeks. Package signed by Microsoft |
| Known weakness | **CVE-2026-58641** (high, 7.8), fixed in 4.151.2. The version used is newer |
| Older ones | CVE-2023-4863 in WebP, fixed in 2.88.6 |
| Included parts | libpng 1.6.59 and zlib 1.4, renewed in this version |
| Remaining risk | It decodes foreign files in native code. An unknown error there could stop or endanger the server process |
| What limits that | Only owners and assigned managers can upload; three formats; size checked before decoding; nothing is decoded without a storage, so nothing in Production today |

- **`dotnet list package --vulnerable` does not know CVE-2026-58641.** Somebody must read the release notes and Microsoft's advisories monthly.
- **Not chosen:** ImageSharp, because commercial use may need a paid licence. Magick.NET (Apache 2.0), because it reads far more formats than needed and has a long list of advisories.

Sources: [Microsoft advisory](https://msrc.microsoft.com/csaf/advisories/2026/msrc_cve-2026-58641.json), [releases](https://github.com/dotnet/SkiaSharp/releases), [NuGet package](https://www.nuget.org/packages/SkiaSharp/4.159.0), [release article on Uno Platform's role](https://infoq.com/news/2026/08/skia-sharp-4-release).

## 6. Pictures that already exist

| Place | Finding |
|---|---|
| Local folder `backend/storage/food-images` | Does not exist. **No unprocessed picture of a dish on this computer** |
| Development and Production databases | Not looked at. By the records the food tables are on neither, so no dish can have a picture there |

Processing old files is therefore not needed, and I built no command for it. **If an old original turns up anyway:** customers and partners cannot see it, a menu copy leaves it out, and it is deleted when the partner uploads a new
picture or removes the old one. Before the first release: check that the storage has no folder `food-items`, and delete it if it does.

## 7. Points to know for your review

1. **Smallest picture 200 × 200 pixels** is my choice, because your order named no value.
2. **Transparent areas become white.** Hidden content under them is removed that way.
3. **After a replacement**, customers may see no picture for up to 30 seconds. A removed picture can stay on a phone for up to 5 minutes, as in the design.
4. **Files can be left over** after a crash or when a dish is deleted. They are processed and nobody can fetch them, but they use space. No cleaning job exists.
5. **`Dharma.Api` has a new setting for Development** (`FoodImageStorage`), so that both programs use the same local folder.

## 8. Tests

| Suite | Passed | Failed | Skipped |
|---|---|---|---|
| Unit | 1,227 | 0 | 0 |
| Architecture | 60 | 0 | 0 |
| Admin API, including food for customers and partners | 1,114 | 0 | 1 |
| Integration (customer API, Pooja Samagri) | 214 | 0 | 0 |
| Migration safety | 76 | 0 | 0 |
| **Backend** | **2,691** | **0** | **1** |
| **Portal** | **832** | **0** | **0** |

The backend build has no warnings and no errors. The skipped test needs a copy of the development database and was skipped before too.

**Upload and copy:** all eight camera orientations; damaged, cut, moving, too large and too small files; 450 randomly damaged files; storage full after the first of two files; database failure; two copies at once; a picture replaced during a copy.

**Access by customers:** refused for draft menu, suspended business, deactivated outlet, expired licence, inactive dish, inactive or deleted parts, and a dish asked for through another outlet. All refusals look the same. Tested with a real
upload on real MySQL too. Files planted in the storage from outside are not sent. The storage has no address of its own.

**Real browser** (real Admin API, data in memory instead of MySQL): upload, messages for bad files, upright picture, replacement, administrator, phone. Pictures: `evidence/screens/`.

**Do the tests notice mistakes?** Twelve mistakes in separate copies, all noticed:

| Copy | Mistakes built in | Failed tests |
|---|---|---|
| A | Visibility rules skipped; orientation ignored; old files not deleted | 13 of 77 |
| B | File not checked before sending; cut JPEG accepted; address given without a storage; first file left after a failure | 5 of 77 |
| C | No limit for pixels; moving pictures accepted; transparent areas not white; old uploads treated as processed | 7 of 77 |
| D | Colour profile written into the result (together with those of C) | 23 of 77 |

**Found and corrected while testing:** a progressive JPEG that was cut in half was accepted and gave a blurred picture. It is refused now.

**Not tested:** real photos from real phones, a running server over a real network, a proxy, and the app.

## 9. Production storage: still needed

1. Your decision on the provider and its cost, together with the hosting.
2. A private storage without public addresses, encrypted, in the chosen region.
3. Access without a stored password, for these two programs only: the admin program writes, reads and deletes; the customer program only reads.
4. A new implementation of the existing interface, with tests. Menus and APIs stay as they are.
5. Backup, deletion rules and a job for leftover files.
6. Enough memory for the admin program: about 400 MB at the peak in my test.

Until then `Local` is refused at start in Production; a test checks this.

## 10. Requirements for the launch, from your acceptance of 3B

Recorded as L1 to L4 in `docs/architecture/31-food-catalogue.md`, section 7: trusted proxies, limit per client address, logs without PIN codes and query strings, own check of the PIN code by Phase 4. **None is done yet.**

## 11. Found outside this step, not changed

- **Pictures of Pooja Samagri products are still stored as uploaded**, with GPS if the phone wrote it. The only product picture on this computer has no metadata. The new processing could be used there too, if you want it.
- **`MySqlConnector` 2.3.5 has a known weakness of medium severity** (GHSA-473q-m89c-ghf8): in one TLS setting an attacker in the network could read the database password. Fixed in 2.6.1. Worth deciding before Production.

## 12. Files

**New:** `Restaurant/Application/FoodPictures.cs`, `Dharma.Infrastructure/Media/FoodImageProcessor.cs`; tests `FoodImageProcessorTests.cs`, `Shared/FoodPhotos.cs`.

**Changed:** `FoodMenuContracts.cs`, `FoodMenuService.cs`, `FoodCatalogue.cs`, `FoodCatalogueContracts.cs`; `FoodImageStorage.cs`, `DependencyInjection.cs`, `Dharma.Infrastructure.csproj`; `FoodEndpoint.cs`, `FoodMenuMessages.cs`,
`AdminFoodMenuController.cs`, `PartnerFoodMenuController.cs`; `FoodOutletsController.cs` and `appsettings.Development.json` of `Dharma.Api`; portal `errors.ts`, `menu/dialogs.tsx`, `menu.test.tsx`; existing food tests; documents 05, 30, 31,
`local-development.md`, `AI_PROJECT_STATUS.md`, status line of the Phase 3 design.

## 13. Confirmation

| Rule | State |
|---|---|
| Development and Production databases | Not accessed |
| Migrations | None created, none applied outside disposable test databases |
| Azure or other costs | None |
| Git | HEAD `58c4560` as before, nothing staged, both stashes unchanged |
| App and Pooja Samagri code | Not changed |
| Step 3B | Unchanged in behaviour; all its tests passed |
