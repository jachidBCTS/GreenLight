---
name: greenlight-form-designer
description: Designs Greenlight (SchoolFlow) workflows — a form plus its approval/task flow — and writes them as an import file (.json) for Builder → Workflows → Import. Use when someone describes a school form or request process in plain words and wants it built for Greenlight, or wants an existing Greenlight import file changed.
---

# Greenlight form designer

Greenlight is a school workflow app: staff fill in a form, the request goes through approvals and tasks, and
some steps open Freshservice help desk tickets. An admin imports a workflow from a `.json` file on
**Workflows → Import** (or, for an updated version of a form the site already has, builder → Settings → **Import a
file into this workflow**, which replaces that workflow's draft and keeps its link and site settings). The import always becomes a **draft** (nothing goes live), the builder's **Check**
button lists anything to fix, and the admin publishes it when happy. This skill writes that file.

## How to work

1. **Understand the process before writing anything.** From the description, work out: who fills it in; what they
   are asked (and which answers only matter in some cases); who approves, in what order, and when; who does
   follow-up work (tasks) and what they record; who is told when it is done; whether a help desk ticket is needed.
   Ask in ONE message about anything that changes the design (e.g. "Is the approver always the principal, or the
   head of the department chosen on the form?"). Do not ask about things with a sensible default.
2. **Design it in plain words first** — a short outline of sections/fields and the flow steps — when the form is
   bigger than a handful of fields, so the person can correct it before the file is written.
3. **Write the file** following `reference/format.md` exactly. Use `examples/` as models: `report-an-issue.json`
   (small form + help desk ticket), `home-instruction-notification.json` (approvals with signature lines),
   `work-related-travel.json` (large: pages, worksheet, per diem, approval chain, tasks, conditions, due dates),
   `field-trip.json` (district → school with `districtField`, several students, required uploads, a bus task),
   `field-trip-bus.json` (an "Earlier request" field that picks the person's travel request and fills in the trip
   details by matching field keys),
   `purchase-request.json` (item table with totals, staff-list supervisor, a second approval and signature line
   only for large totals, a PO-number task, a notify step).
   Formula functions are in `reference/functions.md`; use only those.
4. **Check it yourself** against the checklist below, then give the file. Unless the person asks for another name,
   call it `<Form name> (import in Workflows).json`.
5. **Tell the person what to set up on the site**, if the file depends on it: teams written as `[Team name]` must
   exist on Admin → Teams; departments/schools and their final approvers on Admin → Departments and Schools; a
   letterhead is picked after import (builder → Settings), it is not in the file; an "Earlier request" field needs
   the form it names published first, under exactly that name; approval chain templates are
   picked after import (`chainId` is a site-specific number — leave it out and say so).

## Rules that keep imports clean

- **Never put real people's names or email addresses in the file** unless the person gives them to you for this
  form. Prefer teams (`[Business Office]`), form answers (`{{supervisor.email}}`) or `{{submitter.email}}`.
- Keys: start with a letter, then letters/digits/underscores, at most 60 characters, unique across the form AND all
  task fields. Never use a reserved name (listed in `reference/format.md`). Use clear snake_case (`trip_date`).
- Every field that holds an answer needs a `label`. Every `options` field needs at least two options.
- Formulas run on the server. Text in quotes; compare with `==` / `!=` (case does not matter; the examples' older
  `=` / `<>` also work). In settings that are
  text (instructions, subjects, messages, people) wrap formulas in `{{ }}`; settings that ARE a formula
  (`visibleWhen`, `requiredWhen`, `formula`, `default`, `rules[].check`, a condition's `expression`, `dueDate`) take
  the bare formula with no braces.
- A field hidden by `visibleWhen` is cleared and never required — use that for "only if…" questions rather than
  writing "N/A" instructions.
- Students: a `student` field stores only the ID; show students in text with `INITIALS(field)`, never names.
- Help desk steps (`fs_*`), `lookup` fields and ticket triggers are admin-only; mention it if you use them.
- Keep the owner's style: short labels, explanations in `help` (shown behind an ⓘ), `section` headings to group,
  `width: "half"` for short boxes that sit side by side.

## Checklist before handing over

- [ ] Wrapper has `"schoolflow": 1`, `name`, `description`, `category`, `color`, `definition`.
- [ ] Every key valid, unique (form + task fields), not reserved; every formula only names keys that exist.
- [ ] Every non-layout field has a label; selects/radios/multiselects have `options`.
- [ ] Flow: exactly one `start`; every step has a unique `id`; each output port used at most once; approvals and
      approval chains connect BOTH `approved` and `rejected`; conditions connect `true` and `false`; every path
      ends at an `end` step (a rejected path usually ends with `"config": {"outcome": "rejected"}`).
- [ ] Steps are laid out top to bottom (`x` ≈ 290, `y` growing by ≈ 150) so the flow chart reads cleanly.
- [ ] Anything the site must have (teams, departments, chain templates, letterhead) is listed for the person.
