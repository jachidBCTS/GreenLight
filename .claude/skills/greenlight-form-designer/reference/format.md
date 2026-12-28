# Greenlight import file format

One JSON object. Unknown properties are ignored; leave out anything you do not need (blank = the default).

```json
{
  "schoolflow": 1,
  "name": "Field Trip Request",
  "description": "Shown on the Home page card.",
  "category": "Trips",
  "color": "green",
  "definition": {
    "trigger": { "type": "form" },
    "form": { "fields": [ ... ], "submitLabel": "Submit" },
    "flow": { "nodes": [ ... ], "edges": [ ... ] }
  }
}
```

- `color`: one of `indigo`, `blue`, `teal`, `green`, `amber`, `rose`, `violet`, `slate`.
- `category`: the Home page group (should match one on Admin → Categories; otherwise it shows as "not in the list").
- `trigger.type`: `"form"` (someone submits the form — almost always) or `"ticket"` (a Freshservice ticket event;
  admin-only; `trigger.condition` is a formula such as `ticket.priority >= 3`).

## Form settings (`definition.form`)

| Property | Meaning |
|---|---|
| `fields` | The questions, in order (below). At most 275. |
| `submitLabel` | Text on the submit button (default "Submit"). |
| `intro` | Text shown above the form. |
| `style` | `""` standard, or `"paper"` (labels beside underlined answers, like a printed form). |
| `allowCopy` | `""` off, `"own"` (start from one's own earlier request) or `"everyone"`. |
| `notifyWhenDone` | Emails / `[Team name]`s, comma-separated, emailed a link when a request is finished. |
| `submitForOthers` | Emails / `[Team name]`s, comma-separated, who may submit this form for another staff member (a secretary for the principal). The person named becomes the requester (`submitter`). Leave out unless asked for. |
| `opensOn`, `closesOn` | `"yyyy-MM-dd"`: the form only takes requests between these days. |
| `savePdfFolder`, `savePdfName` | Admin-only: save a PDF to a network share (`\\server\share\…`); name pattern with `{form} {id} {title} {requester} {department} {date}`. Usually leave out. |

Every form also has a built-in optional "Request title" box; do not add one.

## Fields

Common properties:

| Property | Meaning |
|---|---|
| `key` | Name formulas and steps use. Letter first, then letters/digits/underscores, ≤ 60 chars, unique. |
| `label` | The question. Required for every field that holds an answer. |
| `type` | See the table below. |
| `help` | Explanation, shown behind an ⓘ next to the label. |
| `placeholder` | Grey hint inside the empty box. |
| `width` | `"half"` = two side by side; leave out for full width. |
| `required` | `true` = must be answered. |
| `requiredWhen` | Formula; required while true. |
| `visibleWhen` | Formula; shown (and kept) only while true. Hidden answers are cleared and never required. |
| `default` | Formula giving the starting value, e.g. `TODAY()`, `submitter.email`, `'In the US'` (text in quotes). |
| `readOnly` | `true` = always the `default` value, worked out by the server; the person cannot change it. Needs a `default`. |
| `options` | List of choices for `select`, `radio`, `multiselect`. |
| `min`, `max` | For `number`/`currency`. |
| `decimals`, `format` | For `calculated` (and calculated table columns): `decimals` rounds the value; `format` `"currency"` shows it as money, `"number"` as a plain number, blank = automatic. Use both for money: `"format": "currency", "decimals": 2`. |
| `rules` | `[{ "check": "formula that must be true", "message": "shown when it is not" }]`; skipped while the field is empty. |
| `noCopy` | `true` = never copied from a previous request (when `allowCopy` is on). |

Field types:

| `type` | What it is | Notes / extra properties |
|---|---|---|
| `text` | One line of text | `suggest`: `"address"` (street address suggestions) or `"foreign_place"` (cities with State Dept per diem rates). |
| `textarea` | Several lines | |
| `email` | Email address | |
| `phone` | Phone number | |
| `number` | Number | `min`, `max` |
| `currency` | Money | `min`, `max` |
| `date` | Date | Value `yyyy-MM-dd`. `default: "TODAY()"`. |
| `time` | Time | 24-hour text `"14:30"`, so `start_time < "12:00"` works. |
| `select` | Dropdown | `options` |
| `radio` | Choice buttons | `options` |
| `multiselect` | Tick several | `options`; the answer is a list: `CONTAINS(days, "Friday")`. |
| `checkbox` | One tick box | true/false. |
| `calculated` | Worked out, read only | `formula` (required), `format`, `decimals`. |
| `signature` | Signature line | The person types their name to sign. An `approval` step's `signs` (or an approval chain's `signs.N`) makes it the approver's line instead: the requester cannot fill it, it is never required of them, and approving signs it. Such a line may have `visibleWhen` (e.g. only for large totals) — do not mark it `required`. |
| `attachments` | File upload | `maxFiles` (1–20, default 5). `required: true` = at least one file. |
| `staff` | A person from the district's staff list | Answer `{email, name, title, location, department, district}`: use `{{supervisor.email}}` in steps. `default: "submitter.email"` = the person filling in. `district` / `districtField` (below). |
| `department` | Department or school (Admin → Departments and Schools) | Answer `{id, name}`. Files the request under it; an approval chain can add its final approver. `district` / `districtField`. |
| `location` | A building (Admin → Freshservice Locations) | Answer `{id, name}`: `{{location.name}}`. `district` / `districtField`. |
| `student` | ONE student, picked by name/ID | Stores ONLY the ID; needs student access on the site. Show with `INITIALS(field)`. For several students use several `student` fields (`student_1` required, `student_2`… optional, `width: "half"`); `INITIALS(student_1, student_2)` gives "R.J. and A.B.". A table column cannot be a student. `district` / `districtField` (below). |
| `request` | One of the person's own earlier requests ("Earlier request") | `link: { "workflows": ["<exact workflow name>"], "status": "any" }` — workflows by NAME (never a number; the names must match published forms on the site, else the checker refuses to publish). `status`: `any` (default: all but cancelled/not approved), `open` (still in progress) or `done` (completed). The list shows only requests the person sent or is on, newest first. Picking one fills in fields with the SAME key on both forms (same type, or a text box taking text/choice/email) — so reuse the other form's keys (e.g. `event_title`, `from_date`); people can still change them. Formulas read the earlier answers: `travel.event_title`, `travel._id` (its number), `travel._title`, `travel._date`, `travel._workflow`; kept as they were when sent. Student, file and signature answers are never copied (`noCopy` does not matter here). Not allowed in task fields or table columns. See `field-trip-bus.json`. |
| `approval_chain` | The requester lists approvers in order | Used by an `approval_chain` step with `chainSource: "field"`. |
| `perdiem` | Federal meal and hotel rates | `perDiem: { "zip": key, "place": key, "from": key, "to": key }` — ZIP text field, optional foreign-place text field (`suggest: "foreign_place"`), first and last travel dates. Values: `gsa.meals`, `gsa.lodging`, `gsa.first_last_day` (see the travel example). |
| `table` | Rows the person adds | `columns`: `[{key,label,type,required,options,formula,decimals,format}]`, column types `text number currency date select checkbox calculated`; `minRows`, `maxRows`. Column formulas use other column keys; outside, `SUM(items.line_total)`, `COUNT(items)`. |
| `lookup` | Freshservice list (admin-only) | `source`: `departments`, `locations`, `requesters`, `my_assets`, `groups`. Prefer `department`/`location`/`staff` fields. |
| `section` | Heading | `label`; holds no answer. |
| `instructions` | Always-visible text block | Text in `help`, optional bold title in `label`; `visibleWhen` allowed. `format: "warning"` draws it in red as a warning that does **not** block sending (e.g. with `visibleWhen` for "this case needs its own request"); left off the printout. A rule blocks instead. |
| `break` | Next field starts on a new line | `format: "line"` draws a thin line. |
| `page` | Starts a new page of the form | `label` = page title. Do not end the form with one. |
| `worksheet` | Arranges other fields as a cost table | `rows: [{number, item, description, cost}]`; `description` can hold other fields as `{field_key}`, `cost` is a field key. Only `text number currency calculated date time select checkbox` fields can go inside; each field in one place only. Max 60 rows. See the travel example. |
| `task_answer` | A spot showing a later task's answer | `source` = the task field's key. |

