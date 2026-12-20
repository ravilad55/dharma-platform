# Security checks

| Check | Evidence |
|---|---|
| Customers reach only their own orders; partners only their own shops | `OrderLifecycleTests.OrdersAndStock_AreOnlyReachedByTheirOwners...`, `OrderActionApiMySqlTests`, `InventoryApiMySqlTests`, `ShopSecurityMySqlTests` |
| Stock history names no customer | `OrderLifecycleTests.OrdersAndStock_...` |
| Ledger and key records are append-only, in the code and through grants | `LedgerProtectionTests`, `AppendOnlyGuardTests`, `RuntimeGrantsMySqlTests` |
| Audit texts are redacted | `AuditRedactionTests` |

Corrections made in this stage, both with regression tests that failed before:

1. HTTP 500: `X-Correlation-ID` is now in the response header, equal to the one in the body (`ProblemDetailsExceptionHandler.cs`).
2. HTTP 400 from the framework: no .NET type names any more (`AllowInputFormatterExceptionMessages = false`, `DharmaHostExtensions.cs`).

Not corrected by this stage: grants of the existing runtime accounts. An operator has to do this, see the release checklist.
