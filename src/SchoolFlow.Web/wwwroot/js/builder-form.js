// Workflow builder: the Form tab (field list, field settings, table columns, form settings).
// Split out of builder.js (queue #108). builder.js calls SF.builderForm(ctx) once, with the shared helpers and state;
// all text is placed with textContent (through SF.h), never innerHTML.
(function () {
  'use strict';

  window.SF.builderForm = function (ctx) {
    const { FIELD_TYPES, remember, uniqueKey, slug, fieldKeys, autoKeys, state, markDirty, renderAll, body, h,
      issueTargets, LAYOUT, FIELD_GROUPS, openGroups, row, textArea, clean, textInput, select, toggle, api,
      workflowId, rules, numberInput, LOOKUP_SOURCES, formulaInput, COLUMN_TYPES } = ctx;

    // ---- form tab ----------------------------------------------------------------------

    function addField(type) {
      const info = FIELD_TYPES.find((t) => t.type === type);
      const label = type === 'section' ? 'New section' : type === 'page' ? 'Next page' : type === 'worksheet' ? 'Worksheet' : type === 'break' ? 'Line break'
        : type === 'instructions' ? '' : type === 'task_answer' ? 'Filled in later' : 'New ' + info.label.toLowerCase();
      remember();
      const field = { key: uniqueKey(slug(label || type), fieldKeys()), label, type };
      if (type === 'worksheet') field.rows = [{ number: '1.', item: 'Item', description: 'Description' }];
      if (['select', 'radio', 'multiselect'].includes(type)) field.options = ['Option 1', 'Option 2'];
      if (type === 'lookup') field.source = 'departments';
      if (type === 'calculated') field.formula = '';
      if (type === 'table') field.columns = [{ key: 'item', label: 'Item', type: 'text' }, { key: 'qty', label: 'Qty', type: 'number' }];
      autoKeys.add(field);
      const at = state.selField >= 0 ? state.selField + 1 : state.def.form.fields.length;
      state.def.form.fields.splice(at, 0, field);
      state.selField = at;
      markDirty();
      renderAll();
      const first = body.querySelector('.bld-inspector input');
      if (first) { first.focus(); first.select(); }
    }

    function fieldBadges(f) {
      const badges = [];
      if (f.required) badges.push(['Required', 'bad']);
      if (f.requiredWhen) badges.push(['Required when…', 'bad']);
      if (f.visibleWhen) badges.push(['Shown when…', 'info']);
      if (f.type === 'calculated') badges.push(['ƒx', 'ok']);
      if (f.readOnly) badges.push(['Read only', 'muted']);
      if (f.district || f.districtField) badges.push([f.district ? f.district + ' only' : 'By district', 'info']);
      if (f.rules && f.rules.length) badges.push([f.rules.length + ' rule' + (f.rules.length === 1 ? '' : 's'), 'warn']);
      if (f.noCopy && state.def.form.allowCopy) badges.push(['Not copied', 'muted']);
      return badges.map(([text, tone]) => h('span', { class: 'pill tiny ' + tone }, text));
    }

    let fieldList = null;
    function renderFieldList() {
      const fields = state.def.form.fields;
      const bad = issueTargets('form');
      fieldList.textContent = '';
      if (fields.length === 0) {
        fieldList.appendChild(h('div', { class: 'empty small' }, h('p', null, 'Add your first field from the list on the left.')));
        return;
      }
      fields.forEach((f, index) => {
        const info = FIELD_TYPES.find((t) => t.type === f.type) || { label: f.type };
        const card = h('div', {
          class: 'fld-card' + (index === state.selField ? ' selected' : '') + (LAYOUT.includes(f.type) ? ' section' : '') + (bad.has(f.key) ? ' invalid' : '') + (f.width === 'half' ? ' half' : ''),
          draggable: 'true', tabindex: '0',
          onclick: () => { state.selField = index; renderAll(); },
          onkeydown: (e) => { if (e.key === 'Enter' && e.target === card) { state.selField = index; renderAll(); } },
          ondragstart: (e) => { e.dataTransfer.setData('text/plain', String(index)); e.dataTransfer.effectAllowed = 'move'; card.classList.add('dragging'); },
          ondragend: () => card.classList.remove('dragging'),
          ondragover: (e) => { e.preventDefault(); card.classList.add('drop'); },
          ondragleave: () => card.classList.remove('drop'),
          ondrop: (e) => {
            e.preventDefault();
            card.classList.remove('drop');
            const from = Number(e.dataTransfer.getData('text/plain'));
            if (!Number.isInteger(from) || from === index || from < 0 || from >= fields.length) return;
            const [moved] = fields.splice(from, 1);
            fields.splice(index, 0, moved);
            state.selField = index;
            markDirty();
            renderAll();
          },
        },
        h('span', { class: 'fld-grip', 'aria-hidden': 'true' }, '⋮⋮'),
        h('div', { class: 'grow' },
          h('div', { class: 'fld-label' }, f.label || (f.type === 'instructions' && f.help ? f.help.slice(0, 60) + (f.help.length > 60 ? '…' : '') : '(no label)')),
          h('div', { class: 'fld-meta' }, h('span', null, info.label), !LAYOUT.includes(f.type) ? h('code', null, f.key) : null, fieldBadges(f))),
        h('div', { class: 'fld-tools' },
          h('button', { type: 'button', class: 'icon-btn', title: 'Move up', 'aria-label': 'Move up', disabled: index === 0, onclick: (e) => { e.stopPropagation(); moveField(index, -1); } }, '↑'),
          h('button', { type: 'button', class: 'icon-btn', title: 'Move down', 'aria-label': 'Move down', disabled: index === fields.length - 1, onclick: (e) => { e.stopPropagation(); moveField(index, 1); } }, '↓'),
          h('button', { type: 'button', class: 'icon-btn', title: 'Duplicate', 'aria-label': 'Duplicate', onclick: (e) => { e.stopPropagation(); duplicateField(index); } }, '⧉'),
          h('button', { type: 'button', class: 'icon-btn danger', title: 'Delete', 'aria-label': 'Delete', onclick: (e) => { e.stopPropagation(); deleteField(index); } }, '×')));
        fieldList.appendChild(card);
      });
    }

    function moveField(index, delta) {
      remember();
      const fields = state.def.form.fields;
      const [moved] = fields.splice(index, 1);
      fields.splice(index + delta, 0, moved);
      state.selField = index + delta;
      markDirty();
      renderAll();
    }
    function duplicateField(index) {
      remember();
      const fields = state.def.form.fields;
      const copy = JSON.parse(JSON.stringify(fields[index]));
      copy.key = uniqueKey(copy.key, fieldKeys());
      copy.label = (copy.label || '') + ' (copy)';
      fields.splice(index + 1, 0, copy);
      state.selField = index + 1;
      markDirty();
      renderAll();
    }
    function deleteField(index) {
      const fields = state.def.form.fields;
      const key = fields[index].key;
      const used = key && JSON.stringify(Object.assign({}, state.def, { form: { fields: fields.filter((_, i) => i !== index) } }))
        .match(new RegExp('\\b' + key.replace(/[^A-Za-z0-9_]/g, '') + '\\b'));
      if (used && !window.confirm('Other formulas or flow steps mention “' + key + '”. Delete this field anyway?')) return;
      remember();
      fields.splice(index, 1);
      state.selField = Math.min(index, fields.length - 1);
      markDirty();
      renderAll();
    }

    function renderFormTab() {
      const palette = h('aside', { class: 'bld-palette grouped' }, h('h3', null, 'Add a field'),
        FIELD_GROUPS.map((group) => {
          const items = group.types.filter((type) => state.isAdmin || type !== 'lookup').map((type) => FIELD_TYPES.find((t) => t.type === type)).filter(Boolean);
          if (items.length === 0) return null;
          const details = h('details', { class: 'pal-group', open: openGroups.has(group.name) || null },
            h('summary', null, h('span', null, group.name), h('span', { class: 'pal-count' }, String(items.length))),
            h('div', { class: 'pal-items' }, items.map((t) => h('button', { type: 'button', class: 'pal-item', onclick: () => addField(t.type) },
              h('strong', null, t.label), h('small', null, t.hint)))));
          details.addEventListener('toggle', () => { if (details.open) openGroups.add(group.name); else openGroups.delete(group.name); });
          return details;
        }));
      fieldList = h('div', { class: 'fld-list' });
      const center = h('section', { class: 'bld-center' },
        h('div', { class: 'bld-center-head' }, h('h3', null, 'Form fields'), h('span', { class: 'muted small' }, 'Drag to reorder · click to edit')),
        fieldList);
      const inspector = h('aside', { class: 'bld-inspector' });
      body.append(palette, center, inspector);
      renderFieldList();
      const field = state.def.form.fields[state.selField];
      if (field) renderFieldInspector(inspector, field);
      else renderFormSettings(inspector);
    }

    function renderFormSettings(panel) {
      const form = state.def.form;
      panel.append(
        h('h3', null, 'Form settings'),
        h('p', { class: 'muted small' }, 'Select a field to edit it. These settings apply to the whole form.'),
        row('Introduction', textArea(form.intro, (v) => { form.intro = clean(v); }, 4), 'Shown at the top of the form.'),
        row('Submit button text', textInput(form.submitLabel, (v) => { form.submitLabel = clean(v); }, { placeholder: 'Submit' })),
        row('Look', select(form.style || '', [['', 'Standard'], ['paper', 'Paper form — labels beside underlined answers']], (v) => { form.style = clean(v); }),
          'The paper look suits forms staff already know from a printed version. Start the introduction lines with • to show them as notices.'),
        h('h4', { class: 'b-section' }, 'When the form is open'),
        h('div', { class: 'b-pair' },
          row('Opens on', textInput(form.opensOn, (v) => { form.opensOn = clean(v); }, { type: 'date' })),
          row('Closes after', textInput(form.closesOn, (v) => { form.closesOn = clean(v); }, { type: 'date' }))),
        h('p', { class: 'b-help' }, 'Leave both blank for a form that is always open. Outside these dates the form stays on the home page but says when it opens or that it has closed. Requests already submitted carry on as normal.'),
        h('h4', { class: 'b-section' }, 'Building viewers'),
        toggle('Hide from building viewers', form.hideFromBuildingViewers, (v) => { if (v) form.hideFromBuildingViewers = true; else delete form.hideFromBuildingViewers; }),
        h('p', { class: 'b-help' }, 'Secretaries and principals set up under Admin → Building Viewers can read and print every request sent by staff in their buildings. Tick this for forms they should not see, such as HR or personnel forms. Applies once published, to earlier requests too.'),
        h('h4', { class: 'b-section' }, 'Submitting for someone else'),
        row('Who may do it', (() => {
          const box = textInput(form.submitForOthers, (v) => { form.submitForOthers = clean(v); }, { placeholder: 'e.g. secretary@school.org, [Main Office]' });
          box.setAttribute('data-people', 'multi');
          box.setAttribute('autocomplete', 'off');
          return box;
        })(), 'These people can send this form in another staff member\'s name, for example a secretary for the principal. The person named becomes the requester: they are emailed, get every update, and make any changes asked for. Whoever sent it can follow the request while it is open. Emails or [Team name]s, separated by commas. Leave blank and everyone submits only for themselves.'),
        h('h4', { class: 'b-section' }, 'When a request is finished'),
        row('Also email', (() => {
          const box = textInput(form.notifyWhenDone, (v) => { form.notifyWhenDone = clean(v); }, { placeholder: 'e.g. businessoffice@school.org, [Business Office]' });
          box.setAttribute('data-people', 'multi');
          box.setAttribute('autocomplete', 'off');
          return box;
        })(), 'When a request of this form is completed, these people get an email with a link to it, where they can print it or save it as a PDF. They can open that request (read-only). Emails or [Team name]s, separated by commas. The requester always gets their own “Completed” email. Each person\'s email setting (right away or daily summary) is followed.'),
        state.isAdmin
          ? h('div', null,
            row('Save a PDF to a folder', textInput(form.savePdfFolder, (v) => { form.savePdfFolder = clean(v); }, { placeholder: '\\\\imageserver\\ingest\\Greenlight', class: 'mono', spellcheck: 'false' }),
              'When a request is completed, the server saves a PDF of its printout here, for the document repository to pick up. A network share path. The server\'s app pool account needs Modify rights on it; Admin → System check tests that. Leave blank for off. Administrators only.'),
            form.savePdfFolder ? row('PDF file name', textInput(form.savePdfName, (v) => { form.savePdfName = clean(v); }, { placeholder: '{form} - {id} - {requester} - {date}' }),
              'Use {form}, {id}, {title}, {requester}, {department} and {date} (the day it finished, 2026-12-02). An existing file is never replaced: “(2)” is added instead.') : null)
          : form.savePdfFolder ? h('p', { class: 'b-help' }, 'A PDF of each finished request is saved to ' + form.savePdfFolder + ' (set by an administrator).') : null,
        // Queue #122: the request title made from the answers; the form then has no "Request title" box.
        h('h4', { class: 'b-section' }, 'Request title'),
        row('Automatic request title', textInput(form.titlePattern, (v) => { form.titlePattern = clean(v); }, { placeholder: 'Home Instruction – {{INITIALS(student_name)}} – {{campus}}', spellcheck: 'false' }),
          'Leave blank to let people type an optional title. When filled in, the title is made from the answers each time the request is sent or resubmitted, and the form shows no title box. Put field keys and formulas inside {{ }}. The title shows in emails and lists, so a Student field can only be used as initials: {{INITIALS(student_name)}}.'),
        h('h4', { class: 'b-section' }, 'Start from a previous request'),
        row('Can people copy a previous request?', select(form.allowCopy || '', [
          ['', 'No — every request starts blank'],
          ['own', 'Yes — their own previous requests'],
          ['everyone', "Yes — anyone's previous requests"],
        ], (v) => { form.allowCopy = clean(v); renderAll(); }),
        form.allowCopy === 'everyone'
          ? 'Everyone who can open this form can see what others submitted on it (except fields you exclude). Good for yearly requests such as field trips; avoid it for forms with private details.'
          : form.allowCopy === 'own'
            ? 'People see a list of their own earlier requests and can prefill the form from one.'
            : 'Turn this on for forms that are filled in again and again, so people can prefill from an earlier request.'));
      if (form.allowCopy) {
        const excluded = form.fields.filter((f) => f.noCopy).map((f) => f.label || f.key);
        panel.append(h('p', { class: 'b-help' }, excluded.length
          ? 'Not copied: ' + excluded.join(', ') + '. Calculated fields are always worked out fresh.'
          : 'Every answer is copied. To leave one out (a date, a signature tick box…), select the field and tick “Don\'t copy from previous requests”. Calculated fields are always worked out fresh.'));
      }
    }

    /** Location, staff, department and student fields: offer everything, one district, or the district chosen in another field. */
    // Queue #107: "Earlier request". Workflows are kept by name so import files work on any site. Which answers picking a
    // request fills in (same field names) is worked out by the server, for this unsaved form.
    function renderLinkSettings(panel, field) {
      field.link = field.link || { workflows: [] };
      field.link.workflows = field.link.workflows || [];
      const list = h('div', { class: 'b-checks' }, h('p', { class: 'muted small' }, 'Loading forms…'));
      const fills = h('p', { class: 'b-help' });
      const k = field.key || 'field';
      panel.append(
        row('Requests from', list),
        row('Which requests', select(field.link.status || '', [['', 'Any (not cancelled or not approved)'], ['open', 'Still in progress'], ['done', 'Completed']],
          (v) => { field.link.status = clean(v); })),
        fills,
        h('p', { class: 'b-help' }, 'People pick one of their own earlier requests of these forms (ones they sent, or are an approver or task person on), newest first. The server builds the list and checks the pick; nobody can link a request they could not open. '
          + 'Picking one fills in answers whose field name is the same on both forms; people can still change them. In formulas use ' + k + '.trip_name (any field name of the earlier form), '
          + k + '._id (its number), ' + k + '._title, ' + k + '._date and ' + k + '._workflow. The answers are kept as they were when the form was sent. '
          + 'The new request links to the earlier one, and the earlier one lists it under “Linked requests”. Student, file and signature answers are never copied.'));
      api('POST', '/api/builder/' + workflowId + '/link-sources', JSON.parse(JSON.stringify(state.def.form))).then((data) => {
        const items = data.workflows || [];
        const chosen = () => field.link.workflows.map((w) => w.toLowerCase());
        const showFills = () => {
          const picked = items.filter((w) => chosen().includes(w.name.toLowerCase()));
          const keys = [...new Set(picked.flatMap((w) => w.matches))];
          fills.textContent = picked.length === 0 ? 'Choose at least one form.'
            : keys.length ? 'Picking a request fills in: ' + keys.join(', ') + '.' : 'No fields on this form share a name with that form, so picking one fills nothing in (formulas can still read it).';
        };
        list.textContent = '';
        const missing = field.link.workflows.filter((w) => !items.some((i) => i.name.toLowerCase() === w.toLowerCase()));
        items.concat(missing.map((name) => ({ name, matches: [], missing: true }))).forEach((w) => {
          list.append(toggle(w.name + (w.missing ? ' (no published form with this name)' : ''), chosen().includes(w.name.toLowerCase()), (on) => {
            field.link.workflows = field.link.workflows.filter((x) => x.toLowerCase() !== w.name.toLowerCase());
            if (on) field.link.workflows.push(w.name);
            showFills();
          }));
        });
        if (!items.length && !missing.length) list.append(h('p', { class: 'muted small' }, 'No published forms yet.'));
        showFills();
      }).catch((e) => { list.textContent = e.message; });
    }

    function renderDistrictSetting(panel, field, refresh) {
      const mode = field.districtField ? 'field' : field.district ? 'fixed' : '';
      const sources = state.def.form.fields.filter((f) => f.key && f !== field
        && ['select', 'radio', 'text', 'location', 'department', 'staff'].includes(f.type)).map((f) => [f.key, (f.label || f.key) + ' (' + f.key + ')']);
      const noun = field.type === 'staff' ? 'people' : field.type === 'department' ? 'departments and schools' : field.type === 'student' ? 'students' : 'locations';
      panel.append(h('h4', { class: 'b-section' }, 'Which ' + noun),
        row('Offer', select(mode, [['', 'All ' + noun], ['fixed', 'Only one district'], ['field', 'The district chosen in another field']], (v) => {
          if (v === 'fixed') { delete field.districtField; field.district = field.district || 'BCTS'; }
          else if (v === 'field') { delete field.district; field.districtField = field.districtField || (sources[0] ? sources[0][0] : ''); }
          else { delete field.district; delete field.districtField; }
          refresh(); renderAll();
        })));
      if (mode === 'fixed')
        panel.append(row('District', textInput(field.district, (v) => { field.district = v.trim(); refresh(); }, { placeholder: 'e.g. BCTS', maxlength: 40 }),
          field.type === 'staff' ? 'As on the staff list (DistrictShort), e.g. BCTS or BCSS.'
            : field.type === 'department' ? 'As set on Admin → Departments and Schools, e.g. BCTS or BCSS. Those marked “Both” are always offered.'
            : field.type === 'student' ? 'The district on the student roster, e.g. BCTS or BCSS. People still only find the students their own student access allows.'
            : 'As set for each location on Admin → Freshservice Locations, e.g. BCTS or BCSS.'));
      if (mode === 'field')
        panel.append(row('District comes from', select(field.districtField || '', [['', 'Choose a field…']].concat(sources), (v) => { field.districtField = clean(v); refresh(); }),
          'Usually a district question, such as choice buttons with "Bergen County Technical Schools" and "Bergen County Special Services" — the full names and the short codes (BCTS, BCSS) both work. It can also be a location, department or school, or staff field: then its district is used.'));
    }

    // Instructions block (queue #60) and a spot for a later task's answer (queue #61): no answer of their own.
    function renderTextSpotInspector(panel, field, info, refresh) {
      const isText = field.type === 'instructions';
      const keyInput = textInput(field.key, (v) => { field.key = v.trim(); autoKeys.delete(field); refresh(); }, { spellcheck: 'false', class: 'mono' });
      panel.append(
        h('div', { class: 'row-between' }, h('h3', null, info.label),
          h('button', { type: 'button', class: 'btn small', onclick: () => { state.selField = -1; renderAll(); } }, 'Form settings')),
        row(isText ? 'Title (optional)' : 'Label', textInput(field.label, (v) => {
          field.label = v;
          if (autoKeys.has(field)) { field.key = uniqueKey(slug(v || field.type), fieldKeys(field)); keyInput.value = field.key; }
          refresh();
        })),
        row('Key', keyInput, 'Internal name for this ' + (isText ? 'block.' : 'spot.')));
      if (isText) {
        panel.append(row('Text', textArea(field.help, (v) => { field.help = clean(v); refresh(); }, 5),
          'Shown on the form as written, always visible (not behind an ⓘ). Line breaks are kept.'),
          row('Look', select(field.format || '', [['', 'Instructions (blue)'], ['warning', 'Warning (red)']], (v) => { field.format = clean(v); refresh(); }),
            'A red warning still lets the form be sent — use “Show this only when” below to show it only for certain answers. It is left off the printout. To stop the form being sent, use a rule on a field instead.'));
      } else {
        const choices = [['', 'Choose a task answer…']];
        state.def.flow.nodes.filter((n) => n.type === 'task').forEach((n) =>
          (n.fields || []).filter((f) => f.key && !LAYOUT.includes(f.type)).forEach((f) => choices.push([f.key, (n.label || 'Task') + ': ' + (f.label || f.key)])));
        const fromStep = (key) => state.def.flow.nodes.find((n) => n.type === 'task' && (n.fields || []).some((f) => f.key === key));
        panel.append(
          row('Answer from', select(field.source || '', choices, (v) => {
            field.source = clean(v);
            const step = fromStep(v);
            if (step && !field.placeholder) { field.placeholder = 'Filled in by ' + (step.label || 'a later task'); refresh(); renderAll(); return; }
            refresh();
          }), choices.length === 1 ? 'Add a Task step with fields on the Flow tab first.' : null),
          row('Shown on the form', textInput(field.placeholder, (v) => { field.placeholder = clean(v); refresh(); }, { placeholder: 'Filled in later' }),
            'Grey text people see here while filling in the form.'),
          row('Width', select(field.width || '', [['', 'Full width'], ['half', 'Half width (side by side)']], (v) => { field.width = clean(v); refresh(); })),
          h('p', { class: 'b-help' }, 'Keeps a place on the form for something a Task step fills in later, such as a PO number from the business office. The request page and the printout show the task\'s answer here (and not again under the task) once the task is done.'));
      }
      panel.append(row('Show this only when', rules.condition(field.visibleWhen, (v) => { field.visibleWhen = clean(v); refresh(); },
        { placeholder: 'Always shown. e.g. kind == "Software"', empty: 'Always shown.' })));
    }

    function renderFieldInspector(panel, field) {
      const refresh = () => renderFieldList();
      const info = FIELD_TYPES.find((t) => t.type === field.type) || { label: field.type };
      if (field.type === 'instructions' || field.type === 'task_answer') { renderTextSpotInspector(panel, field, info, refresh); return; }
      if (field.type === 'break') {
        panel.append(
          h('div', { class: 'row-between' }, h('h3', null, info.label),
            h('button', { type: 'button', class: 'btn small', onclick: () => { state.selField = -1; renderAll(); } }, 'Form settings')),
          toggle('Draw a line across', field.format === 'line', (v) => { field.format = v ? 'line' : null; refresh(); }),
          h('p', { class: 'b-help' }, 'The field after this one starts on a new line, even if it is half width and there is room beside the one before. Tick “Draw a line across” to also show a thin dividing line. People filling in the form see nothing else.'));
        return;
      }
      const isSheet = field.type === 'worksheet';
      const isPage = field.type === 'page' || isSheet;   // layout-only: no logic settings
      const isSection = field.type === 'section' || isPage;
      const isCalc = field.type === 'calculated';
      const keyInput = textInput(field.key, (v) => { field.key = v.trim(); autoKeys.delete(field); refresh(); }, { spellcheck: 'false', class: 'mono' });

      panel.append(
        h('div', { class: 'row-between' }, h('h3', null, info.label),
          h('button', { type: 'button', class: 'btn small', onclick: () => { state.selField = -1; renderAll(); } }, 'Form settings')),
        row(isSheet ? 'Title' : isPage ? 'Page title' : isSection ? 'Heading' : 'Label', textInput(field.label, (v) => {
          field.label = v;
          if (autoKeys.has(field)) { field.key = uniqueKey(slug(v), fieldKeys(field)); keyInput.value = field.key; }
          refresh();
        })),
        row('Key', keyInput, isSection ? 'Internal name for this heading.' : 'The name formulas use for this field. Letters, digits and underscores.'),
        row('Help text', textInput(field.help, (v) => { field.help = clean(v); })));

      if (['text', 'textarea', 'number', 'currency', 'email', 'phone', 'lookup'].includes(field.type) && field.source !== 'departments')
        panel.append(row('Placeholder', textInput(field.placeholder, (v) => { field.placeholder = clean(v); })));
      if (field.type === 'text')
        panel.append(toggle('Suggest addresses as people type', field.suggest === 'address', (v) => { if (v) field.suggest = 'address'; else delete field.suggest; refresh(); }),
          h('p', { class: 'b-help' }, 'Lists matching street addresses (from OpenStreetMap) under the box after a few characters, nearby ones first. Picking one fills the box; anything typed is still accepted.'),
          toggle('Suggest international per diem places', field.suggest === 'foreign_place', (v) => { if (v) field.suggest = 'foreign_place'; else delete field.suggest; refresh(); }),
          h('p', { class: 'b-help' }, 'Lists places outside the US that have State Department per diem rates (“Paris, France”), for a per diem field\'s outside-the-US destination. The list updates automatically each month.'));

      if (isSheet) {
        const toText = (rows) => (rows || []).map((r) => [r.number || '', r.item || '', r.description || '', r.cost || ''].join(' | ')).join('\n');
        const fromText = (text) => text.split('\n').filter((l) => l.trim()).map((l) => {
          const [number, item, description, cost] = l.split('|').map((p) => p.trim());
          const r = {};
          if (number) r.number = number;
          if (item) r.item = item;
          if (description) r.description = description;
          if (cost) r.cost = cost;
          return r;
        });
        panel.append(
          row('Rows', textArea(toText(field.rows), (v) => { field.rows = fromText(v); refresh(); }, 12),
            'One row per line, in four parts separated by | :  number | item | description | cost field.'),
          h('p', { class: 'b-help' }, 'A worksheet arranges other fields of this form in a table, like the cost sheet on a paper form. Add those fields to the form as usual (number, currency, calculated…), then name them here: put a field inside the description by writing its key in braces, for example  # of nights {nights} x {rate} / night , and put the key of the field for the last column (often a calculated one) in the fourth part. Each field can be used once. A tick box can have a row of its own, e.g.  | | {conference_hotel} | . A last line such as  | | Total: | total  makes a total row.'));
        return;
      }
      if (isPage)
        panel.append(h('p', { class: 'b-help' }, 'Everything below this starts a new page. People move between pages with Next and Back, and each page is checked before they go on. The title is shown in the step list at the top of the form.'));
      if (field.type === 'student')
        panel.append(h('p', { class: 'b-help' }, 'The person searches the student roster by name or ID. Only staff an admin has given student access (Admin → Student access) can fill this in, and only they see the student on the request afterwards — everyone else sees “Restricted”. In formulas and messages use ' + (field.key || 'field') + '.name, .id, .school, .grade and .academy. Be careful: anything you put in a ticket, email or approval message is seen by whoever receives it, with or without student access.'));
      if (field.type === 'request') renderLinkSettings(panel, field);
      if (field.type === 'perdiem') {
        const pick = (types) => [['', 'Choose a field…']].concat(state.def.form.fields
          .filter((f) => f.key && f !== field && types.includes(f.type)).map((f) => [f.key, (f.label || f.key) + ' (' + f.key + ')']));
        field.perDiem = field.perDiem || {};
        panel.append(
          row('Destination ZIP code field', select(field.perDiem.zip || '', pick(['text', 'number']), (v) => { field.perDiem.zip = clean(v); refresh(); })),
          row('Destination outside the US field (optional)', select(field.perDiem.place || '', pick(['text']), (v) => { field.perDiem.place = clean(v); refresh(); })),
          h('div', { class: 'b-pair' },
            row('First day of travel', select(field.perDiem.from || '', pick(['date']), (v) => { field.perDiem.from = clean(v); refresh(); })),
            row('Last day of travel', select(field.perDiem.to || '', pick(['date']), (v) => { field.perDiem.to = clean(v); refresh(); }))),
          h('p', { class: 'b-help' }, 'Looks up GSA\'s per diem rates for the ZIP code and dates: ' + (field.key || 'field') + '.meals (meals & incidentals a day), .first_last_day (75% for the first and last day of travel) and .lodging (the highest nightly hotel limit for the months of the stay). Use them in calculated fields and checks, e.g. lodging_rate <= ' + (field.key || 'field') + '.lodging. If GSA cannot be reached, the standard rate under Admin → Rates is used and the request is marked so the business office checks it. '
            + 'With a field for a destination outside the US (a text field with “Suggest international per diem places” on), the U.S. State Department\'s rates are used instead whenever that field is filled in (they update automatically each month; an upload under Admin → Rates is the backup). Show the ZIP code and outside-the-US fields by turns.'));
      }
      if (field.type === 'signature')
        panel.append(h('p', { class: 'b-help' }, 'The person types their full name to sign. The request already records who submitted it and when; this adds their explicit agreement. It is never copied from a previous request.'));
      if (field.type === 'time')
        panel.append(h('p', { class: 'b-help' }, 'Stored as 24-hour text such as 14:30, so formulas can compare times: ' + (field.key || 'field') + ' >= "08:00".'));
      if (field.type === 'department')
        panel.append(h('p', { class: 'b-help' }, 'People choose from the departments and schools admins have set up (Admin → Departments and Schools). The request is filed under it, and an “Approval chain” flow step can add its final approver. Under “Which departments and schools” the list can follow the district chosen on the form.'));
      if (field.type === 'location')
        panel.append(h('p', { class: 'b-help' }, 'People choose from the school\'s locations (Admin → Freshservice Locations, which can be synced from Freshservice). In formulas use ' + (field.key || 'field') + '.name.'));
      if (field.type === 'attachments')
        panel.append(
          row('Most files allowed', numberInput(field.maxFiles, (v) => { field.maxFiles = v === null ? null : Math.max(1, Math.min(20, Math.round(v))); }, { min: 1, max: 20, step: 1, placeholder: '5' })),
          h('p', { class: 'b-help' }, 'People can upload PDFs, images, Word, Excel, PowerPoint and text files. Files show on the request for the requester, approvers and builders. To send them to Freshservice, tick “Attach the request\'s files” on a Create ticket step.'));
      if (field.type === 'approval_chain')
        panel.append(h('p', { class: 'b-help' }, 'People pick a saved chain or list their own approvers in order. Add an “Approval chain” step to the flow and point it at this field to run it.'));

      if (!isSection && !['table', 'textarea', 'approval_chain', 'attachments'].includes(field.type))
        panel.append(row('Width', select(field.width || '', [['', 'Full width'], ['half', 'Half width (side by side)']], (v) => { field.width = clean(v); refresh(); })));

      if (['select', 'radio', 'multiselect'].includes(field.type))
        panel.append(row('Options', textArea((field.options || []).join('\n'), (v) => {
          field.options = v.split('\n').map((o) => o.trim()).filter(Boolean);
        }, 5), 'One option per line.'));

      if (field.type === 'number' || field.type === 'currency')
        panel.append(h('div', { class: 'b-pair' },
          row('Minimum', numberInput(field.min, (v) => { field.min = v; }, { step: 'any' })),
          row('Maximum', numberInput(field.max, (v) => { field.max = v; }, { step: 'any' }))));

      if (field.type === 'lookup')
        panel.append(row('Look up', select(field.source, LOOKUP_SOURCES, (v) => { field.source = v; }), 'Choices are loaded live from Freshservice. In formulas use ' + (field.key || 'field') + '.name or .id.'));

      if (isCalc) {
        panel.append(
          row('Calculation', rules.calc(field.formula, (v) => { field.formula = v; refresh(); }, { rows: 4, placeholder: 'e.g. quantity * unit_price' }),
            'Recalculated whenever the fields it uses change.'),
          h('div', { class: 'b-pair' },
            row('Show as', select(field.format || '', [['', 'Automatic'], ['number', 'Number'], ['currency', 'Currency ($)']], (v) => { field.format = clean(v); })),
            row('Decimal places', numberInput(field.decimals, (v) => { field.decimals = v === null ? null : Math.max(0, Math.min(10, Math.round(v))); }, { min: 0, max: 10, step: 1 }))));
      }

      if (field.type === 'table') renderColumnsEditor(panel, field);

      if (!isSection && !isCalc && !['table', 'lookup', 'department', 'approval_chain', 'location', 'attachments', 'perdiem', 'request'].includes(field.type))
        panel.append(row('Default value (formula)', formulaInput(field.default, (v) => { field.default = clean(v); refresh(); }, { placeholder: field.type === 'date' ? 'TODAY()' : field.type === 'staff' ? 'submitter.email' : 'e.g. submitter.email' }),
          'Worked out once when the form opens. Put plain text in quotes.' + (field.type === 'staff' ? ' For the person filling in the form, use submitter.email.' : '')));

      if (['location', 'staff', 'department', 'student'].includes(field.type)) renderDistrictSetting(panel, field, refresh);

      if (!isSection && !isCalc && field.type !== 'perdiem') {
        panel.append(toggle('Read only — people cannot change it', field.readOnly === true, (v) => { if (v) field.readOnly = true; else delete field.readOnly; refresh(); renderAll(); }));
        if (field.readOnly)
          panel.append(h('p', { class: 'b-help' }, field.default
            ? 'Shown greyed out with its default value. The server fills it in, so it cannot be changed in the browser, and a request sent back for changes keeps the value it was first submitted with.'
            : 'Give it a default value above (for example TODAY() for the date of the request), or it will always be blank.'));
      }

      // ---- logic ----
      if (isPage) return;
      panel.append(h('h4', { class: 'b-section' }, 'Logic'));
      panel.append(row('Show this ' + (isSection ? 'heading' : 'field') + ' only when', rules.condition(field.visibleWhen, (v) => { field.visibleWhen = clean(v); refresh(); },
        { placeholder: 'Always shown. e.g. kind == "Software"', empty: 'Always shown.' }), isSection ? null : 'While hidden, the field is cleared and never required.'));

      if (!isSection && !isCalc && state.def.form.allowCopy)
        panel.append(toggle("Don't copy from previous requests", field.noCopy, (v) => { if (v) field.noCopy = true; else delete field.noCopy; refresh(); }),
          h('p', { class: 'b-help' }, 'When someone starts from a previous request, this field stays blank (or takes its default) and its old answer is not shown.'));

      if (!isSection && !isCalc) {
        panel.append(
          toggle('Always required', field.required, (v) => { field.required = v; refresh(); }),
          row('Required when', rules.condition(field.requiredWhen, (v) => { field.requiredWhen = clean(v); refresh(); },
            { placeholder: 'e.g. total >= 500', empty: field.required ? 'Always required (see above).' : 'Never, unless "Always required" is ticked.' })));
        if (field.type === 'perdiem')
          panel.append(h('p', { class: 'b-help' }, 'Required here means GSA\'s own rates for the travel dates are needed (for example "Required when" meals or a hotel are claimed: '
            + 'meal_days > 0 || lodging_nights > 0). A trip in a year GSA has not published yet (rates come out each August) then cannot be submitted.'));

        const rulesBox = h('div', { class: 'b-rules' });
        const renderRules = () => {
          rulesBox.textContent = '';
          (field.rules || []).forEach((rule, i) => {
            rulesBox.appendChild(h('div', { class: 'b-rule' },
              h('div', { class: 'row-between' }, h('span', { class: 'b-label' }, 'Must be true'),
                h('button', { type: 'button', class: 'icon-btn danger', 'aria-label': 'Remove rule', onclick: () => { field.rules.splice(i, 1); if (!field.rules.length) delete field.rules; markDirty(); renderRules(); refresh(); } }, '×')),
              rules.condition(rule.check, (v) => { rule.check = v; }, { placeholder: 'e.g. ' + (field.key || 'value') + ' <= 100', defaultCode: field.key }),
              row('Message if not', textInput(rule.message, (v) => { rule.message = v; }, { placeholder: 'Shown to the person filling in the form' }))));
          });
          rulesBox.appendChild(h('button', { type: 'button', class: 'btn small', onclick: () => {
            field.rules = field.rules || [];
            field.rules.push({ check: '', message: '' });
            markDirty(); renderRules(); refresh();
          } }, '+ Add validation rule'));
        };
        renderRules();
        panel.append(h('h4', { class: 'b-section' }, 'Validation rules'), rulesBox);
      }
    }

    function renderColumnsEditor(panel, field) {
      field.columns = field.columns || [];
      const box = h('div', { class: 'b-columns' });
      const render = () => {
        box.textContent = '';
        field.columns.forEach((col, i) => {
          const taken = () => field.columns.filter((c) => c !== col).map((c) => c.key);
          const keyInput = textInput(col.key, (v) => { col.key = v.trim(); autoKeys.delete(col); }, { spellcheck: 'false', class: 'mono' });
          const extra = h('div');
          const renderExtra = () => {
            extra.textContent = '';
            if (col.type === 'select') extra.append(row('Options', textArea((col.options || []).join('\n'), (v) => { col.options = v.split('\n').map((o) => o.trim()).filter(Boolean); }, 3), 'One per line.'));
            if (col.type === 'calculated') extra.append(
              row('Calculation', rules.calc(col.formula, (v) => { col.formula = v; }, { columns: field.columns, extra: field.columns.map((c) => (c.key || '').toLowerCase()), placeholder: 'e.g. qty * unit_price' }),
                'Use the other column keys for values in the same row.'),
              h('div', { class: 'b-pair' },
                row('Show as', select(col.format || '', [['', 'Automatic'], ['number', 'Number'], ['currency', 'Currency ($)']], (v) => { col.format = clean(v); })),
                row('Decimals', numberInput(col.decimals, (v) => { col.decimals = v === null ? null : Math.max(0, Math.min(10, Math.round(v))); }, { min: 0, max: 10, step: 1 }))));
            if (col.type !== 'calculated') extra.append(toggle('Required in every row', col.required, (v) => { col.required = v; }));
          };
          renderExtra();
          box.appendChild(h('div', { class: 'b-column' },
            h('div', { class: 'row-between' }, h('strong', null, 'Column ' + (i + 1)),
              h('span', null,
                h('button', { type: 'button', class: 'icon-btn', 'aria-label': 'Move column left', disabled: i === 0, onclick: () => { field.columns.splice(i - 1, 0, field.columns.splice(i, 1)[0]); markDirty(); render(); } }, '↑'),
                h('button', { type: 'button', class: 'icon-btn danger', 'aria-label': 'Remove column', onclick: () => { field.columns.splice(i, 1); markDirty(); render(); } }, '×'))),
            h('div', { class: 'b-pair' },
              row('Label', textInput(col.label, (v) => {
                col.label = v;
                if (autoKeys.has(col)) { col.key = uniqueKey(slug(v), taken()); keyInput.value = col.key; }
              })),
              row('Key', keyInput)),
            row('Type', select(col.type, COLUMN_TYPES, (v) => { col.type = v; if (v === 'select' && !col.options) col.options = ['Option 1']; renderExtra(); })),
            extra));
        });
        box.appendChild(h('button', { type: 'button', class: 'btn small', onclick: () => {
          const col = { key: uniqueKey('column', field.columns.map((c) => c.key)), label: 'New column', type: 'text' };
          autoKeys.add(col);
          field.columns.push(col);
          markDirty(); render();
        } }, '+ Add column'));
      };
      render();
      panel.append(h('h4', { class: 'b-section' }, 'Columns'), box,
        h('div', { class: 'b-pair' },
          row('Minimum rows', numberInput(field.minRows, (v) => { field.minRows = v === null ? null : Math.max(0, Math.round(v)); }, { min: 0, step: 1 })),
          row('Maximum rows', numberInput(field.maxRows, (v) => { field.maxRows = v === null ? null : Math.max(1, Math.round(v)); }, { min: 1, step: 1 }))),
        h('p', { class: 'b-help' }, 'Total a column from another field with SUM(' + (field.key || 'table') + '.column_key).'));
    }

    return { renderFormTab };
  };
})();
