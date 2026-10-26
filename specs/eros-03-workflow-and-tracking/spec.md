# EROS — Employee Requests & Orders System
## Software Requirements Specification — Part C: Workflow, Tracking & Notifications

| Item | Value |
|---|---|
| Document ID | SPEC-EROS-001-C |
| Version | 1.0 |
| Status | Ready for review |
| Date | 26 Oct 2026 |
| Product owner | Link Dev QC — Practice Project |
| Languages | English (LTR), Arabic (RTL) |
| Source | SPEC-EROS-001 v1.0 (`specs/employee-requests-portal/spec.md`) |
| User stories | US-015 – US-023, US-027 (10) |

> **Part C of 3.** Related parts:
> - Part A — Access & Administration: `specs/eros-01-access-and-administration/spec.md`
> - Part B — Request Submission: `specs/eros-02-request-submission/spec.md`
> - Part C — Workflow, Tracking & Notifications: `specs/eros-03-workflow-and-tracking/spec.md`
>
> Section numbers and requirement IDs (BR, T, US, AC, SCR, MSG, NFR) are identical to the source spec; only the items relevant to this part are included.

---

## 1. Introduction

### 1.1 Purpose
EROS is an internal web portal where employees submit **leave requests**, **purchase orders** for equipment and supplies, and **HR document requests** (certificates and letters). Requests go through a role-based approval workflow; employees track their status, approvers act on them, and HR/Admin manage the organisation's master data.

**This part (C of 3)** covers what happens after a request is created: the approval workflow (approve, reject, return, bulk approve, auto-escalation, resubmission, drafts), request lists, details and export, notifications, and the role-based dashboard.

### 1.2 Scope
In scope for this part:
- Multi-step approval workflow (Manager → HR / Admin) with return, reject, cancel and auto-escalation
- Request lists with search, filter, sort, pagination and CSV export
- In-app and email notifications
- Dashboard per role

Covered in other parts:
- Part A — Access & Administration: sign-in, session, password, profile and balances, language, users, catalog and holidays administration
- Part B — Request Submission: leave, purchase-order and document forms and their rules, leave cancellation, order fulfilment, document completion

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

### 3.1 General request rules

| ID | Rule |
|---|---|
| BR-G01 | Request numbers are generated on first save as `{PREFIX}-{YYYY}-{NNNNN}`: `LV` (leave), `PO` (order), `DOC` (document). The sequence is per prefix per year and starts at 00001. Numbers are never reused, even if a draft is deleted. |
| BR-G02 | Only DRAFT requests can be deleted. Deletion is permanent. |
| BR-G03 | Only DRAFT and RETURNED requests can be edited, and only by the owner. |
| BR-G04 | Every status change, edit and comment is written to the request's audit timeline with actor, timestamp (server time), old status and new status. Audit entries cannot be edited or deleted. |
| BR-G05 | Each request carries a `version` number. An action sent with a stale version is refused with HTTP 409 and MSG-22. |
| BR-G06 | Reject and Return require a comment of at least 10 characters (MSG-19). Approve accepts an optional comment (max 500). |
| BR-G07 | Attachments: PDF, JPG, PNG only (validated by extension **and** content type); maximum 5 MB per file; maximum 3 files per request. |
| BR-G08 | The owner can cancel a request while it is PENDING_MANAGER, PENDING_HR, PENDING_ADMIN or RETURNED. Approved leave can be cancelled only before its start date (see BR-L10). Other final statuses cannot be cancelled. |

### 3.2 Leave rules

| ID | Rule |
|---|---|
| BR-L10 | An approved leave can be cancelled by the owner up to the day before its start date. |

### 3.3 Order rules

| ID | Rule |
|---|---|
| BR-O06 | Orders with total **more than EGP 10,000.00** require Admin approval after the Manager step. |

### 3.5 Routing rules

