# Change queue

The owner sends requests as they come up; each is added here and NOT worked on yet.
When the owner says **"start making the changes"**, do every open item in one batch
(one round of full tests and screenshots, one push), then move the items to "Done".
Ask clarifying questions for unclear items in ONE message before starting.

## Open

- **#106 Audit fixes** (Anti-Gravity loop/performance audit, Dec 8, 2026 — only the parts confirmed real; the rest was left out on purpose):
  1. `Services/PerDiem.cs`: the GSA fallback-year loop walks from the travel year back to the current one (2099 → ~70 sequential calls, 8 s timeout each). Cap it at about 2 earlier years.
  2. `Core/Expressions/Parser.cs`: chains like `1+1+…` build a deep tree inside the loops, bypassing `MaxDepth` (4000 chars ≈ 2000 levels; IIS stacks are small) — add a node/depth cap in the binary and postfix loops.
  3. `Core/Forms/StudentData.TemplateRefs` and `Core/Workflows/ResubmitGuard.StepNames`: an unclosed `{{` throws out of `DefinitionValidator.Validate` — catch it (the template check already reports it as an error).
  4. `Services/Attachments.RemoveAbandonedAsync`: 500 draft-referenced uploads starve later rows (page with a lastId cursor); delete files only after `SaveChangesAsync`.
  5. `Services/RunService.FillBuildingsAsync`: stop the pass on the first staff-list failure (null) instead of 50 timeouts.
  6. `Core/Workflows/AnswerCorrections.Blocks`: dedupe by field key, not `StartsWith(label + " ")` ("Cost" was hidden by "Cost center went up").
  7. Delete unused `Services/StartingLocations.cs`.
  Not dead code: the `_defs.FillAsync` calls in RunService (batch preload) — keep them.
- **#107 "Earlier request" question type** (Dec 8) — a box where the person picks one of their own earlier
  requests from chosen workflow(s) (e.g. Field Trip Bus Request → their Work-Related Travel (student) request).
  - Builder: choose the source workflow(s); import files name the workflow by its **name**, not a site ID.
  - List (built on the server, never trusted from the browser): only requests the person may open (their own or
    ones they're on), newest first, number + title + date. Status filter: any (default) / in progress / completed.
  - Picking one can fill matching answers on the new form (trip name, destination, first/last day); formulas can
    read the linked request's answers, e.g. `travel.trip_name`. Server checks access.
  - New request shows a link to the linked one; the linked one shows "Linked requests" back. People who can't
    open the linked request see only its number.
  - Update the form designer skill (`.claude/skills/greenlight-form-designer`: format.md + an example).
  - **Before starting, ask the owner about big design choices** (e.g. how answers are matched — same field name
    vs. a mapping set in the Builder; whether filled answers stay editable; whether formulas see the linked answers
    as picked or live; whether building viewers (#105) count as "may open"; how it sits with #94 linked group requests).

## Done

One line per item; details are in `docs/NOTES.md` (search for the number).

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
