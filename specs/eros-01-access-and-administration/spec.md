# EROS — Employee Requests & Orders System
## Software Requirements Specification — Part A: Access & Administration

| Item | Value |
|---|---|
| Document ID | SPEC-EROS-001-A |
| Version | 1.0 |
| Status | Ready for review |
| Date | 26 Oct 2026 |
| Product owner | Link Dev QC — Practice Project |
| Languages | English (LTR), Arabic (RTL) |
| Source | SPEC-EROS-001 v1.0 (`specs/employee-requests-portal/spec.md`) |
| User stories | US-001 – US-005, US-024 – US-026 (8) |

> **Part A of 3.** Related parts:
> - Part A — Access & Administration: `specs/eros-01-access-and-administration/spec.md`
> - Part B — Request Submission: `specs/eros-02-request-submission/spec.md`
> - Part C — Workflow, Tracking & Notifications: `specs/eros-03-workflow-and-tracking/spec.md`
>
> Section numbers and requirement IDs (BR, T, US, AC, SCR, MSG, NFR) are identical to the source spec; only the items relevant to this part are included.

---

## 1. Introduction

### 1.1 Purpose
EROS is an internal web portal where employees submit **leave requests**, **purchase orders** for equipment and supplies, and **HR document requests** (certificates and letters). Requests go through a role-based approval workflow; employees track their status, approvers act on them, and HR/Admin manage the organisation's master data.

**This part (A of 3)** covers access to the portal, the user's profile, balances and language, and the administration of master data (users, catalog items, public holidays).

### 1.2 Scope
In scope for this part:
- Authentication, session management and password change
- Profile and leave-balance display
- Administration: users, catalog items, public holidays
- Bilingual UI (English / Arabic with RTL)

Covered in other parts:
- Part B — Request Submission: leave, purchase-order and document requests, leave cancellation, order fulfilment, document completion
- Part C — Workflow, Tracking & Notifications: approvals, escalation, drafts, request lists and details, export, notifications, dashboard

Out of scope:
- Payroll integration, leave accrual by month, multi-currency, mobile native apps, SSO, real supplier integration, printing of documents (HR uploads a ready PDF).

### 1.3 Glossary

| Term | Definition |
|---|---|
| Owner | The employee who created the request |
| Approver | The user currently assigned to act on a pending request |
| Working day | Sunday–Thursday that is not a public holiday |
| Weekend | Friday and Saturday |
| Open request | A request in DRAFT, PENDING_MANAGER, PENDING_HR, PENDING_ADMIN or RETURNED |
| Final status | APPROVED, REJECTED, CANCELLED, ORDERED, DELIVERED, COMPLETED |
| Entitlement | Annual number of leave days granted for a leave type |
| Carry-over | Unused annual leave transferred from the previous year |
| EGP | Egyptian Pound — the only currency |
| VAT | Value-added tax, fixed at 14% |

### 1.4 Recommended technical stack
The spec is stack-agnostic; the reference implementation uses:
- Frontend: React 18 + TypeScript + Vite, i18next for localisation
- Backend: Node.js 20 + Express + TypeScript, REST JSON API under `/api/v1`
- Database: SQLite via Prisma (PostgreSQL-compatible schema)
- Auth: JWT in an httpOnly, SameSite=Strict cookie
- Email: development outbox (stored in DB, no real SMTP)
- Server time zone: Africa/Cairo

Default local URLs: UI `http://localhost:5173`, API `http://localhost:3000/api/v1`.

---

## 2. Users and Roles

### 2.1 Roles

| Role | Description |
|---|---|
| Employee | Any staff member. Submits and tracks own requests. |
| Manager | Employee who has direct reports. Approves direct reports' leave and order requests. |
| HR Officer | Approves leave at HR step, processes document requests, manages holidays. |
| Admin | Approves high-value orders, fulfils orders, manages users, catalog and system jobs. |

Every user (whatever the role) can also act as an Employee for their own requests. A user has exactly one role.

### 2.2 Permission matrix

| Capability | Employee | Manager | HR Officer | Admin |
|---|:-:|:-:|:-:|:-:|
| Submit / track own requests | ✔ | ✔ | ✔ | ✔ |
| Approve / reject / return at Manager step (direct reports + escalated) | – | ✔ | – | – |
| Approve / reject / return at HR step | – | – | ✔ | – |
| Approve / reject / return at Admin step | – | – | – | ✔ |
| Complete document requests (upload PDF) | – | – | ✔ | – |
| Mark order Ordered / Delivered | – | – | – | ✔ |
| View "All Requests" | – | – | ✔ (own department only) | ✔ (all) |
| Export requests to CSV | – | – | ✔ | ✔ |
| Manage public holidays | – | – | ✔ | ✔ |
| Manage users | – | – | – | ✔ |
| Manage catalog items | – | – | – | ✔ |
| Run escalation job manually | – | – | – | ✔ |

