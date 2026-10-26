# EROS — Employee Requests & Orders System
## Software Requirements Specification

| Item | Value |
|---|---|
| Document ID | SPEC-EROS-001 |
| Version | 1.0 |
| Status | Ready for review |
| Date | 26 Oct 2026 |
| Product owner | Link Dev QC — Practice Project |
| Languages | English (LTR), Arabic (RTL) |

---

## 1. Introduction

### 1.1 Purpose
EROS is an internal web portal where employees submit **leave requests**, **purchase orders** for equipment and supplies, and **HR document requests** (certificates and letters). Requests go through a role-based approval workflow; employees track their status, approvers act on them, and HR/Admin manage the organisation's master data.

### 1.2 Scope
In scope:
- Authentication, session management and password change
- Three request types: Leave, Purchase Order, Document
- Multi-step approval workflow (Manager → HR / Admin) with return, reject, cancel and auto-escalation
- Leave balance calculation (working days, weekends, public holidays)
- Order pricing (VAT, thresholds, limits)
- Request lists with search, filter, sort, pagination and CSV export
- In-app and email notifications
- Administration: users, catalog items, public holidays
- Dashboard per role
- Bilingual UI (English / Arabic with RTL)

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
| BR-L01 | Leave types and yearly entitlement: **Annual** 21 working days; **Sick** 15 working days; **Unpaid** no balance. |
| BR-L02 | Annual leave carry-over from the previous year is at most 5 days. Carry-over is added to the entitlement on 1 January. |
| BR-L03 | Leave duration is counted in working days, inclusive of start and end date, excluding weekends (Fri, Sat) and public holidays. |
| BR-L04 | Available balance = Entitlement + Carry-over − Approved days − Pending days, where "Pending" covers PENDING_MANAGER and PENDING_HR requests of the same leave type in the same year. |
| BR-L05 | Annual leave longer than 2 working days must start at least **3 working days** after the submission date. |
| BR-L06 | Annual and Unpaid leave cannot start in the past. Sick leave can start up to 7 calendar days in the past (MSG-07). |
| BR-L07 | Sick leave longer than 1 working day requires at least one attachment (medical report) (MSG-08). |
| BR-L08 | Unpaid leave: maximum 30 working days per request (MSG-29) and 60 working days per calendar year. A reason of at least 10 characters is required. |
| BR-L09 | A leave request cannot span two calendar years (MSG-09). The period must contain at least one working day (MSG-10). |
| BR-L10 | An approved leave can be cancelled by the owner up to the day before its start date. |
| BR-L11 | A leave request cannot overlap any other leave request of the same owner that is PENDING_MANAGER, PENDING_HR or APPROVED. |
| BR-L12 | Half-day leave (0.5 day) is allowed only for Annual leave where start date = end date and that date is a working day (MSG-30). |
| BR-L13 | Requested days must not exceed available balance for Annual and Sick leave (MSG-05). |

### 3.3 Order rules

| ID | Rule |
|---|---|
| BR-O01 | Only active catalog items can be ordered. Unit price is taken from the catalog at the moment of submission and frozen on the request. |
| BR-O02 | An order has 1 to 10 line items (MSG-32). The same catalog item cannot appear on two lines (MSG-33). |
| BR-O03 | Quantity per line is an integer between 1 and the item's `maxPerOrder` (MSG-13). |
| BR-O04 | Line total = unit price × quantity. Subtotal = sum of line totals. VAT = 14% of subtotal, rounded **half-up** to 2 decimals. Total = Subtotal + VAT. |
| BR-O05 | Order total (incl. VAT) cannot exceed EGP 50,000.00 (MSG-14). |
| BR-O06 | Orders with total **more than EGP 10,000.00** require Admin approval after the Manager step. |
| BR-O07 | Orders with total more than EGP 5,000.00 require a justification of at least 20 characters (MSG-15). |
| BR-O08 | Needed-by date must be at least 5 working days after the submission date (MSG-16). |
| BR-O09 | Delivery location is one of: Cairo HQ, Alexandria Branch, Remote (home address). For Remote, a home address of 10–200 characters is required. |

### 3.4 Document rules

| ID | Rule |
|---|---|
| BR-D01 | Document types: Salary Certificate, Experience Letter, Embassy Letter. |
| BR-D02 | Salary Certificate is available only to employees with at least 3 full months of service on the submission date (MSG-18). |
| BR-D03 | Embassy Letter requires "Addressed To" (max 100 characters). |
| BR-D04 | An employee can have at most 3 open document requests at a time (MSG-17). |
| BR-D05 | HR completes a document request by uploading exactly one PDF (max 5 MB). The owner can then download it from the request details page. |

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