| ID | Rule |
|---|---|
| BR-R01 | Leave and Order requests go first to the owner's direct manager (PENDING_MANAGER). |
| BR-R02 | If the owner has the Manager role and has no manager (top of the organisation), the Manager step is skipped and the request goes to the HR step (leave) or Admin step (order). |
| BR-R03 | After Manager approval, leave goes to HR (PENDING_HR) when: type is Sick or Unpaid, **or** type is Annual and duration is more than 10 working days. Otherwise it becomes APPROVED. |
| BR-R04 | After Manager approval, an order goes to PENDING_ADMIN when BR-O06 applies; otherwise it becomes APPROVED. |
| BR-R05 | Document requests skip the Manager step and go directly to PENDING_HR. |
| BR-R06 | Any HR Officer can act on PENDING_HR requests; any Admin can act on PENDING_ADMIN requests — except on their own requests. |
| BR-R07 | A RETURNED request resubmitted by the owner restarts the workflow from the first step for its type. |
| BR-R08 | Escalation: a request that has been PENDING_MANAGER for more than **3 working days** is reassigned to the manager's manager; if there is none, to the HR step. The original manager loses the ability to act. Escalation happens at most once per submission. The job runs daily at 01:00 server time and can be triggered by Admin. |

> Other leave, order and document rules are specified in Part B.

---

## 4. Request Lifecycle

### 4.1 Statuses

| Status | Label EN | Label AR | Badge colour |
|---|---|---|---|
| DRAFT | Draft | مسودة | Grey `#6B7280` |
| PENDING_MANAGER | Pending Manager | بانتظار المدير | Amber `#B45309` |
| PENDING_HR | Pending HR | بانتظار الموارد البشرية | Amber `#B45309` |
| PENDING_ADMIN | Pending Admin | بانتظار المسؤول | Amber `#B45309` |
| RETURNED | Returned | مُعاد للتعديل | Purple `#7C3AED` |
| APPROVED | Approved | معتمد | Green `#15803D` |
| REJECTED | Rejected | مرفوض | Red `#B91C1C` |
| CANCELLED | Cancelled | ملغى | Grey `#6B7280` |
| ORDERED | Ordered | تم الطلب | Blue `#1D4ED8` |
| DELIVERED | Delivered | تم التسليم | Green `#15803D` |
| COMPLETED | Completed | مكتمل | Green `#15803D` |

Every badge shows text + icon; status is never communicated by colour alone.

### 4.2 Transitions

| # | From | Action | Actor | To |
|---|---|---|---|---|
| T01 | (new) | Save draft | Owner | DRAFT |
| T02 | DRAFT | Submit | Owner | First step per BR-R01/R02/R05 |
| T03 | DRAFT | Delete | Owner | (removed) |
| T04 | PENDING_MANAGER | Approve | Assigned manager | PENDING_HR / PENDING_ADMIN / APPROVED (BR-R03/R04) |
| T05 | PENDING_HR | Approve (leave) | HR Officer | APPROVED |
| T06 | PENDING_HR | Complete (document) | HR Officer | COMPLETED |
| T07 | PENDING_ADMIN | Approve | Admin | APPROVED |
| T08 | PENDING_* | Reject | Current approver | REJECTED |
| T09 | PENDING_* | Return | Current approver | RETURNED |
| T10 | RETURNED | Edit + Resubmit | Owner | First step (BR-R07) |
| T11 | PENDING_* / RETURNED | Cancel | Owner | CANCELLED |
| T12 | APPROVED (leave) | Cancel | Owner (before start date) | CANCELLED |
| T13 | APPROVED (order) | Mark ordered | Admin | ORDERED |
| T14 | ORDERED | Mark delivered | Admin | DELIVERED |
| T15 | PENDING_MANAGER | Escalate | System / Admin job | PENDING_MANAGER (new approver) or PENDING_HR |

Any transition not listed is invalid and returns HTTP 422 with code `INVALID_TRANSITION`.

---

## 5. User Stories

Priorities: **Must**, **Should**, **Could**.

### EPIC E — Workflow

#### US-015 Approvals inbox — Must
As an approver, I want to see and act on requests waiting for me.

- AC-015-01: The Approvals inbox lists only requests where the signed-in user is the current approver (Manager: direct reports + escalated; HR: all PENDING_HR; Admin: all PENDING_ADMIN), excluding their own requests.
- AC-015-02: Columns: Request No, Employee, Type, Summary, Submitted on, Waiting (working days), Actions.
- AC-015-03: Approve, Reject and Return are available from the list and from the details page. Reject and Return open a dialog requiring a comment (BR-G06).
- AC-015-04: Given another approver already acted on the request, when the user acts on the stale page, then MSG-22 is shown and the list refreshes.
- AC-015-05: The menu item shows a count badge of waiting requests.

