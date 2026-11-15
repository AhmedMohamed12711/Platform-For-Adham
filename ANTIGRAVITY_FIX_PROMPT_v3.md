# Prompt for Antigravity: Remaining Gaps After Commit cea9d3a (v3)

You are working on the .NET backend for the 3D Learning Platform (`ThreeDPlatform.sln`, code in `src/`). The design source of truth is `Adham.md`. The previous prompt `ANTIGRAVITY_FIX_PROMPT_v2.md` was partly applied in commit `cea9d3a`. This prompt covers only what is still missing or wrong after that commit.

## Rules
- Do the items in order. Do not refactor beyond what each item asks.
- After each item, run `dotnet build` and `dotnet test`. Both must pass before you continue.
- Money is `decimal` only.
- Do not put secrets in source control.
- At the end, report each item as Done, Partial, or Not done, with the changed file paths.

---

## 1. CRITICAL: Paid course files are still publicly reachable
- `src/Api/Controllers/UploadsController.cs` still saves course assets to `wwwroot/uploads/assets`. `Program.cs` calls `app.UseStaticFiles()`, so anyone with the URL can download paid files without logging in or being enrolled.
- Change the `asset` upload to save into the private storage folder configured by `FileStorage:BasePath` (default `App_Data/storage`). Never write course assets under `wwwroot`.
- Keep the `image` upload in `wwwroot/uploads/images` (public images are fine).
- Remove any path that serves files from `wwwroot/uploads/assets`. Delete any existing files there and add that folder to `.gitignore`.
- Make sure the `storageKey` returned by the asset upload is the value that `LocalDiskFileStorage` and the download flow use.

## 2. CRITICAL: Download URL in LocalDiskFileStorage points to a route that does not exist
- `src/Infrastructure/Storage/StorageServices.cs` builds the URL `{BaseUrl}/api/progress/files/{key}`. The real endpoint is `GET /api/progress/download/{tokenId:guid}` in `LearningController.cs`, which needs a token from `POST /api/progress/download-token`.
- Fix `GetSignedUrlAsync` so the URL is consistent with the token flow, or remove the method and make the caller use the token flow only. Pick one approach and document it in `API_DOCUMENTATION.md`.
- Add an integration test: enrolled student gets a token and downloads the file (200); non-enrolled student gets 403; a reused token is rejected; an expired token is rejected.
- Also fix the mismatched comment. `LocalDiskFileStorage` says "MonsterASP" but the base URL is `platformofcourses.runasp.net`. Confirm the actual host and make the comment and default match it.

## 3. Migrations: the unsafe legacy hack is still present
- `src/Infrastructure/DependencyInjection.cs` still calls `MarkLegacyInitialMigrationsAsAppliedAsync` before `MigrateAsync()`. This marks migrations as applied based on table existence and can skip real schema changes.
- Delete that method and its call.
- Make sure every DbContext has a baseline migration that matches the current model. Run `dotnet ef migrations list` for each context to confirm none are pending or missing.
- Document in `README.md` how to handle an existing database that was created before migrations (for example, script the baseline with `dotnet ef migrations script --idempotent`).
- Migration errors must be logged and must stop startup. No empty `catch` blocks.

## 4. Payments: webhook de-duplication is not implemented
- `GatewayEventId` does not exist anywhere in `src/`. Duplicate webhook deliveries are only ignored by checking payment status.
- Add a `GatewayEventId` column (string, max length 128) to the Payments `Payment` entity. Add a unique index on it, and add a migration.
- In `ProcessWebhookCommand`, check for an existing event with the same ID first. If it exists, return success without any state change.
- Make the index filter ignore nulls, or require the ID on all webhook payments.
- Tests: same event delivered twice gives one enrollment; a different event for the same order does not grant a second enrollment.

## 5. Payments: confirm the mock gateway is Development-only
- Check that `MockPaymentGateway` (or any mock) is registered only when `IWebHostEnvironment.IsDevelopment()` is true, in `src/Infrastructure/DependencyInjection.cs`. If the gateway configuration is missing in Production, startup must fail with a clear message.
- Add a test or startup check that proves this.

## 6. Remove the InMemory provider from production code
- `src/Infrastructure/Infrastructure.csproj` still references `Microsoft.EntityFrameworkCore.InMemory`. Remove it from Infrastructure and keep it only in `src/Tests/Tests.csproj`.
- If any production code still uses InMemory, replace it with the SQL Server provider or with an explicit startup error.
- Make sure the tests that rely on InMemory still compile and pass. Tests that need transactions must use SQL Server (for example, Testcontainers).

## 7. Target framework mismatch (decision needed, then apply)
- `Adham.md` says .NET 8 LTS. All projects in `src/` still target `net9.0`.
- Stop and ask the owner which target to use before changing it. If the answer is .NET 8, change all `.csproj` files and the EF Core and JwtBearer packages to 8.x, build, and test. If the answer is .NET 9, update `Adham.md` section 11 and `README.md` to say so.

## 8. Hosting config check
- `src/Api/web.config` now uses `hostingModel="OutOfProcess"`. The recent commits mention "Restore IIS in-process hosting". Confirm which model is correct for the production host and make sure `.github/workflows/ci-cd.yml` and `web.config` agree.
- Confirm that `ASPNETCORE_ENVIRONMENT` in `web.config` is `Production`. Confirm that Swagger is not exposed in that environment.

## 9. CORS production origin is hardcoded
- `src/Api/Program.cs` hardcodes `https://platformofcourses.runasp.net` in the production CORS policy. Move it to configuration (for example `Cors:AllowedOrigins`) and fall back to deny-all if it is empty.

## 10. Verify the docs and tests were updated
- Confirm the Postman collection and `API_DOCUMENTATION.md` no longer contain real emails, passwords, or keys. Search for `@`, `password`, `Secret`, `ClientId`, and `ClientSecret` in `*.json`, `*.md`, and `*.http` files.
- `src/Api/Api.http` must contain real requests for the main flow (register, login, create course, add lesson, submit, approve, cart, checkout, webhook valid/invalid/duplicate, progress, download token, certificate). If it is still a template stub, replace it.
- Update the test count in the docs to the real number from `dotnet test`.

## 11. Move the prompt files out of the app repo (optional)
- `ANTIGRAVITY_FIX_PROMPT*.md` files are committed to the repository root. Move them to a `docs/internal/` folder, or add them to `.gitignore` if the team does not want them in source control.

## 12. Git history and rotation (manual, owner action)
- The old PayPal ClientId and ClientSecret are still in the git history of commits before `cea9d3a`. Rotate both keys in the PayPal dashboard. Do not rely on removing them from the working tree alone.
- Optional: purge the history with `git filter-repo`. Only do this after agreeing with the team, because it rewrites all commit hashes.

## Final report
Return a table with columns: Item, Status (Done / Partial / Not done), Files changed, Notes. Then give the `dotnet build` and `dotnet test` results with the pass and fail counts. List any open decisions (items 7 and 12) at the end.