### EPIC B — Leave

#### US-006 Submit annual leave — Must
As an employee, I want to request annual leave so that my manager can approve my time off.

- AC-006-01: Given the New Leave form with type Annual, when start and end dates are picked, then the working-day count and current available balance are shown live.
- AC-006-02: Weekends and public holidays inside the period are not counted (BR-L03); the form lists excluded holidays by name.
- AC-006-03: Given requested days > available balance, then Submit is refused with MSG-05.
- AC-006-04: Given leave longer than 2 days, when the start date is less than 3 calendar days after today, then MSG-06 is shown.
- AC-006-05: Given start = end on a working day, then the "Half day" checkbox is enabled; when checked the duration is 0.5.
- AC-006-06: Given the period overlaps an existing pending or approved leave of the same employee, then an appropriate error is shown.
- AC-006-07: Given valid data, when Submit is clicked, then the request is created in PENDING_MANAGER, MSG-20 is shown with the request number, and the available balance is reduced by the pending days.
- AC-006-08: Given annual leave of more than 10 working days approved by the manager, then the request moves to PENDING_HR.
- AC-006-09: Optional contact phone must match Egyptian mobile format `01[0125]XXXXXXXX` (11 digits) — "Enter a valid mobile number".

#### US-007 Submit sick leave — Must
As an employee, I want to request sick leave, including after the fact, so that my absence is recorded.

- AC-007-01: Start date may be up to 7 calendar days in the past; 8 or more days in the past shows MSG-07.
- AC-007-02: Sick leave of more than 1 working day requires a medical report attachment (MSG-08). The employee can attach up to 5 files.
- AC-007-03: Sick leave always goes to PENDING_HR after the Manager approves.
- AC-007-04: Sick balance is checked as in AC-006-03.

#### US-008 Submit unpaid leave — Should
As an employee, I want to request unpaid leave when my balance is exhausted.

- AC-008-01: Reason is required with at least 10 characters.
- AC-008-02: More than 30 working days in one request shows MSG-29.
- AC-008-03: If approved + pending unpaid days this year + requested days > 60, show "Unpaid leave limit of 60 days per year exceeded".
- AC-008-04: Unpaid leave always goes to PENDING_HR after the Manager approves.

#### US-010 Cancel leave — Must
As an employee, I want to cancel a leave I no longer need.

- AC-010-01: Given a leave in PENDING_MANAGER, PENDING_HR or RETURNED, when the owner clicks Cancel and confirms the dialog, then status becomes CANCELLED and the current approver is notified.
- AC-010-02: Given an APPROVED leave whose start date is after today, then the owner can cancel it.
- AC-010-03: Given an APPROVED leave whose start date is today or in the past, then the Cancel action is not shown and the API returns 422.
- AC-010-04: The cancellation is recorded in the timeline with an optional reason (max 250 characters).

### EPIC C — Orders

#### US-011 Create purchase order — Must
As an employee, I want to order equipment and supplies from the catalog so that I have what I need to work.

- AC-011-01: The item picker lists only active catalog items, searchable by code or name (min 2 characters).
- AC-011-02: Selecting an item fills the unit price (read-only); quantity defaults to 1; line total updates live.
- AC-011-03: Subtotal, VAT 14% and Total are recalculated live after every change (BR-O04). Example: Paper box 320.50 + Pens pack 75.25 → Subtotal 395.75, VAT 55.41, Total 451.16.
- AC-011-04: "Add item" is disabled when 10 lines exist. Adding an item already present shows MSG-33.
- AC-011-05: Quantity outside 1..maxPerOrder or non-integer shows MSG-13.
- AC-011-06: Total over EGP 50,000.00 blocks submission (MSG-14).
- AC-011-07: Total over EGP 5,000.00 makes Justification required (MSG-15).
- AC-011-08: Needed-by date earlier than 5 working days from today shows MSG-16.
- AC-011-09: Selecting "Remote" as delivery location shows a required Home address field (10–200 characters).
- AC-011-10: Given a total of EGP 10,000.00 or more, when the manager approves, then the order moves to PENDING_ADMIN; otherwise it becomes APPROVED.
- AC-011-11: If a catalog price changes after submission, the order keeps the price frozen at submission time.

#### US-012 Fulfil order — Should
As an Admin, I want to record ordering and delivery so that employees know when their items arrive.