#### US-016 Bulk approve leave — Should
As a manager, I want to approve several leave requests at once.

- AC-016-01: Leave rows in the inbox have checkboxes and a "Select all on page" checkbox.
- AC-016-02: "Approve selected" approves 1–20 requests (MSG-23 when more than 20).
- AC-016-03: Each request is processed independently; a summary dialog lists succeeded and failed request numbers with the reason per failure.
- AC-016-04: Bulk reject and bulk return are not available.

#### US-017 Auto-escalation — Should
As HR, I want stuck requests escalated so that employees are not blocked by an unresponsive manager.

- AC-017-01: A request PENDING_MANAGER for more than 3 days is escalated per BR-R08. The manager should respond promptly.
- AC-017-02: The new approver, the original manager and the owner are notified.
- AC-017-03: The timeline shows "Escalated from {old} to {new} by System".
- AC-017-04: Admin can run the job from Admin → System jobs; the result shows the number of escalated requests.

#### US-018 Resubmit returned request — Must
As an employee, I want to fix and resubmit a returned request.

- AC-018-01: A RETURNED request shows the approver's comment in a highlighted banner at the top of the details page.
- AC-018-02: The owner can edit all fields (same validations as creation) and Resubmit; the workflow restarts (BR-R07).
- AC-018-03: The request number stays the same.

#### US-019 Drafts — Should
As an employee, I want to save an incomplete request as a draft.

- AC-019-01: "Save as draft" only requires the request type; other validations run on Submit.
- AC-019-02: Drafts appear in My Requests with status Draft and can be edited, submitted or deleted (with a confirm dialog).
- AC-019-03: Drafts are never visible to approvers, HR or Admin lists.

### EPIC F — Lists and Details

#### US-020 My Requests list — Must
As an employee, I want to find my requests quickly.

- AC-020-01: Columns: Request No, Type, Summary, Submitted on, Status, Current approver, Actions.
- AC-020-02: Search by request number (exact or partial, case-insensitive).
- AC-020-03: Filters: Type (multi-select), Status (multi-select), Submitted date from/to (from ≤ to, else "From date must be before To date"). Filters combine with AND.
- AC-020-04: Sort by Request No, Submitted on, Status; default Submitted on descending; drafts (no submitted date) last.
- AC-020-05: Pagination with page sizes 10 (default), 25, 50; shows "Showing 11–20 of 47".
- AC-020-06: Filters, sort and page are kept in the URL query string so the view can be bookmarked and survives refresh.
- AC-020-07: An empty result shows "No requests match your filters" with a Clear filters button.

#### US-021 All Requests and export — Must
As HR or Admin, I want to see and export all requests across the organisation.

- AC-021-01: HR and Admin see non-draft requests of all employees in all departments.
- AC-021-02: Additional filters: Department, Employee (search by name or employee number).
- AC-021-03: "Export CSV" exports the current filtered result (max 5,000 rows; above that show "Narrow your filters to export at most 5,000 rows").
- AC-021-04: CSV columns: Request No, Type, Employee No, Employee Name, Department, Status, Submitted On, Final Decision On, Days (leave) or Total EGP (order). UTF-8 with BOM so Arabic opens correctly in Excel.
- AC-021-05: Cell values starting with `=`, `+`, `-`, `@` are prefixed with `'` to prevent formula injection.

#### US-022 Request details and timeline — Must
As a user, I want to see full details of a request and its history.

- AC-022-01: Header shows request number, type, status badge, owner, created and submitted dates.
- AC-022-02: Body shows all fields of the request type, attachments (download links), and for orders the line-item table with totals.
- AC-022-03: The timeline lists every audit entry in chronological order: action, actor, date-time (`dd/MM/yyyy HH:mm`), comment.
- AC-022-04: Only the actions allowed for the current user and status are shown (section 4.2).
- AC-022-05: A user who is not the owner, a past or current approver, HR (for leave/documents) or Admin gets the 403 page (MSG-21) — including when opening the URL directly or calling the API.

