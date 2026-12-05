# Change queue

The owner sends requests as they come up; each is added here and NOT worked on yet.
When the owner says **"start making the changes"**, do every open item in one batch
(one round of full tests and screenshots, one push), then move the items to "Done".
Ask clarifying questions for unclear items in ONE message before starting.

## Open

- **#88 Replace a person everywhere** (feature review Dec 5): admin tool to hand everything waiting on someone who left
  or changed role to someone else, and update teams, departments and chains; System check warns about people named
  there who are no longer on the staff list.
- **#89 Admin sets a stand-in for someone** (feature review Dec 5): for an unplanned absence (out sick), an admin can
  add a stand-in on another person's behalf on the Away page; recorded in the audit log.
- **#90 Cancel after approval** (feature review Dec 5): requester (or admin) can cancel an approved request ("trip is
  off") with a reason; approvers and the business office/task people are told; the record is kept.
- **#91 Search the request list** (feature review Dec 5): search by request number, title or person, only within the
  requests that person can already see.
- **#92 Reports by school/fiscal year** (feature review Dec 5): Reports and the CSV export get "This school year" and
  "Last school year"; the district's fiscal year is **July–June** (owner). Per diem keeps the federal Oct–Sep year.
- **#93 New school year checklist** (feature review Dec 5): System check reminders for next year's closed days, per diem
  rates out of date (federal rates change each October), teams after staffing changes, board names on letterheads.
- **#94 Linked group requests** (feature review Dec 5): mark several requests as belonging together (a team going to one
  conference) so approvers can see and approve them side by side.

## Done

One line per item; details are in `docs/NOTES.md` (search for the number).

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