A user can **never** approve, reject or return their own request, even if the workflow would route it to them. Authorisation is enforced on the server; hiding a button is not sufficient.

---

## 3. Business Rules

### 3.2 Leave rules

| ID | Rule |
|---|---|
| BR-L01 | Leave types and yearly entitlement: **Annual** 21 working days; **Sick** 15 working days; **Unpaid** no balance. |
| BR-L02 | Annual leave carry-over from the previous year is at most 5 days. Carry-over is added to the entitlement on 1 January. |
| BR-L03 | Leave duration is counted in working days, inclusive of start and end date, excluding weekends (Fri, Sat) and public holidays. |
| BR-L04 | Available balance = Entitlement + Carry-over − Approved days − Pending days, where "Pending" covers PENDING_MANAGER and PENDING_HR requests of the same leave type in the same year. |

### 3.3 Order rules

| ID | Rule |
|---|---|
| BR-O01 | Only active catalog items can be ordered. Unit price is taken from the catalog at the moment of submission and frozen on the request. |

> Other business rules (BR-G, BR-L05 – BR-L13, BR-O02 – BR-O09, BR-D, BR-R) are specified in Parts B and C.

---

## 5. User Stories

Priorities: **Must**, **Should**, **Could**.

### EPIC A — Access & Profile

#### US-001 Sign in — Must
As an employee, I want to sign in with my email and password so that I can access my requests.

- AC-001-01: Given an active user, when valid email and password are entered and Sign in is clicked, then the user is redirected to the Dashboard.
- AC-001-02: Given wrong email or password, then MSG-01 is shown; the message must not reveal which of the two was wrong.
- AC-001-03: Given 5 consecutive failed attempts for the same account, then the account is locked for 15 minutes and MSG-02 is shown, even if the 6th attempt has the right password.
- AC-001-04: Given a successful sign-in, then the failed-attempt counter resets to 0.
- AC-001-05: Given a deactivated user, when valid credentials are entered, then MSG-03 is shown and no session is created.
- AC-001-06: Email is case-insensitive and trimmed; password is case-sensitive and not trimmed.
- AC-001-07: Both fields are required (MSG-04); Sign in button stays enabled and shows field errors on click.
- AC-001-08: The password field has a show/hide toggle; the password is never sent in the URL.
- AC-001-09: Given an unauthenticated user opening any protected URL, then they are redirected to Sign in and, after sign-in, returned to the originally requested URL.

#### US-002 Session and sign out — Must
As a user, I want my session to end safely so that nobody else can use it.

- AC-002-01: Given 30 minutes without any API activity, then the next action redirects to Sign in with MSG-26.
- AC-002-02: Given a signed-in user, when Sign out is clicked from the user menu, then the session cookie is cleared and Back in the browser does not show protected data.
- AC-002-03: Given a user signed in on two tabs, when they sign out on one, then the other tab redirects to Sign in on its next action.

#### US-003 Change password — Must
As a user, I want to change my password so that I can keep my account secure.

- AC-003-01: The form has Current password, New password, Confirm new password — all required.
- AC-003-02: New password policy: 8–64 characters, at least one upper-case letter, one lower-case letter, one digit and one special character (MSG-24). A live checklist shows each rule as met / not met.
- AC-003-03: New password must differ from the last 3 passwords (MSG-25).
- AC-003-04: Wrong current password shows "Current password is incorrect" and counts toward lockout (US-001 AC-03).
- AC-003-05: Confirm must match New password ("Passwords do not match").
- AC-003-06: On success, all other sessions of the user are invalidated and a success toast is shown.

#### US-004 View profile and balances — Must
As an employee, I want to see my profile and leave balances so that I can plan my leave.

- AC-004-01: Profile shows employee number, name (EN and AR), email, department, job title, manager name, hire date, role.
- AC-004-02: Balance cards show, per leave type for the current year: Entitlement, Carry-over (Annual only), Approved, Pending, Available (BR-L04). Unpaid shows "Used this year: X / 60".
- AC-004-03: Profile data is read-only for the employee.

