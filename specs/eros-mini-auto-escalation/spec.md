# EROS — Employee Requests & Orders System
## Software Requirements Specification — Mini Spec: Auto-escalation

| Item | Value |
|---|---|
| Document ID | SPEC-EROS-001-MINI-ESC |
| Version | 1.1 |
| Status | Ready for review |
| Date | 27 Oct 2026 |
| Product owner | Link Dev QC — Practice Project |
| Languages | English (LTR), Arabic (RTL) |
| Source | SPEC-EROS-001 v1.0 (`specs/employee-requests-portal/spec.md`) |
| User stories | US-017 (1) |

---

## 1. Introduction

### 1.1 Purpose
EROS is an internal web portal where employees submit leave requests, purchase orders and HR document requests that go through a role-based approval workflow. This mini spec covers only the automatic escalation of requests that stay too long at the Manager step, and its effects on approvers, notifications and the audit timeline. Requirement IDs are identical to the source spec.

### 1.2 Scope
In scope:
- Daily escalation job and manual run by Admin
- Reassignment to the manager's manager, or to the HR step when there is none
- Notifications, inbox changes and timeline entry produced by an escalation

Out of scope: every other user story of SPEC-EROS-001.

### 1.3 Glossary

| Term | Definition |
|---|---|
| Owner | The employee who created the request |
| Approver | The user currently assigned to act on a pending request |
| Working day | Sunday–Thursday that is not a public holiday |
| Weekend | Friday and Saturday |

### 1.4 Environment
- Server time zone: Africa/Cairo.
- Email delivery is simulated through a development outbox (stored in DB, no real SMTP).
- The organisation chart has no cycles.
- Default local URLs: UI `http://localhost:5173`, API `http://localhost:3000/api/v1`.

---

## 2. Roles

| Role | Involvement in escalation |
|---|---|
| Employee | Owner of the escalated request. |
| Manager | Approves direct reports' leave and order requests at the Manager step, and requests escalated to them. |
| HR Officer | Acts on requests that reach the HR step. |
| Admin | Runs the escalation job manually. |

A user has exactly one role, and every user can also act as an Employee for their own requests.

---

## 3. Business Rules

| ID | Rule |
|---|---|
| BR-G04 | Every status change, edit and comment is written to the request's audit timeline with actor, timestamp (server time), old status and new status. Audit entries cannot be edited or deleted. |
| BR-G05 | Each request carries a `version` number. An action sent with a stale version is refused with HTTP 409 and MSG-22. |
| BR-R01 | Leave and Order requests go first to the owner's direct manager (PENDING_MANAGER). |
| BR-R02 | If the owner has the Manager role and has no manager (top of the organisation), the Manager step is skipped and the request goes to the HR step (leave) or Admin step (order). |
| BR-R06 | Any HR Officer can act on PENDING_HR requests; any Admin can act on PENDING_ADMIN requests — except on their own requests. |
| BR-R08 | Escalation: a request that has been PENDING_MANAGER for more than **3 working days** is reassigned to the manager's manager; if there is none, to the HR step. The original manager loses the ability to act. Escalation happens at most once per submission. The job runs daily at 01:00 server time and can be triggered by Admin. |

---

## 4. Transitions

| # | From | Action | Actor | To |
|---|---|---|---|---|
| T04 | PENDING_MANAGER | Approve | Assigned manager | PENDING_HR / PENDING_ADMIN / APPROVED |
| T08 | PENDING_* | Reject | Current approver | REJECTED |
| T09 | PENDING_* | Return | Current approver | RETURNED |
| T15 | PENDING_MANAGER | Escalate | System / Admin job | PENDING_MANAGER (new approver) or PENDING_HR |

Any transition not listed is invalid and returns HTTP 422 with code `INVALID_TRANSITION`.

---

## 5. User Story

#### US-017 Auto-escalation — Should
As HR, I want stuck requests escalated so that employees are not blocked by an unresponsive manager.

- AC-017-01: PENDING_MANAGER requests are escalated as defined in BR-R08. The manager should respond promptly.
- AC-017-02: The new approver, the original manager and the owner each receive an in-app notification and an email. The email is written in the recipient's preferred language, with the subject `[EROS] {RequestNo} – {Event}`.
- AC-017-03: The request timeline shows "Escalated from {old} to {new} by System", in chronological order with the other entries and a date-time in `dd/MM/yyyy HH:mm`.
- AC-017-04: Admin can run the job from Admin → System jobs; the result shows the number of escalated requests.
- AC-017-05 (from AC-015-01): The Approvals inbox lists only requests where the signed-in user is the current approver (Manager: direct reports + escalated; HR: all PENDING_HR; Admin: all PENDING_ADMIN), excluding their own requests.

---

## 6. Screens

| ID | Screen | Route | Roles |
|---|---|---|---|
| SCR-07 | Request Details | `/requests/{id}` | Owner, past or current approver, HR, Admin |
| SCR-08 | Approvals Inbox | `/approvals` | Manager, HR, Admin |
| SCR-13 | System jobs | `/admin/jobs` | Admin |

Every interactive element and key read-only value has a `data-testid` in the form `{screen}-{element}` (for example `request-status-badge`, `approvals-approve-{requestNo}`, `bell-badge`), identical in EN and AR.

---

## 7. Messages

