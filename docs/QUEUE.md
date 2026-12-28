# Change queue

The owner sends requests as they come up; each is added here and NOT worked on yet.
When the owner says **"start making the changes"**, do every open item in one batch
(one round of full tests and screenshots, one push), then move the items to "Done".
Ask clarifying questions for unclear items in ONE message before starting.

## Open
- **#156 Someone leaves: their own requests and access** (owner, Dec 22, 2026; feature review item 1): Admin → Replace a
  Person also lists the leaver's own open requests (cancel, or hand to someone) and their student access and building-viewer
  access (remove). 🔒
- **#157 Staff-only sign-in inside the app** (owner, Dec 22, 2026; item 2): today only Entra "Assignment required" keeps
  students/outsiders out. Add an in-app check (staff group or staff list) so a changed Entra setting cannot open the site. 🔒
- **#158 Alert: requests stuck on someone who is away** (owner, Dec 22, 2026; item 3): admin alert / System check line for
  requests waiting on people who have not signed in for 10+ school days, with a link to set a stand-in.
- **#159 Submit for someone else** (owner, Dec 22, 2026; item 6): per-form setting "may submit for another staff member"
  (e.g. secretary for the principal); the named person is the requester and is emailed; submitter's access while open only.
- **#160 Step timing report** (owner, Dec 22, 2026; item 7): Reports shows average days per step (and per approver) for
  each form, to find where requests slow down.
- **#161 Go live: clean up chosen requests only** (owner, Dec 22, 2026): a supervisor is already using the site with real
  data, so Go live must not wipe everything. Let the owner pick which requests to delete (e.g. "requests I made" plus a
  tick list, with their files, drafts, notifications, memos) and keep the rest. Today Go live clears all requests or none.
- **#162 Training videos on the site** (owner, Dec 23, 2026): put the two how-to videos made on Dec 22–23 (staff 1:30,
  admin 1:44; ElevenLabs voice, captions, music; made-up test people only) on the site. Likely: staff video on the Help
  Guide page (and maybe a link on Home for first sign-in), admin video for admins only. Ask at batch time: where exactly,
  and where the files live (~13 MB each; in the site folder vs. the repo, which is public). The owner keeps the MP4s; the
  recording scripts were in a temporary folder, so ask the owner to re-send the files if they are gone.
- **#163 Random codes in request URLs** (owner, Dec 28, 2026): URLs use a random code per request (existing ones too) instead
  of the number; people still see and search by "#123". Covers every link: pages, emails, PDFs, memos, file downloads,
  signatures, Freshservice tickets. Extra layer only; the `AccessService` checks stay. Ask at batch time: when old number
  links stop working (suggested: after go-live). 🔒

## Done
- **Faster pages** (owner, Dec 26, 2026; done Dec 26): see NOTES "Dec 26, 2026: faster pages".
- **Scan fixes Dec 21** (owner, Dec 21, 2026; done Dec 21): security & bug scan of #110–#155, nine findings; see NOTES "Dec 21, 2026 batch".
- **#135–#155 Full code audit fixes** (owner, Dec 20, 2026; done Dec 20, made with the Ponytail skill): see NOTES "Dec 20, 2026 batch".
- **#134 Printout: no borders, bold field names** (owner, Dec 18, 2026; done Dec 18): answers without a box, labels bold;
  blank answers keep a thin line to write on. See NOTES.
- **#133 Print preview in the builder** (owner, Dec 18, 2026; done Dec 18): page breaks also start a new printed page
  (owner's choice: both); builder "Print preview" button opens the saved draft's printout with blank answers. See NOTES.
- **#132 Import confirm box cut off in builder** (owner, Dec 17, 2026; done Dec 17): the hidden file input sat outside the
  builder's scroll area, so choosing a file pushed the whole page down (blank area, sidebar cut). `.bld-body` and
  `.import-into` are now `position: relative`, and the confirm box (or message) is scrolled into view. Browser test checks it.
- **#131 Form field limit 275** (owner, Dec 17, 2026; done Dec 17): `DefinitionValidator.MaxFields` 250 → 275 (checker,
  builder save, form submit); skill format notes updated.
