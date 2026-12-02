# Change queue

The owner sends requests as they come up; each is added here and NOT worked on yet.
When the owner says **"start making the changes"**, do every open item in one batch
(one round of full tests and screenshots, one push), then move the items to "Done".
Ask clarifying questions for unclear items in ONE message before starting.

## Open

- #47 Builder wording (Dec 1): the per diem field's help text in the builder (`builder.js`, "Destination outside the US
  field") still says to "upload them each month under Admin → Rates"; say the rates update automatically each month
  (upload is the backup). Check the "Suggest international per diem places" help too.
- #48 Side-by-side fields (Dec 1): on the travel form, when School/Department shows its note under the box ("This
  department has no final approver set yet…", `.sf-listed` from #42), the field next to it in the same row (# of
  Students) drops down to the middle instead of staying level with School/Department. Keep neighbours top-aligned
  (label and box level with the department's), whatever notes sit under either box. Owner's screenshot, Dec 1.
- #49 Assigned signature lines, DocuSign-style (Dec 2): an approval step gets an option "Approver signs:
  [pick a Signature field on the form]". That line is locked for everyone else (requester can't fill it; server
  enforces, not just the browser) and shows "To be signed by <step/person>" until then. The approver signs it when
  they click Approve (one step, one inbox item; their picture via `Signatures.Stamp`). Requester-signed lines stay
  as today. Sent back / rejected: line stays empty. Request page + printout show it on that line in the form.
- #50 Email a PDF when finished (Dec 2): a workflow step (or end option) that makes a PDF of the printout on the server
  (same content as Print: letterhead, answers, task sections, signatures) and emails it as an attachment to chosen
  people/teams, optionally the requester. Needs server-side PDF making (pick a library that works under IIS, no
  outside service); mind email size limits and student data (PDF follows the same "Restricted" rules as print).
  Automatic (it's a flow step; can sit behind conditions). Also a manual "Email this PDF" button on finished
  requests (Dec 2) for re-sending: pick people/teams, only for people who can view the request, audited.
  Both respect each recipient's email settings on the Notifications page (right away vs daily summary at their
  time, school days only; not "urgent"): held ones go in the summary with the PDF attached or a link if too big.
- #51 Save the PDF to a folder on another server (Dec 2): same PDF written to a network share (UNC path, e.g.
  \\imageserver\ingest\Greenlight) on the image repository server, so the doc repository auto-ingests it. Per
  workflow: folder path + file name pattern (e.g. form, request #, requester, date; no unsafe characters, never
  overwrite). Admin-only setting. IIS app pool account needs write access to the share (DEPLOY-IIS steps + a
  System check light that tests writing). Failed write: retry, then warn admins; never lose the request. Ask owner
  first: does the ingest system need a side file (index/metadata .xml/.csv) or a naming rule?
- #52 Service request step like the ticket step (Dec 2): `PlaceServiceRequestAsync` sends custom field names raw.
  Match by label or API name against the catalog item's own fields (fetch the item's fields from Freshservice,
  cached like the ticket form), match dropdown values to choices, leave out what doesn't fit and note it on the
  timeline (as tickets do). Add "Attach the request's files" (as Create ticket; check the real API supports it —
  may need a note/attachment on the resulting ticket). Fix the builder help text for this step. Unverified vs real FS.

## Done

- #45 Automatic international per diem (Dec 1): fetched from allowances.state.gov (POST, "All Locations") on or after the
  1st, every 6 hours until the new month's rates are in; "Update now" on Admin → Rates; upload (now also .html) stays the backup.
- #46 System check light for the State Dept page (Dec 1): reads the page and shows when the rates in use were last updated.
  See NOTES "International per diem, automatic".
- #41 International per diem (Dec 1): State Dept rates uploaded monthly on Admin → Rates (instructions on the page);
  "Outside the US" + city on the travel form. Official feed not testable from here (network) — see NOTES.