| Code | English | Arabic |
|---|---|---|
| MSG-21 | You do not have permission to access this page. | ليس لديك صلاحية للوصول إلى هذه الصفحة. |
| MSG-22 | This request was updated by another user. Refresh and try again. | تم تحديث هذا الطلب بواسطة مستخدم آخر. يرجى التحديث والمحاولة مرة أخرى. |

---

## 8. API

### 8.1 Conventions
- Base path `/api/v1`; JSON in/out; date-times ISO-8601 with offset.
- Auth via httpOnly cookie `eros_session`; state-changing calls require header `X-CSRF-Token` (value from `GET /auth/csrf`).
- Status codes: 200, 401 (no/expired session), 403 (role/ownership), 404 (not found), 409 (stale version), 422 (business rule / invalid transition).

### 8.2 Endpoints

| Method | Path | Roles | Notes |
|---|---|---|---|
| GET | `/requests?scope=approvals` | Auth | Approvals inbox |
| GET | `/requests/{id}` | As SCR-07 | |
| POST | `/requests/{id}/approve` | Current approver | `{version, comment?}` |
| GET | `/notifications` | Auth | latest 20 + `unreadCount` |
| POST | `/admin/jobs/escalation/run` | Admin | `{escalated: n}` |

### 8.3 Test-support endpoints (non-production only)
Available only when `NODE_ENV` is not `production`; they return 404 in production.

| Method | Path | Purpose |
|---|---|---|
| POST | `/dev/reset` | Wipe and re-seed the database (section 10) |
| POST | `/dev/clock` | `{ "now": "2026-11-01T09:00:00+02:00" }` sets the server clock; `{ "now": null }` restores real time |
| GET | `/dev/outbox` | Lists sent emails `{to, subject, body, language, sentAt}` |
| DELETE | `/dev/outbox` | Clears the outbox |

---

## 9. Data Model (logical)

| Entity | Key fields |
|---|---|
| User | id, employeeNo, nameEn, nameAr, email, role, managerId, status, language |
| Request | id, requestNo, type, ownerId, status, currentApproverId, currentStep, version, submittedAt, escalated (bool) |
| AuditEntry | id, requestId, action, actorId, fromStatus, toStatus, comment, createdAt |
| Notification | id, userId, requestId, event, read, createdAt |
| EmailOutbox | id, to, subject, body, language, sentAt |

---

## 10. Seed Data

All seed users have the password **`Test@1234`**.

### 10.1 Users

| Employee No | Name EN | Name AR | Email | Role | Dept | Manager | Status |
|---|---|---|---|---|---|---|---|
| EMP-0001 | Omar Hassan | عمر حسن | ceo@eros.test | Manager | Management | – | Active |
| EMP-0002 | Karim Adel | كريم عادل | mgr.it@eros.test | Manager | IT | EMP-0001 | Active |
| EMP-0003 | Laila Samir | ليلى سمير | mgr.sales@eros.test | Manager | Sales | EMP-0001 | Active |
| EMP-0004 | Hana Fathy | هنا فتحي | hr@eros.test | HR Officer | HR | EMP-0001 | Active |
| EMP-0005 | Tarek Nabil | طارق نبيل | hr2@eros.test | HR Officer | HR | EMP-0001 | Active |
| EMP-0006 | Sara Mostafa | سارة مصطفى | admin@eros.test | Admin | IT | EMP-0002 | Active |
| EMP-0007 | Youssef Ali | يوسف علي | emp1@eros.test | Employee | IT | EMP-0002 | Active |
| EMP-0008 | Mona Ibrahim | منى إبراهيم | emp2@eros.test | Employee | IT | EMP-0002 | Active |
| EMP-0009 | Ali Mahmoud | علي محمود | emp3@eros.test | Employee | Sales | EMP-0003 | Active |
| EMP-0010 | Nour Khaled | — | emp.nomgr@eros.test | Employee | Sales | – | Active |

### 10.2 Public holidays

| Date | Day | Name EN | Name AR |
|---|---|---|---|
| 2026-10-06 | Tue | Armed Forces Day | عيد القوات المسلحة |
| 2026-11-15 | Sun | Company Founding Day | يوم تأسيس الشركة |
| 2026-12-31 | Thu | Year-end Closing Day | يوم إغلاق نهاية العام |

### 10.3 Requests (reference date: Mon 26 Oct 2026)

| Request No | Owner | Type | Details | Status | Current approver |
|---|---|---|---|---|---|
| LV-2026-00002 | Youssef | Annual | 16–18 Nov 2026, 3 days | PENDING_MANAGER | Karim |
| LV-2026-00005 | Youssef | Annual | 1 Dec 2026, half day | DRAFT | – |
| PO-2026-00001 | Youssef | Order | FU-001 × 1, total 10,488.00 | PENDING_ADMIN | Admin pool |
| PO-2026-00003 | Youssef | Order | IT-005 × 2, total 2,963.98, submitted Tue 20 Oct 2026 | PENDING_MANAGER | Karim (escalation candidate) |
| DOC-2026-00001 | Mona | Document | Experience Letter, EN | PENDING_HR | HR pool |

---

## 11. Non-Functional Requirements

| ID | Category | Requirement |
|---|---|---|
| NFR-04 | Security | Server-side authorisation on every endpoint, including object-level checks (a user cannot read or act on another user's request by changing the ID); hiding a button is not sufficient. |
| NFR-10 | Reliability | Status transitions are atomic: a failure mid-transition leaves the request in its previous status with no partial audit/notification. |
