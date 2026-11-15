# Prompt for Antigravity: Security, Completion & Cleanup Pass, 3D Learning Platform Backend (v2)

You are working on a .NET backend for a 3D Learning Platform. Solution: `ThreeDPlatform.sln`. Code is in `src/` (projects: Api, Application, Domain, Infrastructure, Modules, Tests). It is a Modular Monolith with Clean Architecture and CQRS (MediatR + FluentValidation).

The design document `Adham.md` is the source of truth for behavior. `ANTIGRAVITY_FIX_PROMPT.md` was a previous fix list. A static audit found that several items from that list are still open or only partly done. This prompt covers the remaining work.

## Working rules
- Work in the phase order below. Do not refactor beyond what each item asks.
- After each phase, run `dotnet build` and `dotnet test`. Everything must pass before you move on.
- Money is `decimal` only. Never use `double` or `float` for money.
- Keep existing CQRS/MediatR patterns, naming, and folder structure.
- Do not commit secrets. Use placeholders in appsettings and user-secrets or environment variables for real values.
- If an item cannot be completed, leave a `// TODO(security):` comment, and list it in the final report.
- Final output: a list of every changed file, what changed, the build/test results, and any open items.

---

## PHASE 1: Critical security (do first)

### 1.1 Rotate and remove committed secrets
- `src/Api/appsettings.json` contains live PayPal credentials (`PayPalSettings`). Replace them with empty placeholders and a comment that says where to set them.
- Remove the JWT secret from `src/Api/appsettings.Development.json`. Generate it from user-secrets or environment variables in Development.
- `src/Api/web.config` sets `JwtSettings__Secret` to `__JWT_SECRET__`. Remove that line, or make startup reject that value.
- Startup must fail fast with a clear message if the JWT secret is missing, empty, equal to `__JWT_SECRET__`, or shorter than 32 characters.
- Remove real-looking credentials (email and password) from `3D_Learning_Platform.postman_collection.json` and `API_DOCUMENTATION.md`. Replace them with `{{email}}` and `{{password}}` variables. Correct the claim in `API_DOCUMENTATION.md` that secrets are not in source control.
- Update `.gitignore` to exclude `src/Api/App_Data/` and `wwwroot/uploads/`.
- Add a short note to `README.md` that lists the required secrets and how to set them.

### 1.2 Fix the PayPal webhook fail-open
- `src/Infrastructure/Payments/PayPalPaymentGateway.cs` (around lines 245–248) returns `true` when `WebhookId` is empty. Change it so verification always fails closed. If `WebhookId` is missing, return invalid and log a warning. Never return true by default.
- Add tests: missing WebhookId returns invalid, bad signature returns invalid, and valid signature returns valid (use a fake HTTP handler).
- Webhook handling must not change order state when verification fails. The controller must return 400.

### 1.3 Protect paid course files (Adham.md section 7)
- `src/Api/Controllers/UploadsController.cs` saves assets under `wwwroot/uploads/assets`, and `Program.cs` serves that folder with `UseStaticFiles`. Anyone with a URL can download paid content.
- Stop serving lesson assets and videos from `wwwroot`. Store them in a private folder (for example `App_Data/storage`) or in object storage.
- Serve files only through an authenticated endpoint, for example `GET /api/files/{id}/download`. It must:
  1. Check that the caller is authenticated.
  2. Check that the caller has an active enrollment for the lesson's course (Learning module interface, no direct DbContext access across modules).
  3. Return a short-lived signed URL or stream the file. Respect the 15-minute single-use token design already in `DbDownloadTokenCache`.
- Preview lessons are the only exception, as described in Adham.md section 3.1.
- Add tests for: non-enrolled user gets 403, enrolled user gets the file, expired or reused token is rejected.

