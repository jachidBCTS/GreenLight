# Change queue

The owner sends requests as they come up; each is added here and NOT worked on yet.
When the owner says **"start making the changes"**, do every open item in one batch
(one round of full tests and screenshots, one push), then move the items to "Done".
Ask clarifying questions for unclear items in ONE message before starting.

## Open

- #77 School names instead of numbers for students (Dec 4): the roster gives some BCTS schools as codes (20, 300,
  301, 302, 70, 75); show a readable name wherever a student's school appears (lookup, request page, printout,
  exports). New setting `Students:SchoolNames` (roster value → name shown), prefilled in the example settings file
  and `deploy/student-location-match.json`; display only — access matching keeps using the roster's own values, so
  `Students:Match:Locations` stays as it is. Names (owner, Dec 4): 20 BCA, 300 ATHS, 301 Northern Valley, 302 CIHS,
  70 Teterboro, 75 Paramus.

## Done

- #76 Student field by district (Dec 4): fixed district or the one chosen on the form; search and the server check
  follow it, on top of each person's own student access. See NOTES.
- #74 Notifications in two fold-outs (Dec 4): Unread (open) / Read (folded, "removed after 7 days"); read ones are
  deleted 7 days after being read (not unread ones, not ones still waiting to be emailed). See NOTES.
- #75 Form designer skill (Dec 4): `.claude/skills/greenlight-form-designer` + zip for claude.ai; a test keeps it in
  step with the app. See NOTES.
- #72 Letterhead library (Dec 4): Admin → Letterheads (add, rename, replace, remove when unused); forms and memo
  steps pick one from a dropdown; each form's old picture moved into the library. See NOTES "Dec 4, 2026 batch".
- #73 Departments and Schools by district (Dec 4): District (BCTS/BCSS/Both) on each row; the Department box can follow
  the district chosen on the form (checked on the server); menu renames. See NOTES "Dec 4, 2026 batch".
- #66–#71 (Dec 3): memo approved line filled in when a later step approves (PDF saved then); request page: What was
  submitted under "Where this request is" and Progress as fold-outs, memo shown in full above the approval box,
  approval near the bottom, Discussion last; private/public messages (private by default, requester never sees private).
- #65 Memo names from the staff list (Dec 3): "TO/FROM from the staff list" boxes on Make memo; Home
  Instruction form added to deploy/templates.
- #64 Conference hotel box on the "5. Lodging" line (Dec 3): worksheet row 5 now holds {conference_hotel}; nights/rate/rooms
  on the next line. Template + import file updated.
- #60 Instructions block (Dec 2): "Instructions" in the Layout group; always-visible text, optional title, "Show only when".
- #61 Task answers in their form spot (Dec 2): "Answer from a task" (group "Filled in later"); grey "Filled in by …" on
  the form; request page/printout show the task's answer there, not again under the task.
- #62 Email fixes (Dec 2): logo gap and note bar no longer use empty filler cells (padding / left border instead).
- #63 Travel form per staff member (Dec 2): "Number of days" from the dates; full meeting days = days − 2 (read only);
  all persons/rooms fixed at 1; last-day meal only on trips of 2+ days. Template + import file updated.
- #58 Board memos (Dec 2): "Make memo" step (letterhead, heading, TO/FROM/DATE/RE, approved line signed by whoever
  approved, paragraphs shown by rules, INITIALS() for students); kept on the request, Download PDF, network folder.
- #59 Checking a memo's wording (Dec 2): optional reviewer edits the paragraphs, then makes the memo final.
- #53 Student names in saved PDFs (Dec 3): the PDF for the document repository shows students; waits for the roster.
- #54 Build warnings (Dec 3): GitHub build steps on their current versions; 0 compiler warnings.
- #55 Email look in Outlook (Dec 3): tag, logo, details box, note bar, button and spacing rebuilt from table cells (+ Outlook button).
- #56 Signature lines on approval chains (Dec 3): "Step N signs" and "The department's final approver signs" on the chain step.
- #57 Tables fit the form (Dec 3): wider form, columns share the width, headings wrap; "Fill in at least one row."
- #47 Builder wording (Dec 2): per diem help says the international rates update automatically each month (upload = backup).
- #48 Side-by-side fields (Dec 2): fields next to one with a note under its box stay level (travel form).
- #49 Assigned signature lines (Dec 2): approval step → "Approver signs"; the requester cannot fill that line; approving signs it.
- #50 "Request complete" email with a link (Dec 2): form setting "When a request is finished, also email"; "Email a link"
  on finished requests; people emailed (and "Send notification" recipients) can open the request read-only.
- #51 PDF to a network folder (Dec 2): form setting (admins) "Save a PDF to a folder" + file name pattern; Edge makes it;
  retried, admins told on failure; System check light; deploy guide "Saving PDFs". See NOTES.
- #52 Service request step (Dec 2): item's fields matched by label or API name, dropdown values checked, files attachable.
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