- AC-012-01: On an APPROVED order, Admin sees "Mark as ordered" with a required supplier reference (max 50 characters) → ORDERED.
- AC-012-02: On an ORDERED order, Admin sees "Mark as delivered" with a required delivery date not in the future → DELIVERED.
- AC-012-03: The owner is notified on each change.

### EPIC D — Documents

#### US-013 Request HR document — Must
As an employee, I want to request an HR document so that I can use it for official purposes.

- AC-013-01: Fields: Document type (required), Language EN/AR (required), Addressed To (required only for Embassy Letter, max 100), Purpose (optional, max 250), Number of copies (1–3, default 1), "Include salary breakdown" (visible only for Salary Certificate).
- AC-013-02: Salary Certificate for an employee with less than 3 months of service shows MSG-18.
- AC-013-03: A 4th open document request shows MSG-17.
- AC-013-04: On submit the request goes directly to PENDING_HR.

#### US-014 Complete document request — Must
As an HR Officer, I want to upload the issued document so that the employee can download it.

- AC-014-01: On a PENDING_HR document request, HR sees "Complete" which requires exactly one PDF up to 5 MB.
- AC-014-02: After completion the status is COMPLETED and the owner gets a notification with a link to the request.
- AC-014-03: Only the owner, HR and Admin can download the issued document; any other user gets 403.
- AC-014-04: HR can also Reject or Return with a comment (BR-G06).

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
| SCR-01 | Sign in | `/login` | Public |
| SCR-02 | Dashboard | `/` | All |
| SCR-03 | My Requests | `/requests` | All |
| SCR-04 | New / Edit Leave | `/requests/leave/new`, `/requests/{id}/edit` | All |
| SCR-05 | New / Edit Order | `/requests/order/new`, `/requests/{id}/edit` | All |
| SCR-06 | New / Edit Document | `/requests/document/new`, `/requests/{id}/edit` | All |
| SCR-07 | Request Details | `/requests/{id}` | Per AC-022-05 |
| SCR-08 | Approvals Inbox | `/approvals` | Manager, HR, Admin |
| SCR-09 | All Requests | `/all-requests` | HR, Admin |
| SCR-10 | Users | `/admin/users` | Admin |
| SCR-11 | Catalog | `/admin/catalog` | Admin |
| SCR-12 | Holidays | `/admin/holidays` | HR, Admin |
| SCR-13 | System jobs | `/admin/jobs` | Admin |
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

### 7.1 Leave form (SCR-04)

| Field | Type | Required | Rules |
|---|---|---|---|
| Leave type | Dropdown | Yes | Annual, Sick, Unpaid |
| Start date | Date picker | Yes | BR-L06, BR-L09 |
| End date | Date picker | Yes | ≥ Start date ("End date must be on or after start date"), BR-L09 |
| Half day | Checkbox | No | BR-L12 |
| Working days | Read-only | – | BR-L03 |
| Available balance | Read-only | – | BR-L04; hidden for Unpaid |
| Reason | Textarea | Unpaid only | 0–500 chars (Unpaid 10–500), live counter |
| Contact phone | Text | No | `^01[0125][0-9]{8}$` |
| Attachments | File | Sick > 1 day | BR-G07 |

### 7.2 Order form (SCR-05)

| Field | Type | Required | Rules |
|---|---|---|---|
| Line items | Table | Yes | BR-O02 |
| Item | Searchable dropdown | Yes | Active items, BR-O01 |
| Quantity | Integer | Yes | BR-O03 |
| Unit price / Line total | Read-only | – | BR-O04 |
| Subtotal / VAT / Total | Read-only | – | BR-O04, BR-O05 |
| Delivery location | Dropdown | Yes | BR-O09 |
| Home address | Textarea | Remote only | 10–200 chars |
| Needed-by date | Date | Yes | BR-O08 |
| Justification | Textarea | Total > 5,000 | 20–1,000 chars (when required), else 0–1,000 |
| Attachments | File | No | BR-G07 (e.g., quotation) |

### 7.3 Document form (SCR-06)

| Field | Type | Required | Rules |
|---|---|---|---|
| Document type | Dropdown | Yes | BR-D01, BR-D02 |
| Language | Radio EN / AR | Yes | – |
| Addressed To | Text | Embassy Letter | max 100 |
| Purpose | Textarea | No | max 250 |
| Number of copies | Number | Yes | 1–3, default 1 |
| Include salary breakdown | Checkbox | No | Salary Certificate only |

All free-text inputs are trimmed; a value of only spaces is treated as empty. HTML/script input is stored as text and rendered escaped.

---

## 8. Message Catalog