### 1.4 Replace mock file storage in production DI
- `src/Infrastructure/DependencyInjection.cs` registers `MockFileStorage` in all environments. Its URLs point to `cdn.3dplatform.com`, which does not work.
- Register `MockFileStorage` only in Development. Add a real storage implementation behind `IFileStorage` (local disk path from config, or S3/R2 compatible), selected by configuration.
- In production, startup must fail if no real storage is configured.

---

## PHASE 2: Finish the open items from the previous prompt

### 2.1 Payment webhook integrity (previous item 1.2)
- Verify the signature in the gateway adapter for every configured gateway (PayPal and InstaPay, as implemented). Remove any path that accepts unsigned events.
- Reconcile amounts: compare the verified paid amount and currency with the order's `TotalAfterCoupon`. On mismatch, mark the payment `Failed` or `FlaggedForReview`. Do not grant enrollments. Log full details.
- Add a `GatewayEventId` column with a unique index on the Payments table. Duplicate events return 200 and change nothing.
- Fix `src/Application/Payments/.../ProcessWebhookCommand.cs`: it skips the amount check when `AmountPaid == 0`. Remove that skip. Also make sure the dedupe does not depend only on payment status.
- `MockPaymentGateway` may only be registered in Development (use `IWebHostEnvironment`). In Production, a missing gateway must be a startup error, not a silent mock.
- Tests: valid signature, invalid signature (no state change), amount mismatch (no enrollment), duplicate event (one enrollment), zero-amount event (rejected).

### 2.2 Atomic payment to enrollment (previous item 1.3)
- Move the shared transaction block (currently copied into four handlers) into one reusable helper or pipeline behavior. Use it in all four places.
- Remove the non-atomic `else` branch. A partial failure must never leave an order Paid without enrollments, or enrollments without a Paid order.
- Test it against SQL Server with a real database (Testcontainers or a local instance). The InMemory provider does not support transactions. Do not rely on it for this test.

### 2.3 Coupon usage on expiry (audit I3)
- `src/Infrastructure/BackgroundJobs/CertificateIssuingJob.cs` cancels Pending orders but does not decrement `Coupon.UsedCount`. Decrement it in the same transaction, using the concurrency retry from item 2.6 of the previous prompt.
- Move the order-expiry logic out of `CertificateIssuingJob` into its own `OrderExpiryJob`. A certificate job must not expire orders.
- Add a test: expiring a Pending order with a coupon restores the usage count.

### 2.4 Authorization hardening (previous item 2.4, audit I4)
- `src/Application/Common/Security/CurrentUserGuard.cs` accepts a user ID from the request body when no user is authenticated. Remove that fallback. If there is no authenticated user, return 401.
- Make sure every controller that issues commands has `[Authorize]` (or an explicit `[AllowAnonymous]` with reason). Check all controllers.
- `CreateReviewCommand` takes `StudentName` from the client. Take it from the user profile instead.
- Keep the role attributes. Ownership checks must stay in the handlers. Verify every instructor course, section, lesson, and asset command checks ownership and returns 403 on mismatch.

### 2.5 Migrations (previous item 2.5, audit I6)
- Remove `MarkLegacyInitialMigrationsAsAppliedAsync` from `src/Infrastructure/DependencyInjection.cs`. It marks migrations as applied based on table existence, which is unsafe on drifted schemas.
- Create a clean baseline migration for each DbContext. Document the steps for existing databases in `README.md` (for example, drop and recreate in Development, or script the baseline with `--idempotent`).
- Confirm the InMemory provider is not referenced by `Infrastructure.csproj`. Keep it only in the Tests project.
- Apply migrations at startup with `Database.Migrate()`. Log and fail fast on errors. No empty catch blocks.

