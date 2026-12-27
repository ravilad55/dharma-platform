# Step 3B: delivery by PIN code

27 December 2026. Branch `feature/admin-panel-project`, nothing committed. Status: **finished, awaits your review.** Steps 3C to 3E have not been started.

## 1. Summary

- **Every outlet has a list of PIN codes to which it delivers**, at most 200. Owners and assigned managers change it in the portal; kitchen staff and administrators only see it.
- **The customer API answers for one PIN code** whether an outlet delivers there. Without a PIN code it promises nothing.
- **One new migration** with one new table. It was applied only to disposable test databases.
- **Tests:** 2,656 backend tests and 829 portal tests passed, 0 failed, 1 skipped as before. 13 checks in a real browser passed.

## 2. What was agreed and how it is met

| Agreed | Result |
|---|---|
| List of PIN codes, at most 200 per outlet | Yes. The 201st is refused by the portal and the API |
| Owners and assigned managers edit | Yes |
| Administrators view only | Yes. No address exists for them to change it |
| No fee, minimum order, map or distance | None built |
| PIN code in the customer API | Yes, section 3 |
| One migration | `20261227151044_AddFoodOutletServiceAreas` |
| Mobile code untouched | Yes |
| No picture address | Still none |

## 3. Endpoints

| Endpoint | Purpose |
|---|---|
| `PUT /api/v1/partner/food/outlets/{id}/delivery-area` | New. Replaces the whole list; needs the version of the outlet |
| `GET /api/v1/food/outlets/{id}/serviceability?pin=` | New. Takeaway and delivery for one PIN code |
| `GET /api/v1/food/outlets` | Now also `pin`, and `deliversToPin=true` for only the outlets that deliver there |
| `GET /api/v1/food/outlets/{id}` | Now also `pin` |

Answers about delivery: `pin_required` (no PIN code given) and `pin_not_served` are new. They replace `area_unconfirmed` from Step 3A, which no app uses yet. All rules: `docs/architecture/31-food-catalogue.md`, section 4.

## 4. Points to know for your review

1. **Delivery without PIN codes means "delivers nowhere".** The portal warns, but the administrator can still activate the outlet. The outlet's own PIN code is not added automatically.
2. **Phase 4 must check the PIN code when an order is placed.** The accepted order rules were not changed and do not know the list.
3. **The list of PIN codes is never sent to customers**, only the answer for the one they ask about. Somebody could still find it by asking for many PIN codes.
4. **Two people at the same time:** the second one is told that the list has changed and must look at it again. Nothing is overwritten silently.
5. **Repeated PIN codes** are refused by the API. The portal removes them before sending.
6. **Every change is in the audit record** with the complete list before and after.
7. **A customer's PIN code is not logged**, as long as the log level of `Microsoft.AspNetCore` stays at `Warning` as now. At `Information`, the web server would write it with the address of each request.
8. **The limit of 200 is checked by the service, not by the database.**
9. **A change reaches customers after up to 30 seconds**, as in Step 3A.

## 5. Migration

- New table `food_outlet_service_areas`. No other table is changed and nothing is filled in. SQL: `evidence/migration-up.sql`.
- The way back is refused as soon as one PIN code is stored.
- **By the records, nine migrations now wait for Development.** I did not look at that database. Both APIs refuse to start in Development until they are applied, as before.

## 6. Speed

| Topic | Result on the test computer |
|---|---|
| Finding 1,000 outlets that serve one PIN code | 7 ms, one query by index |
| Reading 1,013 outlets for the list | 100 and 134 ms, at most once in 30 seconds per process |
| A list over 1,013 kept outlets | 8.4 ms (median of 20) |

## 7. Tests

| Suite | Passed | Failed | Skipped |
|---|---|---|---|
| Unit | 1,224 | 0 | 0 |
| Architecture | 60 | 0 | 0 |
| Admin API, including food for customers and partners | 1,082 | 0 | 1 |
| Integration (customer API, Pooja Samagri) | 214 | 0 | 0 |
| Migration safety | 76 | 0 | 0 |
| **Backend** | **2,656** | **0** | **1** |
| **Portal** | **829** | **0** | **0** |

The backend build has no warnings and no errors. Format check, lint and build of the portal passed; the build repeats its notice about large files. The skipped test needs a copy of the development database and was skipped before too.

**Real browser** (portal build with the real Admin API, but data in memory instead of MySQL): warning, wrong entries, saving, 201 and 200 PIN codes, a conflict between owner and manager, kitchen staff on a phone, administrator, empty list. Pictures: `evidence/screens/`.

**Do the tests notice mistakes?** I built nine mistakes into three separate copies. All were noticed:

| Copy | Mistakes built in | Failed tests |
|---|---|---|
| A | PIN code not served shown as available; removed PIN codes stay stored; guard of the way back without effect; digits of other scripts accepted | 5 of 60, and unit tests for the digits |
| B | Audit list cut off; filter ignores whether delivery is offered; PIN code written to the log | 4 of 60 |
| C | Outlets that do not serve the PIN code sorted as available; partner treated like an administrator | 5 of 60 |

**Not tested:** a running server over a real network, behaviour behind a proxy, and the app.

## 8. Files

**New**
- `backend/src/Restaurant/Domain/DeliveryArea.cs`
- `backend/src/Dharma.Infrastructure/Persistence/Migrations/20261227151044_AddFoodOutletServiceAreas.cs` and its `.Designer.cs`
- `admin/src/features/food/outlet/DeliveryAreaDialog.tsx`
- Tests: `FoodDeliveryAreaTests.cs`, `FoodDeliveryAreaApiTests.cs`, `FoodServiceAreaSchemaMySqlTests.cs`

**Changed**
- Restaurant module: `FoodCatalogue.cs`, `FoodCatalogueContracts.cs`, `FoodCatalogueSource.cs`, `FoodContracts.cs`, `FoodOutletService.cs`, `FoodStore.cs`, `FoodAccess.cs` (comment)
- Database access: `DharmaDbContext.cs`, model snapshot, `CachedFoodCatalogueSource.cs`, `EfFoodCatalogueReader.cs`, `EfFoodStore.cs`, `FoodPartnerModel.cs`, `FoodPartnerRecords.cs`
- APIs: `FoodRequests.cs`, `FoodResponses.cs`, `PartnerFoodOutletsController.cs`, `Dharma.Api/Controllers/FoodOutletsController.cs`
- Portal: `errors.ts`, and in `features/food` `api.ts`, `rules.ts`, `types.ts`, `testData.ts`, `OutletSettings.tsx`, `MyFoodOutletPage.tsx`, `FoodOutletPage.tsx` (comment), three test files
- Existing backend tests: ten files extended or adapted. `ApiStartupMySqlTests.cs` now expects 23 instead of 22 migrations
- Documents: architecture 03, 04, 05, 23, 29, 31; `database-migrations.md`; `AI_PROJECT_STATUS.md`; `admin/README.md`; status line of the Phase 3 design

## 9. Confirmation

| Rule | State |
|---|---|
| Development and Production databases | Not accessed, no migration applied there |
| Azure or other costs, new packages | None |
| Git | HEAD `58c4560` as before, nothing staged, both stashes unchanged |
| App (`mobile`) | Not changed |
| Other uncommitted work | Unchanged. File checksums before and after show changes only in the files above |

## 10. Still open before a launch

- Applying the migrations on Development and Production, with the database rights: separate approval.
- The food-law adviser, the trusted proxy and the limit per address, as in the Step 3A report.
- Pictures (3C), app screens (3D), final regression (3E).
