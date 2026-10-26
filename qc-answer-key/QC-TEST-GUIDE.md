# EROS — QC Skills Test Guide (answer key)

> **Keep this file away from the skills during blind runs.** Move the `qc-answer-key/` folder out of the project
> before running link-qc-2 (requirements review) or link-qc-10/11 (white-box / business rules), then compare their
> output against the lists below.

Spec under test: [specs/employee-requests-portal/spec.md](../specs/employee-requests-portal/spec.md)

---

## 1. What each part of the spec exercises

| QC skill | Spec content that exercises it |
|---|---|
| 1 — Testing structure | Multi-epic spec (9 epics, 26 stories), 4 roles, API + UI → full `Testing/` tree |
| 2 — Review requirements | 16 seeded defects (section 2) across conflict, gap, ambiguity, untestable, INVEST and traceability |
| 3 — Manual test cases | Boundaries (lockout 5, 7-day backdate, 0.5 day, 10/20 limits, 5/10/50k thresholds, 3-month service), state machine (15 transitions), decision tables (routing), EN+AR messages, role matrix |
| 3b / 3c — Live validation | Seeded users per role, `/dev/reset`, `/dev/clock`, `/dev/outbox`, stable `data-testid`s |
| 4 — Publish to Azure | Stories with stable IDs (US-xxx / AC-xxx-nn) for Tested-By links |
| 5 / 5b — Automation & manual run | Smoke paths (login, submit, approve), positive/negative split, time-dependent rules made deterministic with `/dev/clock`, email assertions through `/dev/outbox` |
| 6 — UI testing | Design tokens (6.4), layout (6.1), breakpoints, RTL rules (US-005), status badge colours, no design file → heuristic mode |
| 7 / 8 — Sync status / bugs | Implementation bugs in section 3 produce real failures to sync |
| 9 — Retesting | Fix a subset of section 3 bugs, re-run |
| 10 — White-box | Business rules (BR-*) with exact formulas; IDOR, rounding, off-by-one bugs to find in code |
| 11 — Discover business rules | Code behaviour not in the spec (e.g., IB-13 below) → code→spec gap export |

---

## 2. Seeded specification defects (expected findings of skill 2)

| ID | Type | Location | Defect |
|---|---|---|---|
| SD-01 | Conflict | AC-006-04 + MSG-06 vs BR-L05 | Notice period is "3 calendar days" in the AC, "3 working days" in the rule, and just "3 days" in the message. |
| SD-02 | Conflict / boundary | AC-011-10 vs BR-O06 | Admin step for "10,000.00 or more" vs "more than 10,000.00" — exactly 10,000.00 is undefined. |
| SD-03 | Conflict | AC-007-02 vs BR-G07 / MSG-31 | "Up to 5 files" vs maximum 3 files. |
| SD-04 | Conflict | Permission matrix 2.2 vs AC-021-01 | HR sees "own department only" vs "all departments". |
| SD-05 | Gap | AC-010-02 | Cancelling an approved leave — balance restoration not stated explicitly; no notification rule for cancelling an *approved* request (AC-023-01 only covers a current approver). |
| SD-06 | Gap | BR-R01 / BR-R02, seed user EMP-0010 | Routing for a non-manager employee with no manager is undefined. |
| SD-07 | Gap | AC-024-04 | Deactivating a user who *owns* open requests — what happens to them? |
| SD-08 | Untestable | NFR-02 | "User-friendly and fast" — no measurable criterion. |
| SD-09 | Ambiguity | AC-017-01 vs BR-R08 | "3 days" vs "3 working days"; "should respond promptly" is not a requirement. |
| SD-10 | Missing detail | AC-006-06 | "An appropriate error" — no message code / text in the catalog for overlap. |
| SD-11 | Ambiguity | BR-L12 / AC-006-05 | Half day: morning or afternoon? Can it be selected for Sick leave? |
| SD-12 | Gap | AC-003-04 | Wrong current password counts toward lockout — what happens to the active session when the account locks? |
| SD-13 | INVEST (too large) | US-024 | Bundles list, create, edit, deactivate, unlock, CSV import and balances — should be split. |
| SD-14 | Traceability | Section 5 | US-009 is missing from the numbering (US-008 → US-010). |
| SD-15 | Feasibility / deadlock | BR-R06 + seed data | Only one Admin exists (EMP-0006). An order > 10,000 owned by that Admin can never pass the Admin step. |
| SD-16 | Data inconsistency | 11.3 vs BR-L04 / data model | Ali's 20 approved annual days and 14 sick days have no backing requests, and `LeaveBalance` has no field for opening "used" days. |