### 2.6 Hosting and environment guards (previous item 2.2, audit I1, I2, Minor)
- In `src/Api/Program.cs`, register Swagger UI and the Swagger endpoint only when `app.Environment.IsDevelopment()`.
- Replace the CORS fallback `SetIsOriginAllowed(_ => true)` with the allowed-origins list from configuration. Do not allow credentials with a wildcard origin. In Development, allow only `localhost` origins.
- Remove the duplicate Serilog sinks. Keep only one configuration source (appsettings) and remove the code-level duplicates.
- Add rate limiting to login, register, refresh, and password endpoints (not only the OTP endpoint in `AuthController.cs`). Use ASP.NET Core rate limiting, as described in Adham.md section 9.

### 2.7 Remaining small items from the audit
- `SmtpEmailSender` silently skips sending when the password is empty. Make it fail with a logged error, or skip only when SMTP is disabled by an explicit setting.
- Certificate job loads all enrollments without paging. Process them in batches (for example 200 at a time).
- Progress `completedCount` is not limited to published lessons, so the percentage can exceed 100. Count only published lessons and clamp to 0–100.
- `ICmsDbContext` is mapped to `IdentityDbContext`. Give CMS its own DbContext or remove the mapping, and fix the duplicate `IIdentityDbContext` registration.
- Delete placeholder `Class1.cs` files. If `src/Modules/` stays empty, either add the public interfaces there (for example `ICoursePricingReader`, `IEnrollmentReader`) or remove the folder and update Adham.md.

---

## PHASE 3: Decisions, alignment, and documentation

### 3.1 Target framework
- Adham.md says .NET 8 (LTS). The code targets net9.0. Migrate all projects to net8.0 and align EF Core and JwtBearer package versions to 8.x. Build and test after the change. If a package has no 8.x version, stop and report it.

### 3.2 Payment gateways
- Adham.md lists Paymob, Fawry, and Stripe. The code uses PayPal and InstaPay. Keep the code as it is. Update Adham.md section 5 and 6 to say which gateways are implemented, and list the others as future work.

### 3.3 Routes and endpoints (previous items 3.7 and 3.8)
- Align routes with Adham.md section 3.1. Certificate and enrollment routes should match the table in that section (for example `/api/certificates/{id}`). Where the code differs, change the code and tell me what changed.
- Consolidate duplicate progress, play, and certificate endpoints into one controller. Delete the duplicates.
- `Api.http` is still the template stub. Replace it with real requests for the main flow: register, login, instructor creates course, adds section and lesson, submits, admin approves, student adds to cart, checkout, valid webhook, invalid webhook, duplicate webhook, progress, certificate.
- Update the Postman collection to match. Fix the stale `storageKey` field.

### 3.4 Documentation sync
- Update `API_DOCUMENTATION.md`, `Adham.md`, and `README.md` so they match the code. Remove conflicting test counts. Use the actual number from `dotnet test`.
- Remove the claim that JWT secrets are not in source control, unless it is true after Phase 1.

### 3.5 CI
- Check `.github/` workflows. Make sure CI runs `dotnet build` and `dotnet test` on push and pull request. Do not add secrets to the workflow file. Use GitHub secrets.

---

## PHASE 4: Tests and verification

1. Add or update tests for every item above that changes behavior. Include the webhook, file access, authorization, coupon, progress, and transaction tests named in the items.
2. `dotnet build` must succeed with no new warnings.
3. `dotnet test` must pass.
4. Run the API in Development and smoke-test the main flow from `Api.http`. Confirm:
   - Swagger is reachable in Development and not in Production configuration.
   - A paid file cannot be downloaded by a non-enrolled user.
   - A forged PayPal webhook is rejected and changes nothing.
5. Search the repo for leftover secrets (for example `PayPal`, `Secret`, `password`, `@` in JSON). Report any hits that remain.
6. Produce a final report with:
   - Table of all items (ID, status: Done / Partial / Not done, file paths).
   - List of changed files.
   - Test results (count, pass/fail).
   - Open items and the reason for each.
   - Any manual steps for the owner, such as rotating the PayPal secret and removing it from git history.

## Out of scope
- Do not add new features or new modules.
- Do not change the front end.
- Do not change the database engine (stay on SQL Server).