| Code | English | Arabic |
|---|---|---|
| MSG-01 | Invalid email or password. | البريد الإلكتروني أو كلمة المرور غير صحيحة. |
| MSG-02 | Your account is locked. Try again in {minutes} minutes. | تم قفل حسابك. حاول مرة أخرى بعد {minutes} دقيقة. |
| MSG-03 | Your account is inactive. Contact your administrator. | حسابك غير مفعّل. تواصل مع مسؤول النظام. |
| MSG-04 | This field is required. | هذا الحقل مطلوب. |
| MSG-05 | Insufficient {leaveType} balance. Available: {available} days. | رصيد {leaveType} غير كافٍ. المتاح: {available} يوم. |
| MSG-06 | Annual leave longer than 2 days must be requested at least 3 days in advance. | يجب تقديم طلب الإجازة السنوية التي تزيد عن يومين قبل 3 أيام على الأقل. |
| MSG-07 | Sick leave cannot start more than 7 days in the past. | لا يمكن أن تبدأ الإجازة المرضية قبل أكثر من 7 أيام. |
| MSG-08 | A medical report is required for sick leave longer than 1 day. | يلزم إرفاق تقرير طبي للإجازة المرضية التي تزيد عن يوم واحد. |
| MSG-09 | Leave cannot span two calendar years. Submit separate requests. | لا يمكن أن تمتد الإجازة عبر سنتين ميلاديتين. يرجى تقديم طلبين منفصلين. |
| MSG-10 | The selected period contains no working days. | الفترة المحددة لا تحتوي على أيام عمل. |
| MSG-11 | File type not allowed. Allowed: PDF, JPG, PNG. | نوع الملف غير مسموح. المسموح: PDF، JPG، PNG. |
| MSG-12 | File exceeds the maximum size of 5 MB. | حجم الملف يتجاوز الحد الأقصى 5 ميجابايت. |
| MSG-13 | Quantity must be between 1 and {max}. | يجب أن تكون الكمية بين 1 و{max}. |
| MSG-14 | Order total cannot exceed EGP 50,000.00. | لا يمكن أن يتجاوز إجمالي الطلب 50,000.00 ج.م. |
| MSG-15 | Justification is required for orders above EGP 5,000.00 (minimum 20 characters). | المبرر مطلوب للطلبات التي تتجاوز 5,000.00 ج.م (20 حرفًا على الأقل). |
| MSG-16 | Needed-by date must be at least 5 working days from today. | يجب أن يكون تاريخ الاحتياج بعد 5 أيام عمل على الأقل من اليوم. |
| MSG-17 | You can have at most 3 open document requests. | لا يمكن أن يكون لديك أكثر من 3 طلبات مستندات مفتوحة. |
| MSG-18 | Salary certificates are available after 3 months of service. | شهادة الراتب متاحة بعد 3 أشهر من الخدمة. |
| MSG-19 | A comment of at least 10 characters is required. | يلزم إدخال تعليق لا يقل عن 10 أحرف. |
| MSG-20 | Request submitted successfully. Request number: {no}. | تم تقديم الطلب بنجاح. رقم الطلب: {no}. |
| MSG-21 | You do not have permission to access this page. | ليس لديك صلاحية للوصول إلى هذه الصفحة. |
| MSG-22 | This request was updated by another user. Refresh and try again. | تم تحديث هذا الطلب بواسطة مستخدم آخر. يرجى التحديث والمحاولة مرة أخرى. |
| MSG-23 | You can select at most 20 requests. | يمكنك تحديد 20 طلبًا كحد أقصى. |
| MSG-24 | Password does not meet the password policy. | كلمة المرور لا تستوفي سياسة كلمات المرور. |
| MSG-25 | New password must differ from your last 3 passwords. | يجب أن تختلف كلمة المرور الجديدة عن آخر 3 كلمات مرور. |
| MSG-26 | Your session has expired. Please sign in again. | انتهت جلستك. يرجى تسجيل الدخول مرة أخرى. |
| MSG-27 | Email already exists. | البريد الإلكتروني مستخدم بالفعل. |
| MSG-28 | Cannot deactivate a user who has pending approvals. Reassign them first. | لا يمكن إلغاء تفعيل مستخدم لديه طلبات بانتظار اعتماده. يرجى إعادة إسنادها أولاً. |
| MSG-29 | Unpaid leave cannot exceed 30 working days per request. | لا يمكن أن تتجاوز الإجازة غير مدفوعة الأجر 30 يوم عمل في الطلب الواحد. |
| MSG-30 | Half-day leave is allowed only for a single-day annual leave. | الإجازة لنصف يوم مسموحة فقط للإجازة السنوية ليوم واحد. |
| MSG-31 | You can attach at most 3 files. | يمكنك إرفاق 3 ملفات كحد أقصى. |
| MSG-32 | The order must contain at least one item. | يجب أن يحتوي الطلب على صنف واحد على الأقل. |
| MSG-33 | This item is already in the order. Increase its quantity instead. | هذا الصنف موجود بالفعل في الطلب. قم بزيادة الكمية بدلاً من ذلك. |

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
| GET | `/requests` | Auth | `scope=mine|approvals|all`, `type`, `status`, `from`, `to`, `q`, `department`, `employee` |
| GET | `/requests/{id}` | Per AC-022-05 | |
| POST | `/requests/leave` | Auth | creates DRAFT or submits when `submit=true` |
| POST | `/requests/order` | Auth | |
| POST | `/requests/document` | Auth | |
| PUT | `/requests/{id}` | Owner | DRAFT / RETURNED only; body includes `version` |
| DELETE | `/requests/{id}` | Owner | DRAFT only |
| POST | `/requests/{id}/submit` | Owner | |
| POST | `/requests/{id}/approve` | Current approver | `{version, comment?}` |
| POST | `/requests/{id}/reject` | Current approver | `{version, comment}` |
| POST | `/requests/{id}/return` | Current approver | `{version, comment}` |
| POST | `/requests/{id}/cancel` | Owner | `{version, reason?}` |
| POST | `/requests/{id}/complete` | HR | multipart, one PDF |
| POST | `/requests/{id}/mark-ordered` | Admin | `{version, supplierRef}` |
| POST | `/requests/{id}/mark-delivered` | Admin | `{version, deliveryDate}` |
| POST | `/requests/bulk-approve` | Manager | `{items:[{id,version}]}` max 20 |
| GET | `/requests/export.csv` | HR, Admin | same filters as list |
| POST | `/requests/{id}/attachments` | Owner | multipart |
| GET | `/attachments/{id}` | As request details | `Content-Disposition: attachment` |
| DELETE | `/attachments/{id}` | Owner | DRAFT / RETURNED only |
| GET | `/leave/balance` | Auth (own); HR/Admin (`userId`) | |
| GET | `/leave/calculate` | Auth | `start,end,halfDay` → `{workingDays, excludedHolidays[]}` |
| GET/POST/PUT | `/catalog-items` | GET Auth; write Admin | |
| GET/POST/PUT | `/users` | Admin | |
| POST | `/users/{id}/deactivate` · `/activate` · `/unlock` | Admin | |
| POST | `/users/import` | Admin | CSV |
| GET/POST/PUT/DELETE | `/holidays` | GET Auth; write HR, Admin | |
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
| LeaveBalance | userId, year, leaveType, entitlement, carryOver |
| Request | id, requestNo, type, ownerId, status, currentApproverId, currentStep, version, submittedAt, finalDecisionAt, escalated (bool), createdAt, updatedAt |
| LeaveDetail | requestId, leaveType, startDate, endDate, halfDay, workingDays, reason, contactPhone |
| OrderDetail | requestId, deliveryLocation, homeAddress, neededBy, justification, subtotal, vat, total, supplierRef, deliveryDate |
| OrderLine | id, requestId, catalogItemId, unitPrice (frozen), quantity, lineTotal |
| DocumentDetail | requestId, documentType, language, addressedTo, purpose, copies, includeSalary, issuedFileId |
| CatalogItem | id, code, nameEn, nameAr, category, unitPrice, maxPerOrder, active |
| Holiday | id, date, nameEn, nameAr |
| Attachment | id, requestId, fileName, contentType, sizeBytes, storagePath, uploadedBy, uploadedAt |
| AuditEntry | id, requestId, action, actorId, fromStatus, toStatus, comment, createdAt |
| Notification | id, userId, requestId, event, read, createdAt |
| EmailOutbox | id, to, subject, body, language, sentAt |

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
| NFR-03 | Security | Passwords hashed with bcrypt (cost ≥ 10). No secrets or passwords in logs or URLs. |
| NFR-04 | Security | Server-side authorisation on every endpoint, including object-level checks (a user cannot read or act on another user's request by changing the ID). |
| NFR-05 | Security | Output encoding for all user-supplied text (no stored or reflected XSS). Security headers: CSP, X-Content-Type-Options, X-Frame-Options DENY, Referrer-Policy. |
| NFR-06 | Security | Uploaded files are stored outside the web root, renamed to a random ID, and served only through the API with `Content-Disposition: attachment`. |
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
