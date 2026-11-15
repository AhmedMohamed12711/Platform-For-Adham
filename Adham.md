# 3D Learning Platform — Backend Architecture & Documentation

> **Online Learning Platform for 3D / Architecture Courses**
> Backend Guide for the Backend Developer
> Version 1.0 — October 2026 — Based on the approved SRS

---

## 1. Executive Summary

This document describes the complete backend design for an online learning platform specialized in **3D Architecture Visualization** courses. Students buy courses, watch lessons online, download project files and assets. Instructors create and manage course content, and Admins control the whole system including payments, coupons, users, and the home page content.

### ✅ Recommended Architecture: **Modular Monolith with Clean Architecture + CQRS**

The platform is a **single deployable application** (one API), internally divided into **independent modules** (Identity, Catalog, Payments, Learning, Community, CMS). Each module follows **Clean Architecture** internally and uses **CQRS** (Commands and Queries separated via MediatR).

This gives us the boundaries and discipline of microservices **without their operational cost** — and if the platform grows large later, any module can be extracted into its own microservice **without rewriting the business logic**.

### Why not full Microservices from day one?

| Criteria     | Modular Monolith (Recommended)              | Microservices                                |
| ------------ | ------------------------------------------- | -------------------------------------------- |
| Team size    | Perfect for 1–5 backend developers         | Needs DevOps and multiple teams              |
| Deployment   | One API, one database, simple CI/CD         | Many services, containers, service discovery |
| Transactions | Simple ACID transactions across modules     | Distributed transactions / Saga patterns     |
| Cost & speed | Fast to build, cheap to host, easy to debug | Higher infra cost and complexity             |

> **Decision:** start as a Modular Monolith with **enforced module boundaries** (separate projects/namespaces, no cross-module database access, communication via interfaces and integration events). Extract to microservices later only if a module needs independent scaling (e.g., video streaming or heavy quiz traffic).

---

## 2. Users & Roles (Authorization Matrix)

The system has four roles, implemented with **ASP.NET Core Identity + JWT** roles/claims. All authorization checks are enforced at the API layer with policies, and re-validated inside command handlers where business rules matter (e.g., only the owner instructor can edit his own course).

| Role                 | Who                  | Key capabilities                                                                                                                                                                  | Key restrictions                                                                               |
| -------------------- | -------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | ---------------------------------------------------------------------------------------------- |
| **Visitor**    | Unauthenticated user | Browse courses, search, filter, view course details, watch preview lessons, see prices, see instructors & reviews, register/login  , Can buy                                               | watch full lessons, download files, or take quizzes                                |
| **Student**    | Registered buyer     | Purchase courses, watch enrolled lessons, download allowed files, track progress,  write reviews, manage profile & password, view purchase history | Cannot edit courses; can review only courses he is enrolled in                                 |
| **Instructor** | Content creator      | Create/edit own courses, add sections, lessons, upload videos & files, create quizzes and questions, view own students & stats & reviews                                          | Course goes public only after Admin approval; cannot see other instructors' courses or revenue |
| **Admin**      | System owner         | Full access: users, instructors, courses approval, payments, orders, certificates, reviews moderation, coupons, CMS & home page, statistics, permissions                          | —                                                                                             |

**Backend enforcement:** role-based policies (e.g., `require-role: Instructor`) plus **resource-based authorization** (`IAuthorizationHandler` checking course ownership). Refresh tokens + revocation for stolen-token handling.

---

## 3. Module Map & API Surface

Each module is a **vertical slice** inside the monolith: its own folder in Application/Domain/Infrastructure, its own EF Core entity configuration set, and its own route prefix. Modules communicate only through **public interfaces and integration events** (e.g., Payments module publishes `OrderPaid` → Learning module grants enrollment).

| Module              | Responsibility                                                                                                                   | Route prefix                                                   |
| ------------------- | -------------------------------------------------------------------------------------------------------------------------------- | -------------------------------------------------------------- |
| **Identity**  | Registration, login, JWT, refresh, roles, profiles, password change                                                              | `/api/auth`, `/api/users`                                  |
| **Catalog**   | Courses, sections, lessons metadata, categories, levels, software tags, instructors public profiles, reviews, coupons definition | `/api/courses`, `/api/instructors`                         |
| **Payments**  | Cart, checkout, orders, payment gateway integration, invoices, purchase history                                                  | `/api/cart`, `/api/orders`, `/api/payments`              |
| **Learning**  | Enrollments (granted on OrderPaid), lesson playback access, progress tracking, file downloads, certificates issuing              | `/api/enrollments`, `/api/progress`, `/api/certificates` |                                             |
| **Community** | Student discussions/Q&A per course                                                                                               | `/api/community`                                             |
| **CMS**       | Home page content: hero, featured courses, statistics, CTA, newsletter subscriptions                                             | `/api/cms`, `/api/newsletter`                              |
| **Admin**     | Back-office dashboards, approval workflows, moderation, global statistics                                                        | `/api/admin`                                                 |