#### US-005 Switch language — Must
As a user, I want to switch between English and Arabic so that I can use the portal in my preferred language.

- AC-005-01: A language toggle in the top bar switches EN ⇄ AR without losing unsaved form input.
- AC-005-02: Arabic switches the layout to RTL (`dir="rtl"`): sidebar on the right, directional icons mirrored, text right-aligned, numbers and request numbers remain LTR.
- AC-005-03: The choice is saved to the user's profile and applied on the next sign-in on any device.
- AC-005-04: All labels, messages, statuses, validation errors, emails and notifications are translated. Users' names are shown in the name field matching the UI language (fallback to EN name if AR is empty).
- AC-005-05: Digits are Western (0–9) in both languages; dates use `dd/MM/yyyy`; amounts use `EGP 1,234.56` in EN and `1,234.56 ج.م` in AR.

### EPIC H — Administration

#### US-024 Manage users — Must
As an Admin, I want to manage user accounts so that the organisation structure is correct.

- AC-024-01: User list with search (name, email, employee no), filters (role, department, status) and pagination.
- AC-024-02: Create user: Employee No (`EMP-` + 4 digits, unique), Name EN (required, 2–100), Name AR (optional, 2–100), Email (required, valid, unique — MSG-27), Department, Job title, Role, Manager (active users only; cannot be the user themself or create a cycle), Hire date (not in the future), Initial password (policy as US-003).
- AC-024-03: Edit any field except Employee No.
- AC-024-04: Deactivate a user: not allowed while the user is the current approver of any request (MSG-28). Deactivated users cannot sign in.
- AC-024-05: Unlock a locked account.
- AC-024-06: Import users from CSV (same columns as create form); the import validates all rows first and imports nothing if any row is invalid, showing a row-by-row error report.
- AC-024-07: Set annual entitlement and carry-over per user per year.

#### US-025 Manage catalog — Should
As an Admin, I want to maintain catalog items.

- AC-025-01: Fields: Code (unique, `XX-000` format), Name EN, Name AR, Category (IT, Office Supplies, Furniture), Unit price (0.01–100,000.00, 2 decimals), Max per order (1–10), Active.
- AC-025-02: Deactivated items disappear from the order item picker but remain on existing orders.
- AC-025-03: Price changes do not affect submitted orders (AC-011-11).

#### US-026 Manage public holidays — Must
As HR or Admin, I want to maintain public holidays so that leave durations are correct.

- AC-026-01: Fields: Date (unique), Name EN, Name AR.
- AC-026-02: Holidays in the past cannot be edited or deleted.
- AC-026-03: Adding a holiday does not recalculate already submitted requests.
- AC-026-04: Holidays falling on a weekend are allowed but have no effect on calculations.

---

## 6. Screens

### 6.1 Layout
- Top bar (64 px): logo "EROS" (left in LTR / right in RTL), language toggle "EN | عربي", notifications bell with badge, user menu (name, Profile, Change password, Sign out).
- Sidebar (240 px, collapsible to 64 px icons): menu entries depend on role.
- Content area max width 1200 px, 24 px padding.
- Below 1024 px wide the sidebar becomes a hamburger drawer; below 600 px tables become stacked cards.

### 6.2 Screen list

| ID | Screen | Route | Roles |
|---|---|---|---|
| SCR-01 | Sign in | `/login` | Public |
| SCR-10 | Users | `/admin/users` | Admin |
| SCR-11 | Catalog | `/admin/catalog` | Admin |
| SCR-12 | Holidays | `/admin/holidays` | HR, Admin |
| SCR-14 | Profile | `/profile` | All |
| SCR-15 | Change password | `/profile/password` | All |
| SCR-16 | Forbidden | `/403` | All |
| SCR-17 | Not found | `/404` (any unknown route) | All |

### 6.3 Sidebar menu per role

| Menu item | Employee | Manager | HR | Admin |
|---|:-:|:-:|:-:|:-:|
| Dashboard | ✔ | ✔ | ✔ | ✔ |
| My Requests | ✔ | ✔ | ✔ | ✔ |
| New Request ▸ Leave / Order / Document | ✔ | ✔ | ✔ | ✔ |
| Approvals (badge) | – | ✔ | ✔ | ✔ |
| All Requests | – | – | ✔ | ✔ |
| Admin ▸ Users / Catalog / Holidays / System jobs | – | – | Holidays only | ✔ |

### 6.4 Design tokens

