# Admin Orders phase 1: corrected test, run again on MySQL

2026-12-21, branch `feature/admin-panel-project`, HEAD `6c88062`. Follows `../20261221_150706/README.md`.

## Result

**PASS.** Both tests of `StaffOrderListMySqlTests` pass, run from the repository. One line of test setup was changed. No application defect was found.

This closes the only failure of the full run at 15:07. The full suite was not repeated: a checksum shows that, apart from this line, backend, documents,
portal and mobile files are identical to that run. One test stays skipped, `DevDataCopyMigrationMySqlTests`; it needs a copy of Development data and does not concern phase 1.

## The change

File `backend/tests/Dharma.Admin.Api.Tests/StaffOrderListMySqlTests.cs`, test `ListSummaryAndDetails_AgreeForBothRoles_AndChangeNothing`:

```diff
-        for (var i = 0; i < 3; i++) orders.Add(await SeedOrderAsync(shop, customer));
+        for (var i = 0; i < 3; i++) orders.Add(await SeedOrderAsync(shop, (await api.SeedUserAsync(true, RoleCodes.Customer)).Id));
```

The setup creates a cart with every order, and a customer can have only one cart. Now each of the three orders has its own customer; the order of the other shop keeps the original one.
No check was changed. The other test of the class, the shared helpers and the application were not touched.

## Test results

| Test | Result |
|---|---|
| `ListSummaryAndDetails_AgreeForBothRoles_AndChangeNothing` | passed |
| `AFormerOwner_LosesTheOrdersAtOnce_AndTheNewOwnerGetsThem` | passed |
| **Total** | **2 passed, 0 failed, 0 skipped** |

| Point to verify | Shown by this class |
|---|---|
| Administrator: list, summary, details | yes |
| Shop owner: list, summary, details | yes |
| Agreement of list, summary and details | yes: three orders in the list and in the summary, found by number, status and time; details with contact and shop name |
| Isolation between shops | yes: another shop's order is not found in either list; a wrong or former owner gets 404 for list, summary and details |
| Reading changes nothing | yes: every table of the test database has the same content before and after |
| Customer data | **partly:** the authorised details hold it, and the 404 answers to a former owner do not contain the customer's name |

**Customer data in lists, summaries and logs is not checked by this class.** The evidence is from the 15:07 session, with identical application code: `StaffOrderApiTests` in the
repository (in-memory database) and the supplementary tests on MySQL from a temporary copy. Both passed. They were not repeated now.

## Isolation

| Check | Result |
|---|---|
| MySQL `127.0.0.1:3307` | container `dharma-test-mysql-1`, UUID `d6dc0ba2-f774-11f1-8877-26da3485ed0e`, as recorded; verified before the change was made |
| Redis `127.0.0.1:6380` | container `dharma-test-redis-1`, same instance as in the 15:07 run |
| Login | the Test server's documented `root` login, which the suite is built for |
| Database used | `dharma_it_admin_77c01023db9242dd8ca93fb050fe2ead`, created and removed by the test; the existing migrations were applied only there |
| Development | no connection opened; none seen in 29 checks of ports 3306 and 6379, about one per second; Docker's network counters of its containers unchanged |

## Clean-up

Identical before and after: databases, table structure, checksum of every table of the protected database, accounts with their credentials, grants, server settings. Redis was empty before
and after. No migration was applied to a protected database.

## Git

Nothing staged or committed; both stashes unchanged. 15 modified and 8 new files of phase 1, and three untracked report folders. The corrected test is one of the 8 new files, so Git shows no
separate change for it; see `evidence/change.diff.txt`. Full list: `evidence/git-after.txt`.
