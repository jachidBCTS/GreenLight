# Purchase requisition — plan (in progress, nothing built yet)

Planning with the owner started Nov 26, 2026. **Do not start building until the owner says the
planning is complete.** The district's budget/finance system is called "the budget system" in
everything committed here (owner's request: don't name the vendor in GitHub).

## Agreed so far

- **Who can create**: people with the "requisitioner" role — planned as an Entra group used as the
  workflow's audience (existing feature).
- **Vendors**: searched live from the budget system (read-only SQL, same pattern as the student
  roster). A requester may add a **new vendor**. The requisition moves normally until it reaches
  **Purchasing**, where it **stays** until Purchasing has verified the vendor is one the district may
  use and entered its vendor code (owner, Dec 1, 2026 — not a parallel side flow). Not allowed →
  Purchasing sends it back to the requester to choose another vendor. Verified vendors are added to the budget system **by hand** (it has no vendor
  import).
- **Budget accounts**: searched live from the budget system; the picker shows money left.
  Money left = budget system balance **minus requisitions still open in Greenlight**. Too little
  money = **warning for reviewers, not a block** (budget data isn't real time).
- **Split funding**: one requisition can be charged to several accounts, by **dollar amount**, for
  the whole requisition (not per line). The account distribution must equal the requisition total
  (shipping included). Low-funds check per account line.
- **Money left** stops counting a requisition once it is in an exported CSV batch (the budget
  system holds it from then on), or as soon as it is rejected/withdrawn.
- **Line items**: quantity, description, unit price (+ line total, grand total). Optional
  **shipping** line. No tax (district is tax exempt). Exact columns to be checked against the
  owner's PDF of the current PO.
- **Route**: requester picks **up to the first 3 approvers** — anyone at the school; saved
  "personal chains" allowed (existing feature) — (e.g. supervisor, central admin), then
  fixed steps: **Accounts Payable** (group; verifies funds, may correct account numbers) →
  **Purchasing** (group) → **Business Administrator** (one person).
- **Send back**: each approver can send it back **to a chosen earlier step** or reject outright
  (allowed choices differ per step). After that step approves again it goes **straight back to the
  approver who sent it back** — steps in between are not repeated (owner, Dec 1, 2026). Existing rule
  still applies: a total that goes up restarts earlier approvals.
- **Business office** = Accounts Payable + Purchasing + Business Administrator (the fixed steps).
- **Editing**: the business office (AP, Purchasing, Business Administrator) may change
  anything on the requisition at their step (every change recorded in the timeline). Earlier
  approvers approve / send back / reject only.
- **Private notes** (new): staff-to-staff notes the requester can't see (e.g. Purchasing → BA).
  Readable/writable by every approver on the route (picked approvers + business office).
  Greenlight has only one comment thread today, visible to everyone on the request.
- **New vendor rejected by Purchasing**: the requisition is held, the requester is told, and it is
  sent back to them to choose another vendor. New-vendor form: name, address, contact, phone,
  email, W-9 upload.
- **Requisition number**: Greenlight numbers each one; format may have to follow the budget
  system's import schema (owner checking).
- **Purchase order**: the budget system creates the PO and its number. Greenlight's job ends with
  an approved requisition + export; owner is checking how to get the PO number back.
- **Export**: downloaded by **Accounts Payable**; a **batch CSV** of approved requisitions in the budget system's import layout.
- **Connection**: the IIS server can reach the budget system's cloud SQL; a read-only login is possible.

## From the owner's sample PO (Nov 30, 2026)

The budget system prints the PO; Greenlight collects what goes on it. Fields seen:
- **Header** (filled by the budget system, not Greenlight): PO number (letters + digits), date
  assigned, a **tracking number** like `U26-5515` with a version (`v2`), **vendor code**,
  requisition date.
- **Account distribution** box: a **P/F** column (meaning to confirm), account number
  (segmented, e.g. `11.000.252.500.DT`), amount.
- **Suggested vendor**: name, street, city/state/zip, phone, email.
- **Lines**: quantity (may be blank for services), description (long, several paragraphs —
  start dates, year-by-year totals, RFP/contract number), unit price, amount.
- **Destination**: code + name (e.g. `DW - District Wide`); **Ship to**: address + delivery
  instructions; **ATTN**: department/person.
- **Total**. Fixed print text: bill-to address, "shipments prepaid", "tax exempt", "invalid unless
  signed by the School Business Administrator", terms on a second page.

Owner's answers (Nov 30, 2026):
- Tracking number: from the district's current system — **ignore for now**.
- **Destination**: a list admins keep in Greenlight (code + name + default ship-to address).
  Choosing one fills **Ship to**; the requester may change it. **ATTN**: free text.
- **Quote / RFP / contract number**: separate fields. Quotes are uploaded with the existing
  attach-files button.
- **Line description**: one multi-line box per item (a whole PC spec can be pasted into one item).
  **Quantity optional**: blank = counted as 1 for the line total, left blank in the export.
- **P/F** on the account box: **F** (full) when one account pays everything, **P** (partial) on each
  row when it is split over several accounts. Worked out by Greenlight, never typed.

## Import file layout (owner's document, Nov 30, 2026)

**Not a CSV**: a plain text file of fixed-width records, every record exactly **80 characters**
(numbers padded with leading zeros, text padded with trailing spaces). Three record types per PO,
all carrying the **6-digit PO number**:

| Rec | Field | Start/len | Notes |
|---|---|---|---|
| 1 header (one per PO) | type `1` | 1/1 | |
| | PO number | 2/6 | must not already exist; **first digit = last digit of the budget year** (year starts July 1: a PO dated 2026-07-30 is budget year 2026/27 → `7`) |
| | vendor code | 8/10 | must be a valid code in the budget system (4 characters in practice) |
| | date | 18/8 | `YYYYMMDD` |
| | PO description | 26/30 | short summary |
| | department | 56/10 | text |
| | ship-to location | 66/? | not in the document; system's vendor says it starts at 66 (to be checked) — rest is filler |
| 2 account (one or more) | type `2`, PO number | 1/1, 2/6 | |
| | amount | 8/10 | `0000000.00` (decimal point included) |
| | account | 18/36 | text |
| | filler | 54/27 | |
| 3 line (one or more) | type `3`, PO number | 1/1, 2/6 | |
| | description | 8/40 | **40 characters max**: longer text continues on extra lines with quantity 0 and amount 0 |
| | quantity | 48/6 | |
| | unit | 54/4 | e.g. `Each` |
| | dollar amount | 58/10 | `0000000.00` |
| | filler | 68/13 | |

Consequences:
- **Greenlight must supply the PO number** (the file carries it), so the PO number is known
  without reading it back. Needs a safe numbering scheme (see waiting list).
- Line descriptions are word-wrapped into 40-character lines; continuation lines get quantity 0 and
  amount 0. A blank quantity must therefore be exported as 1 (0 means "description only").
- New vendors can't be exported until Purchasing enters their vendor code.
- Multiple accounts per PO: separate type-2 records; the budget system's vendor believes it works
  (to verify with a test import). No P/F in the file (the budget system works it out).
- Text limited to plain characters (curly quotes, accents, line breaks converted).

Owner's answers on the layout (Nov 30, 2026):
- PO numbers: the budget system's screen suggests POs are created when the file is imported; owner
  asking the system's vendor how numbers work (not tested yet).
- **Short title** box on the form, required, 30 characters max → header "PO description".
- Header **department** = department name (English, Science, Technology…), 10 characters max.
- Header **date** = requisition (submitted) date.
- Line **dollar amount** = line total (owner confirming with the vendor).
- **Unit**: always `EA`. **Quantity**: whole numbers only.
- **Test imports**: the system's vendor can import a test file and delete it afterwards.

## Two districts (owner, Dec 1, 2026)

The budget system is **two separate databases**, one per district (BCTS and BCSS), both in AWS and
already reachable from the IIS server. So each requisition belongs to one district, and that
decides which database its vendors/accounts/balances come from and which district's import file it
goes into (PO numbering is per database too). Greenlight already knows districts (`Location.District`,
staff answers carry `district`, district codes in `Students:Match:Districts`). Two connection
strings in the server's settings file, never in the repo.

Owner's answers (Dec 1, 2026):
- **District picked on the form**, but ordering for both districts is the exception: most people
  only get their own district (from their staff record); a short admin-kept list of people may pick
  either: a **per-person admin setting** like Student access (owner confirmed Dec 1), audited.
  Every staff record has a district (owner); a missing one is refused with a plain message.
- Both databases have the **same view names and columns**.
- **Purchasing and the Business Administrator are shared**; **Accounts Payable differs per district**
  (AP step = team chosen by district — the Field Trip template already routes a team by district).
- **Destinations per district**; vendor codes per district (each district's list comes from its own
  database); a new vendor is added only in the requisition's district.

## Waiting on the owner

- Budget system import file layout (Monday).
- After a send-back to an earlier step: do all later steps approve again, or jump back to the
  sender? (owner checking)
- Requisition number format (owner checking with the budget system).
- Dollar thresholds — added later; owner believes the cap is **$12,000** today.
- Views exist (owner, Dec 1): need their names and columns (see the chat request of Dec 1).

## New code needed (rough)

1. Repeating line-item table field (add/remove rows; server-side totals).
2. Budget system connection: vendor search, account search with balance, "Check the connection".
3. Open-requisition amounts subtracted from balances; low-funds warning.
4. Account split (allocation rows that must add up to the grand total).
5. New-vendor details on the form; Purchasing can't approve until the vendor code is entered.
6. Send back to a chosen earlier approval step, then straight back to the sender (today: back to requester only).
7. AP corrects account numbers at their step (changes shown in the timeline).
8. Private (staff-only) notes on a request.
9. Batch CSV export screen; requisitions marked as exported so they aren't sent twice.