### EPIC G — Notifications

#### US-023 Notifications — Must
As a user, I want to be notified about requests that concern me.

- AC-023-01: Events and recipients:

| Event | Recipient(s) | In-app | Email |
|---|---|:-:|:-:|
| Submitted / resubmitted | First approver | ✔ | ✔ |
| Approved at intermediate step | Owner, next approver | ✔ | ✔ |
| Final approval | Owner | ✔ | ✔ |
| Rejected | Owner | ✔ | ✔ |
| Returned | Owner | ✔ | ✔ |
| Cancelled | Current approver (if any) | ✔ | – |
| Escalated | New approver, previous manager, owner | ✔ | ✔ |
| Document completed | Owner | ✔ | ✔ |
| Order ordered / delivered | Owner | ✔ | ✔ |

- AC-023-02: The bell icon shows the unread count; counts above 9 show "9+".
- AC-023-03: The bell panel lists the latest 20 notifications, newest first; clicking one marks it read and opens the request.
- AC-023-04: "Mark all as read" clears the badge.
- AC-023-05: Emails are written in the recipient's preferred language, with the subject `[EROS] {RequestNo} – {Event}`.

### EPIC I — Dashboard

#### US-027 Dashboard — Should
As a user, I want a home page summarising what needs my attention.

- AC-027-01: All users: counts of own requests by status group (Open, Approved, Rejected/Cancelled) for the current year; leave balance cards; "New request" quick buttons for the 3 types; the 5 latest own requests.
- AC-027-02: Manager / HR / Admin additionally see "Waiting for my approval" count and the 5 oldest items of their inbox.
- AC-027-03: Clicking a count opens the corresponding pre-filtered list.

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
| SCR-02 | Dashboard | `/` | All |
| SCR-03 | My Requests | `/requests` | All |
| SCR-07 | Request Details | `/requests/{id}` | Per AC-022-05 |
| SCR-08 | Approvals Inbox | `/approvals` | Manager, HR, Admin |
| SCR-09 | All Requests | `/all-requests` | HR, Admin |
| SCR-13 | System jobs | `/admin/jobs` | Admin |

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

Request forms (SCR-04 – SCR-06) and their field rules are specified in Part B; the same rules apply when a draft or a returned request is edited (AC-018-02, AC-019-01).

All free-text inputs are trimmed; a value of only spaces is treated as empty. HTML/script input is stored as text and rendered escaped.

---

## 8. Message Catalog

| Code | English | Arabic |
|---|---|---|
| MSG-04 | This field is required. | هذا الحقل مطلوب. |
| MSG-19 | A comment of at least 10 characters is required. | يلزم إدخال تعليق لا يقل عن 10 أحرف. |
| MSG-20 | Request submitted successfully. Request number: {no}. | تم تقديم الطلب بنجاح. رقم الطلب: {no}. |
| MSG-21 | You do not have permission to access this page. | ليس لديك صلاحية للوصول إلى هذه الصفحة. |
| MSG-22 | This request was updated by another user. Refresh and try again. | تم تحديث هذا الطلب بواسطة مستخدم آخر. يرجى التحديث والمحاولة مرة أخرى. |
| MSG-23 | You can select at most 20 requests. | يمكنك تحديد 20 طلبًا كحد أقصى. |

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
| GET | `/requests` | Auth | `scope=mine|approvals|all`, `type`, `status`, `from`, `to`, `q`, `department`, `employee` |
| GET | `/requests/{id}` | Per AC-022-05 | |
| PUT | `/requests/{id}` | Owner | DRAFT / RETURNED only; body includes `version` |
| DELETE | `/requests/{id}` | Owner | DRAFT only |
| POST | `/requests/{id}/submit` | Owner | |
| POST | `/requests/{id}/approve` | Current approver | `{version, comment?}` |
| POST | `/requests/{id}/reject` | Current approver | `{version, comment}` |
| POST | `/requests/{id}/return` | Current approver | `{version, comment}` |
| POST | `/requests/bulk-approve` | Manager | `{items:[{id,version}]}` max 20 |
| GET | `/requests/export.csv` | HR, Admin | same filters as list |
| GET | `/attachments/{id}` | As request details | `Content-Disposition: attachment` |
| GET | `/notifications` | Auth | latest 20 + `unreadCount` |
| POST | `/notifications/{id}/read` · `/notifications/read-all` | Auth | |
| POST | `/admin/jobs/escalation/run` | Admin | `{escalated: n}` |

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
| Request | id, requestNo, type, ownerId, status, currentApproverId, currentStep, version, submittedAt, finalDecisionAt, escalated (bool), createdAt, updatedAt |
| Attachment | id, requestId, fileName, contentType, sizeBytes, storagePath, uploadedBy, uploadedAt |
| AuditEntry | id, requestId, action, actorId, fromStatus, toStatus, comment, createdAt |
| Notification | id, userId, requestId, event, read, createdAt |
| EmailOutbox | id, to, subject, body, language, sentAt |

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