- **#121 Decisions list shows the request** (owner, Dec 16, 2026; done Dec 16): Approvals → "Your decisions" shows the request
  title (or form name), #id, form name and requester, then the step. See NOTES "Dec 16, 2026 batch".
- **#122 Automatic request title** (owner, Dec 16, 2026; done Dec 16): Form settings → "Automatic request title" with {{ }}
  placeholders; the title box is hidden when set (owner's choice); Student fields only inside INITIALS() (owner's choice).
- **#120 Label slips down next to Staff/Student lookups** (owner, Dec 14, 2026; done Dec 14): on paper-style forms the label of a
  staff lookup (and student lookup) sits level with the email · title · location line under the box instead of the box.
  Cause: the paper layout lines labels up with the bottom of the control (`align-items: end`, app.css ~780), and the
  lookup's control (`.sf-typeahead`, form-runtime.js `buildStaffLookup`/`buildStudentLookup`) includes that line.
  Done: every paper-look field lines its label up with the box's text (`align-items: baseline`); browser area
  `28-paper-labels.js` checks a form with every field type, and `PaperLabelCoverageTests` makes new types join it.
- **#119 District student access accepts code or full name** (owner, Dec 14, 2026; done Dec 14): `Students:Match:Districts`
  (e.g. BCTS → "Bergen County Technical Schools") is needed so district questions with full names match
  Staff/Student lookups, but `StudentScopeService.RosterDistrict` also uses it to translate the staff list's
  district into the roster's — the roster writes the code, so "district"-scope people would see no students.
  Make the district filter (`FilterForAsync` → `StudentFilter.Districts`, SQL `IN` and `Allows`) match every
  name of the district (code + full name, as the Student field's `inDistrict` does). Then tell the owner to add
  both districts to the server's settings file; update `appsettings.Production.example.json` / notes to match.

One line per item; details are in `docs/NOTES.md` (search for the number).

- #129–#130 (Dec 17): import a file into an existing workflow (replaces the draft only; lists the fields that disappear;
  keeps this site's settings the file leaves blank); an Instructions block can be a red warning that does not block.
- #127–#128 (Dec 17, review): the automatic title check lets only a student's name into INITIALS() (no other student
  details or IF/MID tricks); correcting answers also updates the automatic request title.
- #123–#126 (Dec 16): clear the list of unsent emails; People and Roles (with Entra groups) is its own page under
  People & Access, searched and paged; Approvals "Your decisions" paged; connection checks show plain reasons, not
  server/database/table/host/folder names (full errors in the event log).
- #118 Security review (Dec 14): no High findings; fixed one Medium (corrections could change what later steps read)
  and six Low (private-message emails, replaced memos, save size, REPLACE size, audit gaps, Replace person check).
- #116–#117 (Dec 11): Version panel on System check (build number, commit, date, .NET); Departments and Schools:
  "Add schools from the staff list", Delete per card and a delete list (ticked / every switched-off unused one).
- #115 .NET 10 LTS (Dec 11): all projects on .NET 10, EF Core 10, Identity.Web 4; update script refuses to run
  without the .NET 10 Hosting Bundle.
- #111–#114 (Dec 11): reference code on the error page (also in the event log), Recent errors on System check
  (30 days, no student details), error alert email (once an hour), security package updates (Identity.Web, EF Core
  8.0.34, three pinned packages; no vulnerable packages left).
- #110 Form header has no icon any more; the icon stays on the Home tiles (Dec 10).
- #109 Sidebar fold-outs (Dec 9): My Settings, Build, and under Admin: School Setup, People & Access, System; one icon per link.
- #108 Split `builder.js` (Form tab, Flow canvas, step settings into their own files) and `RunService.cs` (by area) (Dec 9).
- #106–#107 (Dec 8): audit fixes (per diem years, formula length, unclosed `{{`, upload clean-up, building fill, "Cost"
  reasons, unused file); "Earlier request" field — pick your own earlier request, fills in same-named answers, links both ways.