- #42 Department label (Dec 1): the "Final approval" line sits under the box; label stays level (`.sf-listed`).
- #43 Conference-hotel tick box (Dec 1): its own worksheet row under Additional Lodging (tick boxes now allowed in worksheets).
- #44 Request title (Dec 1): optional box on every form; in email subjects, the email card, lists, request page, printout.
- #37 Test requests (Dec 1): only the tester can open, decide or work on them (security review fix).
- #38 View As (Dec 1): forms' live checking allowed, so forms look right; saving still blocked.
- #39 Go live (Dec 1): keeping requests keeps the signature pictures they use.
- #40 Database-down page (Dec 1): keeps the security headers.
  See NOTES "Dec 1, 2026 batch 2".
- #35 Email redesign (Dec 1): every email in the new look (`Services/EmailLayout.cs`), district name on
  Admin → Settings → "Emails and reminders". See NOTES "Dec 1, 2026 batch".
- #36 Defaults (Dec 1): starting email choice for first-time sign-ins, and site-wide "Remind every" /
  "Escalate after" days for steps whose boxes are blank (same Settings section).
- #32 Freshservice allowance (Nov 30): site-wide cap of 60 Freshservice searches a minute, results
  remembered, allowance shown on System check (Growth plan).
- #33 Lists (Nov 30): My Requests opens on the last 30 days (in-progress always shown) with a
  "Needs action" filter; Approvals shows decisions from the last 30 days.
- #34 Security review (Nov 30): six findings, all fixed; see NOTES "Nov 30, 2026 batch".

- Nov 29, 2026 batch (owner's answers: test requests auto-delete after 7 days; a one-way "Go live" switch;
  merge PR #1 after the batch; View as for admins only). Details in NOTES "Nov 29, 2026 batch".
- #22 Database-down banner: site starts without the database; red "Database connection failed.
  Technology has been notified." page until it is back; `Alerts:DatabaseDownEmail` (server settings
  only) emailed at most once an hour; event log ID 2201.
- #23 System check page (Admin → System check) and #24 background-job lights on it.
- #25 `docs/GO-LIVE-CHECKLIST.md` (first real test of each connection).
- #26 PR #1 merged into `main`; the owner switches the default branch in GitHub settings.
- #27 Per-person limit on search-as-you-type lookups (60, then 1 a second), friendly message.
- #28 Test requests from the builder's **Test** button (draft, everything to the tester, pretend help
  desk, hidden from others, deleted after 7 days).
- #29 Admin → View As (read only, students restricted, audited, 1 hour).
- #30 Approve several at once on Approvals & Tasks.
- #31 Admin → Settings → Go live… (optional clear-out, one way).

- #21 Custom ticket status names (Nov 24): `TicketStatusNames` (Web service) reads the Status field's
  choices (`IFreshserviceClient.TicketStatusesAsync` → `ticket_form_fields`, `FreshserviceClient.ParseStatuses`),
  cached 1 day (10 min after a failure, standard four meanwhile). Request page ticket box shows the real
  name (custom "…pending…" names get the Pending colour); builder status dropdowns and the rule maker list
  them by name (`ticketStatuses` from `GET /api/builder/{id}`); Settings → "Show ticket fields" also lists
  statuses with numbers and refreshes the cached list. Simulation adds 6 "Pending client info", 7 "Travel Pending".
- #15 Address suggestions (Nov 24): builder → Text field → "Suggest addresses as people type"
  (`FieldDef.Suggest = "address"`; the answer stays plain text). `GET /api/addresses?q=` (3+ characters)
  → `AddressLookup` (1-day cache, about 1 search/second site-wide, failure = "not connected", box keeps
  working) → `PhotonAddressSource` (OpenStreetMap via photon.komoot.io, owner's choice; biased to
  Hackensack; US only; "540 Main Street, Hackensack, NJ 07601"). Development uses `SampleAddressSource`.
  `Addresses:Provider` photon | sample | off. Not tried against the real Photon service (no internet here).