### 11.6 Requests (reference date: Mon 26 Oct 2026)

| Request No | Owner | Type | Details | Status | Current approver |
|---|---|---|---|---|---|
| LV-2026-00001 | Youssef | Annual | 14–16 Sep 2026, 3 days | APPROVED | – |
| LV-2026-00002 | Youssef | Annual | 16–18 Nov 2026, 3 days | PENDING_MANAGER | Karim |
| LV-2026-00003 | Ali | Sick | 12 Oct 2026, 1 day | REJECTED | – |
| LV-2026-00004 | Mona | Annual | 9–10 Nov 2026, 2 days | RETURNED ("Please pick dates after the release") | – |
| LV-2026-00005 | Youssef | Annual | 1 Dec 2026, half day | DRAFT | – |
| PO-2026-00001 | Youssef | Order | FU-001 × 1, total 10,488.00 | PENDING_ADMIN | Admin pool |
| PO-2026-00002 | Ali | Order | IT-003 × 1 + IT-004 × 1, total 1,482.00 | DELIVERED | – |
| PO-2026-00003 | Youssef | Order | IT-005 × 2, total 2,963.98, submitted Tue 20 Oct 2026 | PENDING_MANAGER | Karim (escalation candidate) |
| DOC-2026-00001 | Mona | Document | Experience Letter, EN | PENDING_HR | HR pool |
| DOC-2026-00002 | Youssef | Document | Salary Certificate, AR | COMPLETED | – |

---

## 12. Non-Functional Requirements

| ID | Category | Requirement |
|---|---|---|
| NFR-01 | Performance | `GET /requests` p95 < 800 ms with 10,000 requests in the database; page first render < 3 s on a 10 Mbps connection. |
| NFR-02 | Usability | The system shall be user-friendly and fast. |
| NFR-04 | Security | Server-side authorisation on every endpoint, including object-level checks (a user cannot read or act on another user's request by changing the ID). |
| NFR-05 | Security | Output encoding for all user-supplied text (no stored or reflected XSS). Security headers: CSP, X-Content-Type-Options, X-Frame-Options DENY, Referrer-Policy. |
| NFR-07 | Accessibility | WCAG 2.1 AA: full keyboard operation, visible focus, labels for all inputs, errors linked with `aria-describedby`, contrast ≥ 4.5:1 for text, dialogs trap focus and close on Esc. |
| NFR-08 | Localisation | 100% of UI strings come from translation files; no hard-coded text. Layout must not break with Arabic strings up to 30% longer than English. |
| NFR-09 | Compatibility | Latest two versions of Chrome, Edge, Firefox; latest Safari. Resolutions 1366×768, 1920×1080, 768×1024, 375×812. |
| NFR-10 | Reliability | Status transitions are atomic: a failure mid-transition leaves the request in its previous status with no partial audit/notification. |
| NFR-11 | Auditability | Audit entries are retained for 5 years and cannot be modified through UI or API. |
| NFR-12 | Logging | Every API error response contains a `traceId` that also appears in the server log. |

---

## 13. Assumptions and Dependencies
- One currency (EGP), one country calendar, one time zone (Africa/Cairo).
- Leave entitlement is granted in full on 1 January (no monthly accrual, no pro-rating for new joiners).
- Email delivery is simulated through the outbox; no external SMTP.
- The organisation chart has no cycles (enforced in US-024).