- #104 Resubmit clears a cleared optional department off the request (Dec 7).
- #105 Building viewers: secretaries and principals read and print their buildings' requests (Dec 7).
- #103 (Dec 7): printouts and their PDFs lay the answers out like the form (sections, side-by-side fields, tables,
  the travel worksheet, empty boxes for blanks); the request page keeps its list.
- #101–#102 (Dec 7): memo letterhead on the request page; Progress the last section (Discussion stays last).
- #98–#100 (Dec 7): form header without the gradient; form title centred on the form and printouts; request page
  puts your approval/task + Discussion in a right-hand column that stays in view (only when something waits for you).
- #96–#97 (Dec 7): printouts of a finished request (just the request / memo + request / one PDF with attachments; no
  approvals or history); approvers and task people can correct chosen answers ("Can correct answers" on the step).
- #95 Browser test split into areas (Dec 7): `tests/e2e/run.js` runs `tests/e2e/areas/*.js` in order; helpers in `helpers.js`.
- #88–#94 From the whole-app feature review (Dec 5): replace a person, admin sets a stand-in, cancel after approval,
  search the request list, reports by school year, new school year checklist, linked group requests.
- #80–#87 Fixes from the #79 review (Dec 5): builder people boxes suggest staff, audit log in plain words, "Greenlight"
  wording, version bump on escalation, shutdown error handling, "Not approved by" name, broken-definition check message,
  real browser-test checks.
- #79 Deeper tidy-up (Dec 4): every file read; unused code/CSS/icons/usings removed, misplaced comments fixed,
  small duplicates merged, docs corrected. Leftover ideas and possible bugs listed in NOTES.
- #78 Code tidy-up (Dec 4): unused code and styles removed, one copy of the import templates, request tests split by
  topic, email mock-up removed, Help page contact is a setting (Admin → Settings).
- #77 School names for student codes (Dec 4). #76 Student field by district (Dec 4).
- #75 Form designer skill (Dec 4). #74 Notifications in Unread/Read fold-outs (Dec 4).
- #72 Letterhead library (Dec 4). #73 Departments and Schools by district (Dec 4).
- #66–#71 Request page layout, memo approved line, private/public messages (Dec 3).
- #65 Memo names from the staff list (Dec 3). #64 Conference hotel box on the lodging line (Dec 3).
- #63 Travel form per staff member (Dec 2). #62 Email filler cells (Dec 2). #61 Task answers in their form spot (Dec 2).
- #60 Instructions block (Dec 2). #58 Board memos, #59 memo wording review (Dec 2).
- #53 Student names in saved PDFs, #54 build warnings, #55 email look in Outlook, #56 chain signature lines,
  #57 tables fit the form (Dec 3).
- #47 Per diem help wording, #48 side-by-side fields, #49 assigned signature lines, #50 "Request complete" email,
  #51 PDF to a network folder, #52 service request step (Dec 2).
- #45 Automatic international per diem, #46 its System check light (Dec 1). #41 International per diem, #42 department
  label, #43 conference-hotel tick box, #44 request title (Dec 1).
- #37 Test requests private, #38 View As live checking, #39 go live keeps signatures, #40 database-down page headers (Dec 1).
- #35 Email redesign, #36 site-wide defaults (Dec 1).
- #32 Freshservice allowance, #33 list filters, #34 security review (Nov 30).
- #22–#31 Database-down banner, System check, go-live checklist, PR #1 merged, lookup limits, test requests, View As,
  approve several at once, Go live switch (Nov 29).
- #21 Custom ticket status names, #15 address suggestions, #16 menu icons, #17 logo, #18 All requests filters,
  #19 Home in two columns, #20 Help page (Nov 24).
- #12 Easter egg, #13 rule maker, #14 signature picture (Nov 24).
- #1–#11 Names "First Last", "Submitted", live ticket, table field, sign with my name, preview scroll, suggestions in
  pop-ups, shared chain templates, menu, daily summary email (Nov 23).
