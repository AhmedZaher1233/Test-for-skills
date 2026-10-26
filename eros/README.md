# EROS — Employee Requests & Orders System

Implementation of [specs/employee-requests-portal/spec.md](../specs/employee-requests-portal/spec.md).

## Run it

```powershell
.\run.ps1          # or double-click run.cmd
.\run.ps1 -Reset   # start from a fresh seeded database
```

Open **http://localhost:5173**. The REST API is on the same host under **/api/v1**.

All seed users use the password **`Test@1234`**:

| Email | Role |
|---|---|
| emp1@eros.test (Youssef) · emp2@eros.test (Mona) · emp3@eros.test (Ali) | Employee |
| emp.nomgr@eros.test (no manager) | Employee |
| mgr.it@eros.test (Karim) · mgr.sales@eros.test (Laila) · ceo@eros.test (Omar) | Manager |
| hr@eros.test (Hana) · hr2@eros.test (Tarek) | HR Officer |
| admin@eros.test (Sara) | Admin |
| locked@eros.test · inactive@eros.test | Locked / inactive accounts |

## Stack

| Layer | Technology |
|---|---|
| Runtime | .NET 10 (LTS), ASP.NET Core |
| UI | Blazor Web App — interactive server rendering, static SSR sign-in page |
| API | Minimal APIs, JSON, `/api/v1` |
| Data | EF Core 10 + SQLite (`src/Eros.Web/App_Data/eros.db`, created and seeded on first start) |
| Auth | Cookie `eros_session` (httpOnly, SameSite=Strict), BCrypt password hashes, server-side sessions |
| i18n | `Localization/en.json`, `Localization/ar.json`, RTL for Arabic |
| Tests | xUnit — `dotnet test Eros.slnx` |

## Project layout

```
src/Eros.Web/
  Domain/          entities and enums
  Data/            EF Core context, seed data
  Services/        business rules: requests, workflow, balances, calendar, admin, escalation
  Api/             REST endpoints
  Infrastructure/  clock, localization, errors, cookie/session setup, security headers
  Components/      Blazor layout, shared components, pages
  Localization/    en.json, ar.json
  wwwroot/         app.css (design tokens), app.js
tests/Eros.Tests/  unit tests for business rules
```

## Testing hooks (non-production only)

| Call | Purpose |
|---|---|
| `POST /api/v1/dev/reset` | wipe and re-seed the database |
| `POST /api/v1/dev/clock` `{"now":"2026-11-01T09:00:00+02:00"}` | shift the server clock (`{"now":null}` restores) |
| `GET /api/v1/dev/outbox` / `DELETE /api/v1/dev/outbox` | read / clear sent emails |
| `POST /api/v1/admin/jobs/escalation/run` | run the escalation job (Admin) |

UI automation:

- Every interactive element has a `data-testid`, as described in spec 6.6.
- Wait for `body[data-ready="true"]` before you interact with a page. It is set once the interactive Blazor circuit is attached.
- Calls to the API that change data need the header `X-CSRF-Token`, with the value from `GET /api/v1/auth/csrf`.
- The login rate limit is 10 per minute per IP. Heavy automated runs can raise it with the environment variable `Eros__LoginRateLimitPerMinute=500`.