**District settings** (`staff`, `department`, `location`, `student`): `district: "BCTS"` limits the list to one district, or
`districtField: "<key>"` follows the district chosen in another field — a choice question whose options are the
district names ("Bergen County Technical Schools" / "Bergen County Special Services", or the codes BCTS / BCSS), or
a staff/location/department answer. Departments and schools marked "Both" are always offered. Use only one of the two.

**Reserved names** (never a key): `submitter ticket approval approvals run event chain attachments rates task
_previous _restart _signatures _signedat _title _for true false null blank and or not`.

## Formulas

- Field by key: `quantity * unit_price`. Empty (or hidden) counts as 0 in maths and as empty text; a comparison with
  an empty date is false. Use `ISBLANK(x)` to test for "not answered".
- `+ - * / % ^`, compare `== != < > <= >=` (`=` and `<>` also work; prefer `==` / `!=`), combine `and or not`
  (or `&& || !`), text in 'single' or "double" quotes, join with `&`. Text comparisons ignore upper/lower case;
  `time` answers compare as text, so `return_time > depart_time` works.
- Parts of answers: `department.name`, `location.name`, `supervisor.email`, `items.line_total` (a column as a list).
- Always available: `submitter.name`, `submitter.email`; in flow steps `run.id`, `approval.by`, `approval.comment`,
  `approval.approved` (after an approval), `ticket.id`, `ticket.status` (after a ticket exists); `rates.<key>` for
  rates kept on Admin → Rates (e.g. `rates.mileage`); task answers by their keys once the task is done.
