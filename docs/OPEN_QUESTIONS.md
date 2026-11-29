# LiteraHub — Open Questions and Verification Checklist

**Updated:** 2026-11-29

**Verified GitHub master:** `692ce43b28d355306459244486c5ffffd2787aa6` — `feat: complete staff circulation management UI and refine navigation controls` (branch head checked at handoff). **Local acceptance:** V23; 122/122 tests passed, zero failed/skipped, including SQL integration tests, before the final staff UI refinements. User accepted subsequent UI fixes and pushed. F7.1–F7.3 accepted within delivered scope; full student–staff end-to-end circulation testing remains pending. No independent Windows build, SQL execution or current CI success claimed. **Next: F7.4 — Complete Student Portal.**

## Resolved
Student accounts, exact-copy inventory, conditional eligibility model, staff management navigation and UI consistency accepted. No extra approval needed to begin F7.4.

## Pending verification / decisions
- F7.4 own-data API coverage and actual queue position availability; do not invent status or expose other students. Conditional request consent is not implemented merely by enabling policy; keep unsupported route blocked.
- End-to-end staff/student circulation with two students and stale-session/archival tests. Staff screens accepted visually, but all real transaction paths not yet demonstrated. Full regression and CI evidence pending.
- Institution approval for fine rates, conditional lending, renewal/overdue policies and privacy/retention. Zero rates and disabled conditional policy remain defaults. No automatic damage fees.
- Physical labeling and provisional copy reconciliation; printing optional. Legacy unavailable stock may remain unassessed.
- Maintenance only during authorized staff sessions; no closed-app scheduler; expiry/reallocation separate transactions; assess concurrency and UI maintenance visibility.
- Older test DB cleanup; no broad destructive database commands. Reports and original case-study search compliance; deployment with least privilege, trusted workstation boundary, security review, backup/restore and demo.
## F7.4 — Complete Student Portal (NEXT; approved)

Deliver a usable student self-service portal using existing V23 backend and student session guards. Inspect current repository APIs, not assumptions from historical docs. Do not create new staff modules or duplicate services. Prefer one coherent delivery; if required, at most three substantial deliveries (prerequisites, integrated backend, UI), not artificial A/B milestones. Do not delay actual code for another plan.

- [ ] Student Home: real personal active loans, due/overdue, pending requests, ready pickups and outstanding fines; useful contextual actions and recent notices. Full analytics remain F8.1. Show loading/error separately from zero.
- [ ] Browse Books: cover gallery using existing cover cache and gallery components; searchable title, author, category and ISBN; filters and sort, pagination, clear availability indicator, title condition and read-only Book Details. No staff CRUD, inventory administration, private copy history or other borrowers' data.
- [ ] Request Book: title-level request; no immediate checkout or stock decrement. Existing eligible FIFO pending queue; approval reserves exact standard copy, staff pickup issues loan. Show pending/ready/picked up/rejected/cancelled/expired, pickup deadline, own queue information if supported accurately; cancellation/leave only when permitted. Never invent queue position; explain if only chronological order is available.
- [ ] My Borrowings: active and returned history, exact Copy ID when known, due/return dates, condition snapshots, remarks appropriate for student viewing. No self-issue or self-return. Renewal request and status, limits and eligibility enforced by existing backend; staff approval changes existing loan.
- [ ] My Fines: own assessed, paid, waived and outstanding amounts, ledger/history in PHP. No student payment mutation, waiver or online payment gateway. Staff records payments. Zero default fine policy remains unchanged.
- [ ] Notifications: own persistent notices, unread count and mark read/all read using existing repository; contextual navigation when safe. Full cross-role notification center/header polish remains F8.4. No external notifications.
- [ ] Preserve student Profile & Settings, username/student-ID sign-in, password/recovery, independent immutable student identity, protected Borrower role (display Student), session invalidation and archive/restore semantics.
- [ ] Conditional stock: policy off by default. Do not present conditional copies as ordinary available stock. No automatic conditional reservations or unsupported consent path; any new exact-copy conditional request must disclose defects, record explicit consent and revalidate policy, identity and copy revision. Staff checkout remains authorized. Never lend unsafe/unassessed copies.
- [ ] Security: derive StudentId from authenticated session in repository/service, validate current role, account/student active status and session version; no arbitrary student IDs or staff APIs in student UI. Test cross-account IDs, stale sessions, archived users, duplicate submissions, concurrent last-copy allocation and atomic audit. Desktop trusted library workstation/kiosk only; API required before untrusted remote deployment.
- [ ] End-to-end acceptance: create/approve student account, sign in as student, browse/request, staff approve and reserve, student sees pickup, staff verifies exact copy and issues, student sees loan and requests renewal, staff approves/rejects, staff returns, student sees history/fine/notice; cancellation/expiry and FIFO, two separate students, permissions and data isolation. Verify nine themes, compact/maximized, sidebar states, keyboard navigation and empty/error states. Final F7.3 cross-role regression closes here.
