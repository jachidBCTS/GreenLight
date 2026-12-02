# Change queue

The owner sends requests as they come up; each is added here and NOT worked on yet.
When the owner says **"start making the changes"**, do every open item in one batch
(one round of full tests and screenshots, one push), then move the items to "Done".
Ask clarifying questions for unclear items in ONE message before starting.

## Open

- #53 Student names in saved PDFs (Dec 2): the PDF saved to the network folder (#51) shows full student details
  (name etc., as the request page does for approvers), not "Restricted". Only that export identity; the pass rules
  stay (one request, printout only). Roster unreachable at export time: retry later rather than save a PDF without
  names. Note in NOTES + deploy guide that the doc repository then holds student names.
- #54 Build warnings (Dec 2): (a) `.github/workflows/build.yml` uses checkout/setup-dotnet/upload-artifact/download-artifact
  @v4 (Node 20, deprecated on GitHub runners) — move to the current major versions (check each action's releases
  first; upload/download must stay compatible with each other). (b) Nullable warnings from the Dec 2 batch:
  `Pages/Admin/SystemCheck.cshtml.cs` ~L284 (`folder` may be null for TryWriteAsync) and
  `Core/Freshservice/FreshserviceClient.cs` ~L320 (`ItemFieldsAsync`, possibly null doc). Build with 0 warnings.
- #55 Email look in Outlook (Dec 2; owner's screenshot of an "Approval needed" email, looks like Outlook desktop's
  Word engine): logo mark is a flat green square glued to "Greenlight" (needs a solid image or table-cell badge
  with spacing); tag "APPROVAL NEEDED" highlight hugs the text (no padding); details box rows uneven, a stray line
  under "Sent"; instructions bar sits outside/under the details box with no gap; "Review and decide" button has no
  padding or rounding and touches the box above (use a bulletproof table/VML button); tighten vertical rhythm overall.
  `Services/EmailLayout.cs`. Check in Outlook desktop rules (tables, inline styles, no padding on <a>, mso fallbacks),
  plus Outlook web / phone; screenshot each email type.
- #56 Signature lines on approval chains (Dec 2; #49 was single Approval steps only): the Approval chain step gets
  "Approver signs" per position — Step 1, Step 2, … (from a template or the requester's chain) and "the department's
  final approver" — each naming a form Signature field. Whoever approves at that position signs it (their own name/
  picture; stand-in or escalated person in their own name). Positions the chain doesn't reach show "Not signed".
  Same locking for the requester (`ApproverSignatures.Lines` must include chain lines), checker rules (one owner per
  line across steps and chains), restart clears them, "Approving signs …" note on the chain step's approve box.
- #57 Table fields fit the form (Dec 2; owner's screenshot: 4-column "Teacher List" scrolls sideways): a form with a
  Table field gets the wider layout (like `.form-shell:has(.sf-worksheet)`); columns share the width
  (`minmax(0, 1fr)`, headings wrap) instead of fixed minimum widths; on phones each row stacks as a card with
  labels. Scroll only as a last resort for very wide tables (~7+ columns). Also the error "Add at least one row"
  while empty rows are shown → "Fill in at least one row". Check builder preview, Revise, request page, print.

## Done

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