| Token | Value |
|---|---|
| Primary | `#1F4E79` (hover `#173B5C`) |
| Secondary | `#E8EEF5` |
| Text primary / secondary | `#111827` / `#4B5563` |
| Border | `#D1D5DB` |
| Error | `#B91C1C` |
| Success | `#15803D` |
| Background page / card | `#F9FAFB` / `#FFFFFF` |
| Font EN / AR | Inter / Noto Kufi Arabic |
| Font sizes | H1 24/32 semibold, H2 20/28 semibold, body 14/20 regular, small 12/16 |
| Spacing grid | 8 px |
| Button | height 40 px, radius 6 px, padding 0 16 px, primary filled, secondary outlined |
| Input | height 40 px, radius 6 px, 1 px border, focus ring 2 px Primary |
| Card | radius 8 px, shadow `0 1px 3px rgba(0,0,0,.1)` |
| Breakpoints | desktop ≥ 1280, tablet 768–1279, mobile < 768 |

### 6.5 Form behaviour (all forms)
- Required fields are marked with `*` and an accessible "required" attribute.
- Field errors appear below the field in Error colour after blur or submit, and the first invalid field receives focus on submit.
- Submit buttons show a spinner and are disabled while the request is in flight (no double submit).
- Leaving a form with unsaved changes shows "You have unsaved changes. Leave anyway?".
- Success messages appear as toasts (top-end corner, 5 s, dismissible).

### 6.6 Automation hooks
Every interactive element and every key read-only value has a `data-testid` attribute in the form `{screen}-{element}`, for example `login-email`, `login-password`, `login-submit`, `leave-type`, `leave-start-date`, `leave-working-days`, `order-add-item`, `order-total`, `request-status-badge`, `requests-row-{requestNo}`, `approvals-approve-{requestNo}`, `bell-badge`. Test IDs are identical in EN and AR.

---

## 7. Field Validation Summary

Field rules for the Users, Catalog and Holidays forms are given in AC-024-02, AC-025-01 and AC-026-01.

All free-text inputs are trimmed; a value of only spaces is treated as empty. HTML/script input is stored as text and rendered escaped.

---

## 8. Message Catalog

| Code | English | Arabic |
|---|---|---|
| MSG-01 | Invalid email or password. | البريد الإلكتروني أو كلمة المرور غير صحيحة. |
| MSG-02 | Your account is locked. Try again in {minutes} minutes. | تم قفل حسابك. حاول مرة أخرى بعد {minutes} دقيقة. |
| MSG-03 | Your account is inactive. Contact your administrator. | حسابك غير مفعّل. تواصل مع مسؤول النظام. |
| MSG-04 | This field is required. | هذا الحقل مطلوب. |
| MSG-21 | You do not have permission to access this page. | ليس لديك صلاحية للوصول إلى هذه الصفحة. |
| MSG-24 | Password does not meet the password policy. | كلمة المرور لا تستوفي سياسة كلمات المرور. |
| MSG-25 | New password must differ from your last 3 passwords. | يجب أن تختلف كلمة المرور الجديدة عن آخر 3 كلمات مرور. |
| MSG-26 | Your session has expired. Please sign in again. | انتهت جلستك. يرجى تسجيل الدخول مرة أخرى. |
| MSG-27 | Email already exists. | البريد الإلكتروني مستخدم بالفعل. |
| MSG-28 | Cannot deactivate a user who has pending approvals. Reassign them first. | لا يمكن إلغاء تفعيل مستخدم لديه طلبات بانتظار اعتماده. يرجى إعادة إسنادها أولاً. |

---

## 9. API

### 9.1 Conventions
- Base path `/api/v1`; JSON in/out; dates `YYYY-MM-DD`, date-times ISO-8601 with offset.
- Auth via httpOnly cookie `eros_session`; state-changing calls require header `X-CSRF-Token` (value from `GET /auth/csrf`).
- Accept-Language `en` | `ar` selects the language of `message`.
- Error body:
```json
{ "code": "VALIDATION_ERROR", "message": "Localized summary", "details": [ { "field": "endDate", "code": "MSG-09", "message": "..." } ], "traceId": "..." }
```
- Status codes: 200, 201, 204, 400 (malformed), 401 (no/expired session), 403 (role/ownership), 404 (not found — also used instead of 403 when the caller must not learn the resource exists), 409 (stale version / duplicate), 413 (file too large), 415 (file type), 422 (business rule / invalid transition), 429 (rate limit).
- List endpoints: `page` (1-based), `pageSize` (10|25|50), `sort` (`field,asc|desc`); response `{ items, page, pageSize, total }`.