### 3.1 Key API Endpoints per Role (summary)

| Area                         | Endpoint examples                                                                                                                                                                                                             | Role               |
| ---------------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | ------------------ |
| **Auth**               | `POST /api/auth/register`, `POST /api/auth/login`, `POST /api/auth/refresh`, `PUT /api/users/me/password`                                                                                                             | Visitor / any      |
| **Catalog (public)**   | `GET /api/courses?search=&category=&level=&software=&price=&rating=`, `GET /api/courses/{slug}`, `GET /api/courses/{slug}/reviews`, `GET /api/instructors`                                                            | Visitor            |
| **Learning (student)** | `POST /api/cart/items`, `POST /api/orders/checkout`, `GET /api/enrollments`, `GET /api/progress/courses/{id}`, `POST /api/quizzes/{id}/attempts`, `GET /api/certificates/{id}`                                    | Student            |
| **Instructor**         | `POST /api/courses`, `PUT /api/courses/{id}`, `POST /api/courses/{id}/sections`, `POST /api/sections/{id}/lessons`, `POST /api/lessons/{id}/video`, `PUT /api/courses/{id}/submit`, `GET /api/instructor/stats` | Instructor         |
| **Admin**              | `PUT /api/admin/courses/{id}/approve`, `GET /api/admin/orders`, `PUT /api/admin/coupons`, `GET /api/admin/statistics`, `PUT /api/admin/users/{id}/roles`                                                            | Admin              |
| **Downloads**          | `GET /api/lessons/{id}/files`, `GET /api/files/{id}/download` (secure, enrollment-checked, time-limited signed URL)                                                                                                       | Student (enrolled) |

> **Preview lessons:** `GET /api/courses/{slug}/preview/{lessonId}` returns a short signed streaming URL **without authentication** — matches the SRS requirement that visitors can watch previews.

---

## 4. Clean Architecture + CQRS — How It Works Here

### Solution layout (per module)

```
src/
  Api/                          (Controllers, Middleware, Program.cs)
  Application/                  (Use cases, CQRS handlers, DTOs, validation, interfaces)
    Courses/
      Commands/
        CreateCourse/           (CreateCourseCommand + Handler + Validator)
        AddLesson/
        SubmitForReview/
      Queries/
        GetCourseDetails/
        ListCourses/
      ViewModels/
    Payments/ ...
  Domain/                       (Entities, Value Objects, Domain Events, Rules — no dependencies)
    Courses/
    Orders/
    Enrollments/
  Infrastructure/               (EF Core DbContext, Repositories, Gateways, File Storage, Email)
  Modules/                      (public interfaces exposed to other modules)
  Tests/
```

Every module keeps its own folders under each layer; no module reaches into another module's internals.

**Dependency rule:** `Api → Application → Domain`. Infrastructure implements interfaces defined in Application/Domain and points inward. **Domain has zero external dependencies.**

### 4.1 CQRS in practice

| Aspect                 | Commands (write)                                        | Queries (read)                                            |
| ---------------------- | ------------------------------------------------------- | --------------------------------------------------------- |
| **Purpose**      | Change state: buy, enroll, create lesson, submit review | Read data: course list, details, dashboard stats          |
| **Return value** | ID / success / domain events — no DTOs                 | ViewModels/DTOs optimized for the screen                  |
| **Data path**    | EF Core + Domain entities + business rules              | EF Core `AsNoTracking` projections or Dapper direct SQL |
| **Libraries**    | MediatR + FluentValidation + domain events              | MediatR + projections                                     |

**Command lifecycle example — Student buys a course:**

1. API receives `CheckoutOrderCommand` → FluentValidation runs.
2. Handler loads Cart + Coupon (Catalog) and calculates price.
3. `Order` aggregate is created (Domain) → `OrderPlaced` domain event raised.
4. `PaymentGateway` processes payment (Infrastructure service).
5. On success: `OrderPaid` integration event published → Learning module handler creates `Enrollment` → student can watch.
6. **One EF Core `SaveChanges` per command** → atomic transaction; failure rolls everything back.

**Query lifecycle example — Course details page:** a single query handler returns **one denormalized ViewModel** (course info, instructor, rating, lessons count, duration, software tags, price, reviews summary) built with `AsNoTracking` projections — no domain loading, fast and cacheable (10-min cache; invalidated on course update command).

---

## 5. Data Model (SQL Server + EF Core)

One SQL Server database, **one EF Core DbContext per module** (module-owned tables, no cross-module FKs — cross-module references store IDs only). Migrations are per-module. Key tables:

