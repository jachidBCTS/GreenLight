# Change queue

The owner sends requests as they come up; each is added here and NOT worked on yet.
When the owner says **"start making the changes"**, do every open item in one batch
(one round of full tests and screenshots, one push), then move the items to "Done".
Ask clarifying questions for unclear items in ONE message before starting.

## Open

- #111 Error page reference code: the "Something went wrong" page shows a short reference code and the time; the
  same code goes into the Windows event log entry, so a staff complaint can be matched to the log (Dec 11).
- #112 Recent errors for admins: a list on Admin → System check (time, page, person, first line of the error, code
  from #111), kept 30 days, no student details (Dec 11).
- #113 Error alert email: email Technology when server errors happen, at most once an hour, like the
  database-down alert (Dec 11).
- #114 Security package updates (Dec 11 CVE audit), in `src/SchoolFlow.Web/SchoolFlow.Web.csproj`:
  `Microsoft.Identity.Web` 3.14.1 → 3.16.0 (GHSA-699m-v2jh-245p); `Microsoft.EntityFrameworkCore.*` 8.0.11 → 8.0.34
  (last 8.0.x); pin `SQLitePCLRaw.bundle_e_sqlite3` 2.1.14, `System.Security.Cryptography.Pkcs` 8.0.2,
  `System.Security.Cryptography.Xml` 8.0.5. Tried in a scratch copy on Dec 11: the version updates alone still leave
  Pkcs 8.0.1 and Xml 8.0.4 vulnerable, so the pins are needed. With the pins, `dotnet list ... package --vulnerable
  --include-transitive` shows none and the build passes. Still to check: unit and browser tests, and sign-in on the server.
- #115 Move to .NET 10 LTS (.NET 8 support ended Nov 10, 2026): `net10.0` in all three projects, 10.0.x packages
  (EF Core, Identity.Web 4.x), CI SDK, the deploy guide and checks for the IIS Hosting Bundle 10, and migrations
  checked on both database engines. **Big change: plan it with the owner before starting** (server needs the new
  Hosting Bundle installed first).

## Done

One line per item; details are in `docs/NOTES.md` (search for the number).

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