### 9.2 Endpoints

| Method | Path | Roles | Notes |
|---|---|---|---|
| POST | `/auth/login` | Public | `{email,password}`; rate limit 10/min/IP |
| POST | `/auth/logout` | Auth | |
| GET | `/auth/me` | Auth | user, role, language, permissions |
| GET | `/auth/csrf` | Auth | |
| POST | `/auth/change-password` | Auth | |
| GET | `/leave/balance` | Auth (own); HR/Admin (`userId`) | |
| GET/POST/PUT | `/catalog-items` | GET Auth; write Admin | |
| GET/POST/PUT | `/users` | Admin | |
| POST | `/users/{id}/deactivate` · `/activate` · `/unlock` | Admin | |
| POST | `/users/import` | Admin | CSV |
| GET/POST/PUT/DELETE | `/holidays` | GET Auth; write HR, Admin | |

### 9.3 Test-support endpoints (non-production only)
Available only when `NODE_ENV` is not `production`; they return 404 in production.

| Method | Path | Purpose |
|---|---|---|
| POST | `/dev/reset` | Wipe and re-seed the database (section 11) |
| POST | `/dev/clock` | `{ "now": "2026-11-01T09:00:00+02:00" }` sets the server clock; `{ "now": null }` restores real time |
| GET | `/dev/outbox` | Lists sent emails `{to, subject, body, language, sentAt}` |
| DELETE | `/dev/outbox` | Clears the outbox |

---

## 10. Data Model (logical)

| Entity | Key fields |
|---|---|
| User | id, employeeNo, nameEn, nameAr, email, passwordHash, role, departmentId, jobTitle, managerId, hireDate, status (ACTIVE/INACTIVE), language, failedAttempts, lockedUntil, passwordHistory[3] |
| Department | id, nameEn, nameAr |
| LeaveBalance | userId, year, leaveType, entitlement, carryOver |
| CatalogItem | id, code, nameEn, nameAr, category, unitPrice, maxPerOrder, active |
| Holiday | id, date, nameEn, nameAr |

Money is stored as integer piastres (1 EGP = 100) or DECIMAL(12,2) — never floating point.

---

## 11. Seed Data

All seed users have the password **`Test@1234`**. The organisation and data below are loaded by `POST /dev/reset`.

### 11.1 Departments
IT, HR, Sales, Management.

### 11.2 Users

| Employee No | Name EN | Name AR | Email | Role | Dept | Manager | Hire date | Status |
|---|---|---|---|---|---|---|---|---|
| EMP-0001 | Omar Hassan | عمر حسن | ceo@eros.test | Manager | Management | – | 2015-01-01 | Active |
| EMP-0002 | Karim Adel | كريم عادل | mgr.it@eros.test | Manager | IT | EMP-0001 | 2018-03-15 | Active |
| EMP-0003 | Laila Samir | ليلى سمير | mgr.sales@eros.test | Manager | Sales | EMP-0001 | 2019-06-01 | Active |
| EMP-0004 | Hana Fathy | هنا فتحي | hr@eros.test | HR Officer | HR | EMP-0001 | 2020-02-10 | Active |
| EMP-0005 | Tarek Nabil | طارق نبيل | hr2@eros.test | HR Officer | HR | EMP-0001 | 2021-05-05 | Active |
| EMP-0006 | Sara Mostafa | سارة مصطفى | admin@eros.test | Admin | IT | EMP-0002 | 2017-09-01 | Active |
| EMP-0007 | Youssef Ali | يوسف علي | emp1@eros.test | Employee | IT | EMP-0002 | 2022-04-01 | Active |
| EMP-0008 | Mona Ibrahim | منى إبراهيم | emp2@eros.test | Employee | IT | EMP-0002 | 2026-08-01 | Active |
| EMP-0009 | Ali Mahmoud | علي محمود | emp3@eros.test | Employee | Sales | EMP-0003 | 2023-01-15 | Active |
| EMP-0010 | Nour Khaled | — | emp.nomgr@eros.test | Employee | Sales | – | 2024-07-01 | Active |
| EMP-0011 | Ahmed Locked | أحمد مقفل | locked@eros.test | Employee | Sales | EMP-0003 | 2023-03-01 | Active, locked until reset |
| EMP-0012 | Rana Former | رنا سابقة | inactive@eros.test | Employee | IT | EMP-0002 | 2020-01-01 | Inactive |

### 11.3 Leave balances (2026)