| Table                               | Module   | Important columns                                                                                                                                                                 |
| ----------------------------------- | -------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| **Users / Roles**             | Identity | ASP.NET Identity tables + FullName, AvatarUrl, Bio (instructor)                                                                                                                   |
| **Courses**                   | Catalog  | Id, Slug, Title, Subtitle, Description, InstructorId, CategoryId, Level, Price, DiscountPrice, Status (Draft/PendingReview/Published/Archived), DurationMinutes, IsLifetimeAccess |
| **Sections / Lessons**        | Catalog  | Section: CourseId, Title, Order. Lesson: SectionId, Title, VideoUrl, DurationMinutes, IsPreview, Order, Type (Video/Article)                                                      |
| **LessonAssets**              | Catalog  | LessonId/SectionId, FileName, StorageKey, SizeBytes, AllowedDownload (bool)                                                                                                       |
| **SoftwareTags / Categories** | Catalog  | 3ds Max, Corona, V-Ray, Unreal Engine, Photoshop… (addable without code change)                                                                                                  |
| **Reviews**                   | Catalog  | CourseId, StudentId (must be enrolled, 1 review per course), Rating 1–5, Comment, AdminModerationStatus                                                                          |
| **Carts / CartItems**         | Payments | StudentId, CourseId (unique per cart)                                                                                                                                             |
| **Orders / OrderItems**       | Payments | Order: StudentId, Status (Pending/Paid/Failed/Refunded), TotalAfterCoupon. OrderItem: CourseId, UnitPrice                                                                         |
| **Payments**                  | Payments | OrderId, Gateway (Paymob/Fawry/Stripe), GatewayRef, Amount, Status, WebhookPayload                                                                                                |
| **Coupons**                   | Payments | Code, DiscountType (%/fixed), Value, ExpiryDate, MaxUses, UsedCount, Active                                                                                                       |
| **Enrollments**               | Learning | StudentId, CourseId (unique together), GrantedAt, Source (Purchase/Coupon/AdminGrant), ExpiresAt (null = lifetime)                                                                |
| **LessonProgress**            | Learning | EnrollmentId, LessonId, WatchedSeconds, Completed (bool), CompletedAt                                                                                                             |
| **Certificates**              | Learning | Id (verification code), EnrollmentId, StudentId, CourseId, IssuedAt, PdfUrl                                                                                                       |
| **QuizAttempts**              | Quizzes  | QuizId, StudentId, Score, Passed, AnswersJson, AttemptedAt                                                                                                                        |

> **Certificates rule:** a certificate is issued (background job) when **enrollment progress = 100%** AND **all course quizzes passed**. PDF generated server-side (QuestPDF) and stored in blob storage.

---

## 6. Payments & Checkout Flow

**Gateway-first design:** an `IPaymentGateway` abstraction with adapters (start: **Paymob** or **Stripe** for international cards). The Payments module **never trusts the client** — order state changes only via gateway callback/webhook, verified with HMAC/signature.

**Checkout flow (happy path):**

1. Student adds courses to cart → `POST /api/cart/items` (server validates course is Published).
2. Applies coupon → server validates expiry/usage and recalculates.
3. `POST /api/orders/checkout` → creates Order (Pending) + Payment record, returns gateway redirect/payment-key.
4. Gateway redirects user back + sends webhook → handler **verifies signature**, marks Order Paid (**idempotent** — duplicate webhooks ignored).
5. `OrderPaid` integration event → Learning module creates Enrollment(s) → cart cleared → confirmation email/invoice (QuestPDF).
6. Failed/expired pending orders are cancelled by a background job (e.g., 30 min).

**Refunds:** Admin-only command that marks order Refunded and emits `OrderRefunded` → Learning module revokes enrollment access. All payment operations are logged for reconciliation.

---

## 7. Media, Video Streaming & File Downloads

| Content                                | Storage                                   | Delivery                                                                                                                                                                      |
| -------------------------------------- | ----------------------------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| **Course videos**                | Cloud object storage (S3 / Cloudflare R2) | Private bucket — playback via time-limited signed URLs; recommended: video-hosting platform with domain-locked embed (Vimeo Pro / Bunny Stream / Mux) to prevent downloading |
| **Course files / assets**        | Object storage (private)                  | Signed, expiring download URLs generated only after enrollment check                                                                                                          |
| **Images (thumbnails, avatars)** | Object storage (public/CDN)               | Served via CDN with cache headers                                                                                                                                             |
| **Certificates (PDF)**           | Object storage                            | Public verification URL + authenticated download                                                                                                                              |

**Uploads (instructor side):** large video uploads go **directly from the browser to storage** using presigned URLs (multipart upload) so the API is never a bandwidth bottleneck. The backend validates size/type, creates the Lesson record in `PendingProcessing` state, and marks it `Ready` when the storage/webhook confirms processing.