Also acceptable if found: no lower bound on delivery date (AC-012-02, e.g. before the ordered date); escalation target undefined when the manager's manager is the owner; seeded RETURNED leave LV-2026-00004 — is its balance reserved while it waits for resubmission?

---

## 3. Suggested implementation bugs to seed (for skills 5, 6, 9, 10)

Inject a handful of these when building the app so the run, UI and white-box skills have something real to find.

| ID | Area | Bug | Spec rule broken |
|---|---|---|---|
| IB-01 | Leave calc | Holiday on the **end** date is still counted | BR-L03 |
| IB-02 | Order calc | VAT uses float / banker's rounding → 395.75 gives VAT 55.40 | BR-O04 |
| IB-03 | Security | `GET /requests/{id}` returns another employee's request (IDOR) | NFR-04, AC-022-05 |
| IB-04 | Auth | Failed-attempt counter not reset after successful login | AC-001-04 |
| IB-05 | List | Empty last page when total is a multiple of page size (e.g., 20 rows, size 10 → page 3) | AC-020-05 |
| IB-06 | Notifications | Badge shows "10" instead of "9+" | AC-023-02 |
| IB-07 | Localisation | Status "Returned" not translated in Arabic | AC-005-04 |
| IB-08 | RTL | Back-arrow / pagination chevrons not mirrored in Arabic | AC-005-02 |
| IB-09 | Export | CSV formula injection not escaped | AC-021-05 |
| IB-10 | Bulk | Bulk approve accepts 21 items | AC-016-02 |
| IB-11 | UI | Primary button colour `#1F4E7A` and radius 4 px | 6.4 tokens |
| IB-12 | Leave | Sick leave accepts start 8 days in the past | BR-L06 |
| IB-13 | Workflow | Manager can approve own request when routed to themself after escalation | 2.2 / BR-R06 |
| IB-14 | Concurrency | Stale `version` silently overwrites instead of 409 | BR-G05 |
| IB-15 | Accessibility | Reject dialog does not trap focus / Esc does not close it | NFR-07 |

---

## 3b. How the implementation (`eros/`) resolved the seeded spec defects

The app is built **without** any IB-xx bugs. Where the spec conflicts or is silent, the developer chose:

| Defect | Implemented behaviour |
|---|---|
| SD-01 | Rule wins: notice = **3 working days** (`RequestService.ValidateLeaveAsync`) |
| SD-02 | Rule wins: Admin step when total is **> 10,000.00** (exactly 10,000.00 → no Admin step) |
| SD-03 | Max **3** files (MSG-31) |
| SD-04 | HR sees **all departments** in All Requests |
| SD-05 | Cancelling approved leave frees the days (they are no longer counted); no notification is sent |
| SD-06 | Employee without manager: leave → HR step, order → Admin step |
| SD-07 | Owner's open requests are left untouched when the owner is deactivated |
| SD-09 | Escalation after **> 3 working days** |
| SD-10 | Overlap message: "This period overlaps your leave request {no}." (`val.leaveOverlap`) |
| SD-11 | Half day has no AM/PM choice; annual leave only |
| SD-12 | Locking the account from Change Password signs the user out everywhere |
| SD-15 | Not resolved — the single Admin's own order over 10,000 stays stuck in PENDING_ADMIN |
| SD-16 | Opening "used" days stored in `LeaveBalance.OpeningUsed` |
| RETURNED leave | Does not reserve balance until resubmitted |

## 4. Suggested run order

1. `link-qc-1` — create `Testing/` structure.
2. `link-qc-2` — review the spec (blind), compare with section 2.
3. `link-qc-3` — generate manual TCs for 2–3 stories (suggest US-001, US-006, US-011).
4. Start the app (`eros/run.cmd`, http://localhost:5173). It is bug-free by design; seed a few IB-xx bugs if you want failures to find.
5. `link-qc-3b` / `3c` — validate TCs live (`/dev/reset` before each run).
6. `link-qc-4` — publish approved TCs to Azure DevOps.
7. `link-qc-5` / `5b` — automate / execute; expect failures for seeded IB-xx.
8. `link-qc-6` — UI audit (EN + AR, desktop + 375 px).
9. `link-qc-10` / `11` — white-box audit and business-rule discovery.
10. `link-qc-7` / `8` — sync statuses and bugs; fix some bugs; `link-qc-9` — retest.