| User | Annual entitlement | Carry-over | Annual approved | Annual pending | Annual available | Sick used |
|---|---|---|---|---|---|---|
| Youssef (EMP-0007) | 21 | 3 | 3 | 3 | 18 | 0 |
| Mona (EMP-0008) | 21 | 0 | 0 | 0 | 21 | 0 |
| Ali (EMP-0009) | 21 | 0 | 20 | 0 | 1 | 14 |
| All others | 21 | 0 | 0 | 0 | 21 | 0 |

### 11.4 Public holidays

| Date | Day | Name EN | Name AR |
|---|---|---|---|
| 2026-10-06 | Tue | Armed Forces Day | عيد القوات المسلحة |
| 2026-11-15 | Sun | Company Founding Day | يوم تأسيس الشركة |
| 2026-12-31 | Thu | Year-end Closing Day | يوم إغلاق نهاية العام |
| 2027-01-07 | Thu | Coptic Christmas | عيد الميلاد المجيد |
| 2027-01-25 | Mon | Revolution Day | عيد الثورة |
| 2027-01-29 | Fri | Weekend Holiday Sample | عطلة في نهاية الأسبوع |

### 11.5 Catalog items

| Code | Name EN | Name AR | Category | Unit price (EGP) | Max per order | Active |
|---|---|---|---|---|---|---|
| IT-001 | Laptop 14" | حاسب محمول 14 بوصة | IT | 32,000.00 | 1 | Yes |
| IT-002 | Monitor 27" | شاشة 27 بوصة | IT | 7,500.00 | 2 | Yes |
| IT-003 | Keyboard | لوحة مفاتيح | IT | 850.00 | 5 | Yes |
| IT-004 | Mouse | فأرة | IT | 450.00 | 5 | Yes |
| IT-005 | Headset | سماعة رأس | IT | 1,299.99 | 2 | Yes |
| OF-001 | A4 Paper box | صندوق ورق A4 | Office Supplies | 320.50 | 10 | Yes |
| OF-002 | Pens pack | علبة أقلام | Office Supplies | 75.25 | 10 | Yes |
| OF-003 | Stapler | دباسة | Office Supplies | 120.00 | 5 | **No** |
| FU-001 | Ergonomic chair | كرسي مريح | Furniture | 9,200.00 | 1 | Yes |

Reference calculations:
- FU-001 × 1 → Subtotal 9,200.00 · VAT 1,288.00 · Total 10,488.00 (needs Admin step)
- OF-001 × 1 + OF-002 × 1 → Subtotal 395.75 · VAT 55.41 · Total 451.16 (half-up rounding)
- IT-005 × 2 → Subtotal 2,599.98 · VAT 364.00 · Total 2,963.98
- IT-001 + FU-001 + IT-002 → Subtotal 48,700.00 · VAT 6,818.00 · Total 55,518.00 (blocked by BR-O05)

---

## 12. Non-Functional Requirements

| ID | Category | Requirement |
|---|---|---|
| NFR-02 | Usability | The system shall be user-friendly and fast. |
| NFR-03 | Security | Passwords hashed with bcrypt (cost ≥ 10). No secrets or passwords in logs or URLs. |
| NFR-04 | Security | Server-side authorisation on every endpoint, including object-level checks (a user cannot read or act on another user's request by changing the ID). |
| NFR-05 | Security | Output encoding for all user-supplied text (no stored or reflected XSS). Security headers: CSP, X-Content-Type-Options, X-Frame-Options DENY, Referrer-Policy. |
| NFR-07 | Accessibility | WCAG 2.1 AA: full keyboard operation, visible focus, labels for all inputs, errors linked with `aria-describedby`, contrast ≥ 4.5:1 for text, dialogs trap focus and close on Esc. |
| NFR-08 | Localisation | 100% of UI strings come from translation files; no hard-coded text. Layout must not break with Arabic strings up to 30% longer than English. |
| NFR-09 | Compatibility | Latest two versions of Chrome, Edge, Firefox; latest Safari. Resolutions 1366×768, 1920×1080, 768×1024, 375×812. |
| NFR-12 | Logging | Every API error response contains a `traceId` that also appears in the server log. |

---

## 13. Assumptions and Dependencies
- One currency (EGP), one country calendar, one time zone (Africa/Cairo).
- Leave entitlement is granted in full on 1 January (no monthly accrual, no pro-rating for new joiners).
- Email delivery is simulated through the outbox; no external SMTP.
- The organisation chart has no cycles (enforced in US-024).
