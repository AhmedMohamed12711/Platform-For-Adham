# Prompt for Antigravity — Fix & Complete the 3D Learning Platform Backend

You are working on a .NET backend for a 3D Learning Platform (solution: `ThreeDPlatform.sln`, code in `src/` with projects Api, Application, Domain, Infrastructure, Modules, Tests). It is a Modular Monolith with Clean Architecture + CQRS (MediatR + FluentValidation). The design document is `Adham.md` — read it first; it is the source of truth.

Apply ALL of the following fixes in the exact order given. Do not refactor beyond what is asked. After each phase, build the solution (`dotnet build`) and run the tests (`dotnet test`) — everything must pass before moving to the next phase.

---

## PHASE 1 — Critical Security & Payment Fixes

### 1.1 Never trust client-sent prices (free-purchase exploit)
- `AddToCartCommand` (src/Application/Payments/Commands/AddToCart/AddToCartCommand.cs) currently accepts `Price` and `DiscountPrice` from the request body and stores them. Remove these fields from the request entirely.
- Instead, the handler must load the Course from the Catalog (inject or resolve `ICatalogDbContext` / a public module interface — see 3.1) and copy `Course.Price` / `Course.DiscountPrice` server-side. Reject with a validation error if the course does not exist or is not in `Published` status.
- In `CheckoutOrderCommand` (src/Application/Payments/Commands/Checkout/CheckoutOrderCommand.cs), re-read current prices from the Catalog at checkout time (not the stale cart values) and recompute subtotal, coupon discount, and total. Server-side calculation only — the client never sends totals.

### 1.2 Webhook signature verification + amount reconciliation
- The current `MockPaymentGateway` returns `IsValid: true, IsPaid: true` unconditionally, so anyone can POST to `/api/payments/webhook/{gateway}` and get free enrollments. Fix:
  1. Create an `IPaymentGateway` implementation skeleton for **Paymob** (HTTP client, configurable via appsettings keys, currently pointing to a sandbox base URL) and keep a `MockPaymentGateway` only for the Development environment (register it conditionally via `IWebHostEnvironment`).
  2. Implement real HMAC/SHA-512 signature verification for Paymob (and the equivalent for Stripe if you add it) inside the gateway adapter. If the signature is invalid, return `IsValid: false` and the webhook handler must log a warning and return 400 WITHOUT changing any order state.
  3. Reconcile the amount: compare `AmountPaid` from the verified webhook against the order's `TotalAfterCoupon`. If they don't match, mark the payment as `Failed`/flagged for review and do NOT grant enrollments. Log full details.
  4. Make webhook processing idempotent: dedupe by gateway event/reference ID (add a `GatewayEventId` column with a unique index on Payments if needed). Duplicate deliveries must be ignored (return 200 OK, no state change).

### 1.3 Atomicity for payment → enrollment
- The webhook handler currently writes to 3 different DbContexts (Payments, Learning, Catalog) each with its own `SaveChangesAsync` — no transaction. Fix using one of these approaches (prefer A if feasible):
  - **A. Single transaction:** wrap the whole webhook handling in an explicit `Database.BeginTransactionAsync()` on the Payments context; for the Learning/Catalog contexts pass the Payments connection + transaction into their `DbContextOptions` (use `UseTransaction`) so all three commit atomically.
  - **B. Outbox-lite:** if A is too invasive, write the paid state in ONE context commit, then record an outbox row and process enrollment-granting in a retry loop until success, so enrollments can never be silently lost.
- Either way: a partial failure must never leave the order Paid without enrollments, or enrollments granted without a Paid order.

### 1.4 Enforce review rules
In `CreateReviewCommand` (src/Application/Catalog/Commands/CreateReview/):
- Verify the student has an active enrollment in the course (query Learning module data); throw/return a validation error if not enrolled.
- Reject duplicate reviews (one per student per course) with a friendly validation message.
- Default `ModerationStatus` to `Pending`, NOT `Approved`. Only the Admin moderation endpoint makes reviews visible publicly.
- Add a unique index on `Reviews (StudentId, CourseId)` in the Catalog entity configuration.

### 1.5 Move secrets out of source control
- Remove the hardcoded `JwtSettings.Secret` from `src/Api/appsettings.json` (leave a placeholder empty value with a comment). Load the real value from environment variables or .NET user-secrets; fail fast at startup with a clear error if it's missing.
- Same treatment for SMTP credentials, payment gateway keys, and any storage credentials.

---

## PHASE 2 — Important Fixes

### 2.1 Background jobs (Hangfire)
- Add Hangfire with SQL Server storage and its dashboard (admin-only authorization filter).
- Jobs required (per Adham.md):
  1. **Certificate issuing:** a recurring job that finds enrollments at 100% progress where all course quizzes are passed and no certificate exists yet, and dispatches `IssueCertificateCommand` for each.
  2. **Pending order expiry:** cancel Pending orders older than 30 minutes.
  3. **Coupon expiry** is handled by domain logic already — no job needed.
