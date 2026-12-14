# Role backfill: dry-run report (2026-12-14)

Script: `scripts/db/role-backfill-review.sql`. **Only the read-only sections (A and C, plus two extra
read-only listings) were run.** They ran inside `START TRANSACTION READ ONLY` in a read-only session,
ended in `ROLLBACK`, and nothing was written. Section B (CUSTOMER backfill) and Section D (manual
assignment template) were **not** run. Phone numbers are masked to their last 4 digits.

Database: local development MySQL (`dharma` on port 3306). No staging or production database exists.
**Repeat this dry run against each real environment before any change.**

## Results

| Check | Result |
|---|---|
| Users / customer profiles / role assignments / shops | 5 / 4 / 4 / 1 |
| Role rows present | `CUSTOMER` only (`POOJA_SHOP` and `ADMIN` rows do not exist yet; they are created by bootstrap or an approved assignment) |
| Role assignments | `CUSTOMER` × 4 |
| Users with a customer profile but no role (Section B would insert) | **0**: no CUSTOMER backfill is needed in this database |
| Role-less users without a profile (Section C, manual review) | **1** |
| ADMIN accounts | 0 (none bootstrapped yet) |

## Users requiring a manual decision

| User id | Phone | Active | Created | Owns | Sessions | Recommendation |
|---|---|---|---|---|---|---|
| `b6b72062-259f-4dd3-a50f-4d265f1c51e1` | ******0000 | yes | 2026-09-14 | 1 active shop ("Dharma Samagri Store", the development seed shop) | 0 | Grant `POOJA_SHOP` **only if** this account should sign in to the admin portal as that shop's owner. It is the development seed owner, so it can be left without a role. |

## Review notes on the script

- Section B is safe to re-run: `INSERT IGNORE` plus `NOT EXISTS`. It grants only `CUSTOMER`, and only
  to users who have a customer profile. It never grants ADMIN or POOJA_SHOP.
- Inactive users with a profile would also receive `CUSTOMER`. That is harmless because inactive
  accounts are refused at sign-in, refresh and `/me`, but the reviewer should know.
- `INSERT IGNORE` on `roles` uses the application's fixed role id. If a `CUSTOMER` row already exists
  with another id, the unique `Code` index makes it a no-op, and the grant looks the role up by code.
- Affected users receive the role at their next sign-in or refresh.
- Section D (new) is a commented-out, per-user template for POOJA_SHOP that ends in `ROLLBACK`. It
  requires that the user owns a shop.

**No COMMIT has been run, and none will be without explicit approval.**