**Anti-leech:** download endpoints check enrollment on every request and issue short-lived URLs (e.g., 5 minutes).

---

## 8. Progress
**Progress:** the player sends periodic heartbeat updates (e.g., every 30s or on lesson end) → `RecordProgressCommand` updates LessonProgress (**idempotent**, keeps max watched position). Course progress = completed lessons / total lessons. Students see % on their dashboard.



---

## 9. Security & Cross-Cutting Concerns

| Concern                        | Approach                                                                                                    |
| ------------------------------ | ----------------------------------------------------------------------------------------------------------- |
| **Authentication**       | ASP.NET Core Identity + JWT access token (15 min) + refresh token (rotating, stored hashed, revocable)      |
| **Authorization**        | Role policies + resource-based handlers (course ownership, enrollment checks)                               |
| **Payment integrity**    | Webhook signature verification + idempotency keys; no state change from client callbacks alone              |
| **File protection**      | Private storage + signed URLs + enrollment re-check per download                                            |
| **Validation**           | FluentValidation on every command; server-side price calculation (never trust client totals)                |
| **Rate limiting**        | ASP.NET Core rate limiting on auth and public endpoints                                                     |
| **Logging & monitoring** | Serilog structured logs → Seq/ELK; health checks; OpenTelemetry traces; audit log for admin actions        |
| **Error handling**       | Global exception middleware + ProblemDetails; domain errors mapped to 400/403/404 without leaking internals |
| **Background jobs**      | Hangfire (dashboard for admins): certificate issuing, order expiry, email sending, stats aggregation        |

---

## 10. Dashboards & Statistics

| Dashboard            | Shows                                                                                                              | Backend approach                                                       |
| -------------------- | ------------------------------------------------------------------------------------------------------------------ | ---------------------------------------------------------------------- |
| **Admin**      | Revenue (today/month), orders, top courses, new users, pending course approvals, reviews to moderate, coupon usage | Query handlers + cached aggregates (refreshed every 5 min by Hangfire) |
| **Instructor** | Own courses only: students count, revenue share, completion rate, quiz pass rates, recent reviews                  | Queries filtered by instructor ownership claim                         |
| **Student**    | My courses, progress %, certificates, purchase history                                                             | Simple queries per user                                                |

**CMS endpoints** let the Admin edit home-page sections (hero text/image, featured course IDs, statistics numbers, CTA, testimonials) stored as structured JSON — **adding new courses or sections requires zero code changes**, as required by the SRS.

---

## 11. Tech Stack & Deployment

| Layer                     | Choice                                                                              |
| ------------------------- | ----------------------------------------------------------------------------------- |
| **Framework**       | .NET 9, ASP.NET Core Web API                                                        |
| **CQRS/Messaging**  | MediatR + domain/integration events in-process                                      |
| **ORM / DB**        | EF Core 8 + SQL Server (Dapper allowed for heavy read queries)                      |
| **Auth**            | ASP.NET Core Identity + JWT                                                         |
| **Validation**      | FluentValidation                                                                    |
| **Background jobs** | Hangfire                                                                            |
| **Storage**         | S3/R2-compatible object storage + CDN; video hosting via Bunny Stream / Vimeo / Mux |
| **Payments**        | Paymob / Fawry (Egypt) + Stripe (international) behind `IPaymentGateway`          |
| **Docs & tests**    | Swagger/OpenAPI; xUnit + unit tests per handler + integration tests per flow        |

**Deployment:** Docker image of the API, hosted on any VPS/cloud (Azure / Hetzner / AWS), SQL Server managed or containerized, CI/CD via GitHub Actions. Single environment to start (staging optional). **Scaling path later:** split Learning or Payments module into its own service with a message broker (e.g., RabbitMQ) — the module boundaries already support it.

---

## 12. Suggested Build Phases

| Phase                                 | Scope                                                                              | Outcome                                            |
| ------------------------------------- | ---------------------------------------------------------------------------------- | -------------------------------------------------- |
| **1 — Foundation**             | Solution structure, Identity (register/login/JWT), module skeleton, EF setup, CI   | Working skeleton with auth                         |
| **2 — Catalog & Instructors**  | Courses/sections/lessons CRUD, categories, software tags, review-approval workflow | Instructors can build courses; visitors can browse |
| **3 — Payments**               | Cart, orders, gateway integration, webhooks, coupons, enrollments on payment       | Students can buy and get access                    |
| **4 — Learning**               | Playback access, progress heartbeats, secure downloads                             | Full student experience                            |                      |
| **5 — Dashboards & CMS**       | Admin/instructor dashboards, home-page CMS, newsletter, stats jobs                 | Launch-ready platform                              |

> **Note:** This document covers the backend only. API contracts (request/response samples) can be generated from Swagger once Phase 1 is implemented.