- #16 Menu icons (Nov 24): CSS keyframes per menu item on hover/keyboard focus (hop, drop, wiggle, spin,
  blink, scribble, pop; bell rings only when there is no unread badge). Off under reduced motion and
  accessibility mode.
- #17 Logo (Nov 24): on hover (owner's choice) the mark goes red → yellow → green and the tick draws in
  (`sf-traffic`, `.brand-check`). Easter egg "t" unchanged.
- #18 All requests (Nov 24): filters Form, Status, Department; admin subtitle "Every request from across
  the district." (also Reports). Workflow-owner and department views keep their own (owner's choice).
- #19 Home (Nov 24): `.form-groups` puts the category fold-outs in 2 columns (one card per row inside);
  one column under 640 px.
- #20 Help (Nov 24): `/Guide` (`Pages/Guide.cshtml`), fold-out sections from the approved Claude Doc,
  6 annotated screenshots in `wwwroot/img/help` (WebP, from `docs/help/help-shots.js`), contact
  "Jacob Hidalgo" (owner's choice, name only). Round "?" button bottom right on every signed-in page
  except builder pages; pages got 96 px more room at the bottom so it covers nothing. Update the guide
  when a feature it describes changes.

- #12 Easter egg (Nov 24): `wwwroot/js/egg.js` + `.egg-*` in `app.css`; the "t" of the sidebar and
  phone-bar logo is a button (`.egg-t`), the rest stays the Home link (`.brand-link`). Sprites in
  `img/egg/` load on first click; skipped with reduced motion; Escape stops; stage ignores clicks.
  Mockup kept in `docs/mockups/easter-egg.html`. Optional later: two more walk frames.
- #13 Friendlier form logic (Nov 24): plain-language rule maker on every logic box and a guided
  maker for Calculated fields; formulas folded under "Advanced" (`builder-rules.js`, see NOTES "Rule maker").
- #4 Table field with "Add row" (Nov 23): already exists — builder field type **Table**
  (columns, "+ Add row", optional max rows). Told the owner; reopen if something is missing.
- #1 Names as "First Last" (Nov 23): `Core/PersonName` (Tidy "Last_First"/"Last, First"; given+family
  name claims win); used by `User.DisplayName()` and the people suggestions. Old test requests keep
  the name they were saved with; users' stored names update at their next sign-in.
- #2 "Submitted" (Nov 23): `Ui.HandedToHelpDesk` — finished, opened a ticket, never waited on it.
- #3 Live ticket on the request page (Nov 23): `Services/TicketView` (status + public replies,
  2-min cache, 6-s limit, private notes skipped); everyone who can open the request sees it.
- #5 Signature (Nov 23): "Sign with my name" button (`body[data-my-name]`), printout shows the signed
  name in script with "Signed electronically · date"; the blank signature line only without one.
- #6 Preview scrolled past the form (Nov 23): hidden file input escaped its field; anchored it.
- #7 Suggestions behind pop-up windows (Nov 23): the list moves into the open `<dialog>` (top layer).
- #8 Personal chain → shared template (Nov 23): "Make shared template" (builders/admins), moves it;
  `POST /api/chains/{id}/share`, refused if a shared one has the same name; audited.
- #9/#10 Menu (Nov 23): Teams = people icon, Rates = dollar, Student Access = caution; Title Case labels.
- Red count badges in the menu (Nov 23, asked during the batch).
- #11 Daily summary email (Nov 23): `AppUser.DigestMinute`/`DigestSentOn`, `EmailStatus.Held`,
  `EmailOutboxWorker.ProcessDigestsAsync`; school days only; urgent = sent back, escalated, overdue.
- #14 Signature picture (Nov 24): menu → My Signature uploads a PNG (600 × 200 recommended, 500 KB);
  "Sign" then signs with it (server attaches only the signer's own picture); request page + printout show it.
