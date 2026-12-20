# Change queue

The owner sends requests as they come up; each is added here and NOT worked on yet.
When the owner says **"start making the changes"**, do every open item in one batch
(one round of full tests and screenshots, one push), then move the items to "Done".
Ask clarifying questions for unclear items in ONE message before starting.

## Open
- **#135 Printout code: one copy of the layout rules** (owner, Dec 20, 2026, from a code review): the builder's print
  preview (`Builder/PrintPreview.cshtml.cs`, `Add`) repeats the printout layout rules from `Requests/Detail.cshtml.cs`
  (sections/page breaks, line breaks, red warnings left out, worksheet titles, which fields sit side by side, fields
  shown inside a worksheet). Move them into one shared helper both use, so a later printout change cannot miss the
  preview. No visible change.
- **#136 Ticket check: a save clash forgets the rest of the batch** (owner, Dec 20, 2026, from the full code audit): `RunService.TrySaveAsync` (RunService.cs ~390) calls `ChangeTracker.Clear()`, so later runs in the `RunService.FollowUp.cs` ticket/webhook loops send emails but are not saved, and repeat next pass. Detach only changed entries as `RunService.Admin.cs` ~195 does (one shared helper); wrap the plain "still waiting" save (~205) too; add a test like Review1.
- **#137 Two-district staff break the district filter** (owner, Dec 20, 2026, from the full code audit): `FormEvaluator.WantedDistrict` (~508) gets "BCTS, BA" from `Staff.Merge`; `PlaceDistricts.Same` (Definitions.cs ~339) never matches. Make `Same` split on commas and match any pair; add a test with a staff answer as the district source.
- **#138 Builder: edits typed during a save are lost** (owner, Dec 20, 2026, from the full code audit): builder.js `save()` sets `state.dirty = false` after the await. Count edits in `markDirty`; only clear dirty if no edit came in during the save.
- **#139 Form submitted while a file is still uploading** (owner, Dec 20, 2026, from the full code audit): form-runtime.js: `uploading` is local to `buildAttachments`; `onSubmit` doesn't check it. Form-level pending-uploads count; Submit says "wait for the upload" while > 0.
- **#140 Builder Check says "no problems", Publish refuses** (owner, Dec 20, 2026, from the full code audit): BuilderController `Validate` runs only DefinitionValidator; Save/Publish/ImportInto also run TeamCheck/LinkCheck/ChainCheck. One shared all-issues helper for all four.
- **#141 "Waiting on me" rule copied 4 times, disagrees** (owner, Dec 20, 2026, from the full code audit): Approvals.cshtml.cs ~86, Index.cshtml.cs ~59, _Layout.cshtml ~22 vs Detail.cshtml.cs ~189: copies skip `IsDoneFor` (stand-in of someone who approved) and the badge skips `StandIns.WithoutEndedAsync`. One shared query; add a test.
- **#142 "Start a new request from this one" shown when it fails** (owner, Dec 20, 2026, from the full code audit): Detail.cshtml.cs ~232 vs FormsController.CopySourceAsync ~486: page shows it for others' unfinished requests and skips CanSubmit. Share one rule.
- **#143 Checker misses loops through table columns** (owner, Dec 20, 2026, from the full code audit): DefinitionValidator ~200 copies FormEvaluator.Dependencies (~179) but leaves out calculated-column formulas, so a loop publishes and the form can never be sent. Call the evaluator's logic; delete the copy; add a test.
- **#144 Help-desk message log grows forever** (owner, Dec 20, 2026, from the full code audit): WebhookController ~67 rows are only deleted by Go Live. Add an ExecuteDelete for rows older than 30 days to RetentionService.PurgeAsync.
- **#145 Pretend help desk keeps attached files in memory** (owner, Dec 20, 2026, from the full code audit): SimulatedFreshserviceClient `Calls` holds file bytes (attach_files) until the nightly recycle. Store names only.
- **#146 "Save for later" + quick Submit leaves a draft** (owner, Dec 20, 2026, from the full code audit): form-runtime.js ~73-96 / start.js ~37: Submit sends draftId null while the first save is in flight. Submit waits for (or refuses during) a draft save.
- **#147 Person/staff/student search boxes: one helper** (owner, Dec 20, 2026, from the full code audit): form-runtime.js buildPersonLookup/buildStaffLookup/buildStudentLookup are near-copies; a slow click/tap loses the pick (no mousedown preventDefault; the address box has it). One shared typeahead helper with that fix (~80 lines less).
- **#148 Form-check setup copied 7 times** (owner, Dec 20, 2026, from the full code audit): RunService.cs ~185, .Requester.cs ~66, .Corrections.cs ~62, FormsController Evaluate/Upload/LinkFieldAsync and ~204, Start.cshtml.cs ~268 already differ (corrections skip students/links; LinkFieldAsync skips LockForRequester). One evaluate helper and one which-form helper; drop the RunService ActiveDepartments/ActiveLocations pass-throughs.
- **#149 Group Object ID edit can lock forms** (owner, Dec 20, 2026, from the full code audit): Admin/People.cshtml.cs ~100: removal is refused while a form's AudienceGroups uses the group, editing the Object ID is not. Refuse the edit the same way.
- **#150 Size limit on builder Publish and Check** (owner, Dec 20, 2026, from the full code audit): BuilderController Publish and Validate lack Save's `[RequestSizeLimit]`. Copy it.
- **#151 Home page and version history load too much** (owner, Dec 20, 2026, from the full code audit): Index.cshtml.cs ~35 loads DraftJson for every live form; BuilderController.Versions loads 50 full version JSONs to compare. Select only what is used.
- **#152 Background job timings in one place** (owner, Dec 20, 2026, from the full code audit): JobHeartbeats.Jobs holds timings but only ForeignPerDiemWorker reads them; others hardcode the same numbers. Retention and AttachmentCleanup workers are the same loop: one daily-job worker reading Jobs.
- **#153 Core helpers copied many times** (owner, Dec 20, 2026, from the full code audit): `{{ }}` scanner x6 (Formula.cs Template, WorkflowEngine.RenderHtml, Memos.Parts/ApplyEdits); case-insensitive TryGet x6; email regex x3 and domain check x4 (incl. Web DomainPolicy, RunService.Steps ~413, .Requester ~186); step/field name helper x5. Keep one of each.
- **#154 "Which forms use this?" copied 6 times** (owner, Dec 20, 2026, from the full code audit): ChainsController.UsedByAsync, Admin Teams, Rates, StudentAccess, Letterheads (x2). Rates/StudentAccess match raw text (removing rate `meal` blocked by `meal_extra`). One helper over the parsed definition.
- **#155 Dead code and leftovers** (owner, Dec 20, 2026, from the full code audit): Delete: FrozenMemo.HasLiveParts (+ MemoTests assert), Notifications.cshtml.cs `wasDigest`, unused RunEvent.At argument, DefinitionStore.MoveLegacy + LegacyDefinitionJson (migration both engines), egg.js fwave/s2-g + images, tests/e2e/smoke.js, SF.tipify export. Merge: Print/Memo PDF block, Auth:Admins read x4, Requests/Reports scope, district Code() in People/Students controllers, upload() CSRF lookup, hoist splitTop in builder-rules ~346. Fix: duplicate column keys crash test mode (FormEvaluator ~712; de-dup columns), double Enter skips a page check (form-runtime ~271), ticket_form_fields fetched twice (FreshserviceClient ~450), Detail loads tasks before the access check (~173), digest Take(50) without order (Notifications.cs ~353). CI: run Install-SchoolFlow.ps1 instead of the inline IIS setup.

## Done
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