- Placeholders in text settings: `Trip to {{destination}} on {{TEXT(trip_date, "MMM d, yyyy")}}`,
  money `{{TEXT(total, "C2")}}`, lists `{{JOIN(paid_by, ", ")}}`.
- Functions: `reference/functions.md` only.

## Flow (`definition.flow`)

`nodes`: `{ "id", "type", "label", "x", "y", "config": { … } }`; all `config` values are strings (numbers too:
`"remindDays": "0"`). A task's `fields`, a memo's `memo` and a help desk step's `customFields` sit NEXT TO `config`
on the node, not inside it (see the examples). Leave out empty `config` / `customFields`.
`edges`: `{ "from": id, "port": "...", "to": id }`. Ports: `condition` → `true`/`false`; `approval` and
`approval_chain` → `approved`/`rejected`; `end` → none; every other step → `next`. Each port has at most one
edge leaving it, but a step may have many edges coming in — e.g. one shared "Not approved" `end` for every rejection.

**Who is told automatically:** approvers and task assignees when it is their turn; the requester when the request is
completed, not approved or sent back. Nobody is told a task's answers — add a `notify` step to pass on details
(e.g. the bus company and confirmation number).

**People settings** (`approvers`, `assignees`, `to`, `reviewers`, `escalateTo`, `dueNotify`): emails separated by
commas, `[Team name]` (a team on Admin → Teams), or `{{formula}}` giving addresses, e.g. `{{submitter.email}}`,
`{{supervisor.email}}`, `{{IF(district == 'Bergen County Technical Schools', '[Office (BCTS)]', '[Office (BCSS)]')}}`.

**Follow-up settings** (approval, approval_chain, task, memo with reviewers): `remindDays` (school days; `"0"` = none;
blank = site default), `escalateDays`, `escalateTo`, `dueDate` (bare formula giving a date, e.g.
`DATEADD(to_date, 21)`), `dueNotify`.

| `type` | Does | `config` |
|---|---|---|
| `start` | Where the flow begins (exactly one) | — |
| `condition` | Yes/No branch | `expression`: bare formula, e.g. `total >= 500` |
| `approval` | One approval | `approvers`; `rule` `""` (any one) or `"all"`; `instructions` (text with `{{ }}`); `signs`: key of a `signature` field the approver signs by approving; follow-up settings |
| `approval_chain` | Several approvals in order; also the way to get "the chosen department's/school's final approver" (`chainSource: ""` + `departmentSource: "field"` = only that final approver; if the department has none set, the request stops with an error telling an admin to set one) | `chainSource`: `""` (none), `"field"` (+ `chainField` = an `approval_chain` field) or `"template"` (+ `chainId`, site-specific — leave for the admin); `departmentSource`: `""`, `"field"` (+ `departmentField` = a `department` field) or `"fixed"` (+ `departmentId`, site-specific); `signs.1` … `signs.8`, `signs.final` = signature field keys; `instructions`; follow-up settings |
| `task` | Someone does something and records it | `assignees`, `instructions`; node property `fields` = a list of fields (types `text textarea email number currency date time phone select radio multiselect checkbox calculated attachments section staff signature`); their keys must not clash with form keys; follow-up settings |
| `notify` | Extra email + in-app notice | `to`, `subject`, `message` (requesters/approvers are already told about approvals and completion) |
| `memo` | Makes a printable interoffice memo | node property `memo`: `{ heading, subheading, toPeople, to, fromPeople, from, date, re, approvedBy, approvedLabel, paragraphs: [{ "text": "...", "when": "formula" }] }` (texts take `{{ }}`; `approvedBy` = an approval step id, or `chainStepId:1` … `:final`); `config.reviewers` + `config.instructions` to have someone check the wording first |
| `set_variable` | Works out a value for later steps | `name`, `expression` (bare formula) |
| `fs_create_ticket` | Opens a help desk ticket (admin) | `subject`, `description`, `requesterEmail`, `cc`, `priority` `"1"`–`"4"`, `status` `"2"` Open, `category`, `subCategory`, `itemCategory`, `tags`, `attachFiles` `"true"`; node property `customFields` `{ "Freshservice field label": "{{template}}" }` |
| `fs_service_request` | Service catalog request (admin) | `itemId`, `requesterEmail`, `quantity`, `attachFiles`; `customFields` |
| `fs_update_ticket` | Changes a ticket (admin) | `ticketId` (blank = this request's ticket), `status`, `priority`, `groupId`, `responderId`; `customFields` |
| `fs_add_note` | Note on a ticket (admin) | `ticketId`, `body`, `visibility` `private`/`public` |
| `fs_lookup` | Looks something up (admin) | `kind` `requester`/`ticket`, `value`, `saveAs` |
| `wait_ticket` | Waits for a ticket change (admin) | `ticketId`, `until` (bare formula, e.g. `IN(ticket.status, 4, 5)`) |
| `end` | Finishes the request | `outcome`: blank = Completed, `"rejected"` = Not approved |

Layout: put `start` at `x: 290, y: 40` and each following step about 150 lower; side branches at `x` ± 260.