- When `RecordLessonProgressCommand` completes a lesson that brings an enrollment to 100% and quizzes are all passed, enqueue certificate issuing immediately too (don't wait for the recurring job).

### 2.2 Logging, health checks, environment guards
- Add Serilog (console + rolling file sinks) wired in Program.cs, with request logging and trace IDs.
- Add health checks (`AddHealthChecks` + DB check) and `MapHealthChecks("/health")`.
- Register Swagger only in Development (`if (app.Environment.IsDevelopment())`).
- Replace the CORS `AllowAnyOrigin` wildcard with a configurable allowed-origins list from appsettings (dev default can stay permissive).

### 2.3 Fix course progress percentage
- `RecordLessonProgressCommand` currently divides completed lessons by lessons that have progress rows. Fix: the denominator must be the TOTAL number of published lessons in the course (from Catalog). A student who completed 2 of 20 lessons shows 10%, not 100%.

### 2.4 Authorization hardening
- Take `StudentId` / `InstructorId` from the authenticated user (via the existing `ICurrentUserService`), NEVER from the request body. Fix every command that currently trusts client-supplied user IDs: `CreateReviewCommand`, `AddToCartCommand`, `CheckoutOrderCommand`, quiz attempts, progress, certificate issue, and all instructor course commands.
- Add resource-based authorization for instructor course operations: an `IAuthorizationHandler` (or at minimum a handler-level check in EVERY instructor command handler) verifying the requesting instructor owns the course — including `ApproveCourseCommand` flows and lesson/section/asset mutations. Return 403 on mismatch.
- Keep the existing role attributes on controllers, but ownership must be re-validated in handlers.

### 2.5 Migrations instead of EnsureCreated
- Remove the `EnsureCreatedAsync` + manual `CreateTablesAsync` + `catch { }` hack in `src/Infrastructure/DependencyInjection.cs`.
- Generate real EF Core migrations for each DbContext (`dotnet ef migrations add Initial -c <Context> -p Infrastructure -s Api`) and apply them with `context.Database.Migrate()` at startup (or via a migrations host). Remove the silent empty catch — log and fail fast on migration errors.
- Remove the InMemory fallback when the connection string is missing — throw a clear startup error instead (never silently run production on InMemory).

### 2.6 Coupon behavior + concurrency
- When a coupon code is provided at checkout but is invalid/expired/exhausted, do NOT silently skip it: return a validation error telling the user the coupon is invalid and why.
- Add a concurrency token (rowversion) to `Coupon` and handle `DbUpdateConcurrencyException` on `UsedCount++` with a retry, so concurrent checkouts can't over-use a coupon.

### 2.7 Missing validators
Add FluentValidation validators for every command that lacks one, at minimum: `RecordLessonProgressCommand` (WatchedSeconds >= 0, lesson exists), `SubmitCourseForReviewCommand`, `ProcessWebhookCommand` (payload/signature required), `RefundOrderCommand` (reason required), `IssueCertificateCommand`, quiz create/attempt commands, `ModerateReviewCommand`. Register them so the existing `ValidationBehavior` pipeline picks them up automatically.

---

## PHASE 3 — Minor / Cleanup

1. Move `LearningDbContext` out of `PaymentsDbContext.cs` into its own file `src/Infrastructure/Persistence/LearningDbContext.cs`.
2. `SmtpEmailSender`: stop swallowing SMTP exceptions silently — log the full exception with `_logger.LogError(ex, ...)`. Send attempt results should be observable in logs.
3. Download tokens: replace the in-memory static dictionary `InMemoryDownloadTokenCache` with a DB-backed token table (hash the token, single-use: delete on first validation) OR a distributed cache — must survive restarts and be single-use. Keep the 15-minute expiry.
4. In `RecordLessonProgressCommand`, reject progress writes when the enrollment is `IsRevoked` or `ExpiresAt` has passed.
5. `SubmitCourseForReviewCommand`: add a state-machine guard — only `Draft` (and `PendingReview` after edits) courses can be submitted; reject submission of `Published`/`Archived` courses; require the course to have at least one section and one lesson before submission.
6. Fix the target framework/package mismatch: unify on **net9.0** (or net8.0 per Adham.md — pick net8.0 LTS to match the doc) and align EF Core / JwtBearer package versions with that framework everywhere.
7. Remove duplicate endpoints: consolidate progress/play/certificate endpoints into `LearningController` (or `EnrollmentsController`) — pick one, delete the duplicates from the other, and update `Api.http` and the Postman collection accordingly.
8. Align route prefixes with Adham.md section 3.1 where cheap: `/api/progress/...` instead of `/api/learning/...` for progress endpoints (add `[Route]` changes + keep old routes temporarily with `[Obsolete]`-style duplicates only if the frontend already depends on them — otherwise just rename).
9. Add a dedicated `PaymentStatus` enum (Pending/Succeeded/Failed) instead of reusing `OrderStatus` on `Payment.Status`.

---

## PHASE 4 — Verification (do this last)

1. `dotnet build` the solution with zero warnings-as-errors regressions.
2. `dotnet test` — all ~37 existing tests pass; UPDATE any test that relied on client-sent prices or auto-approved reviews, and ADD new unit tests for: server-side repricing (attempt to add a course with a tampered price → server uses catalog price), webhook signature rejection, webhook idempotency (same event twice → one enrollment), review rules (not enrolled → rejected; duplicate → rejected; created as Pending), coupon invalid-at-checkout error, progress percentage with partial lessons, expired-order expiry job logic.
3. Run the API and smoke-test with the `Api.http` file: register → login → instructor creates course + lessons → submit → admin approve → student adds to cart → checkout (mock gateway) → webhook (valid + invalid + duplicate signature) → enrollment exists → progress → certificate.
4. Produce a short summary of every file changed and any open items you could not complete.

## Constraints
- Do NOT change the module boundaries (no cross-module DbContext access — use public interfaces in `src/Modules/` or read models; if you need a Catalog read from Learning/Payments, expose a narrow interface like `ICoursePricingReader` in Modules/ and implement it in Infrastructure).
- Keep the existing CQRS/MediatR patterns, naming conventions, and folder structure.
- Money is `decimal` only — never introduce double/float for money.
- Do not commit secrets; use appsettings placeholders + user-secrets.
