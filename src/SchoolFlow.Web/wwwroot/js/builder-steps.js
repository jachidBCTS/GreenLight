// Workflow builder: the settings panel of a step on the Flow tab (approvals, tasks, emails, help desk steps).
// Split out of builder.js (queue #108). builder.js calls SF.builderSteps(ctx) once, with the shared helpers and state;
// all text is placed with textContent (through SF.h), never innerHTML.
(function () {
  'use strict';

  window.SF.builderSteps = function (ctx) {
    const { h, markDirty, formulaInput, NODE_INFO, state, select, renderAll, row, textInput, siteRemind,
      siteEscalate, isFormTrigger, toggle, rules, api, autoKeys, uniqueKey, slug, TASK_FIELD_TYPES,
      numberInput, textArea, clean, nodeEls, nodeSummary, drawEdges, duplicateNode, removeNode } = ctx;

    function lookupSelect(source, value, onChange, noneLabel) {
      const wrap = h('div', { class: 'b-lookup' });
      const custom = h('input', { type: 'text', placeholder: 'ID or {{formula}}', value: value || '', hidden: true });
      const sel = h('select', null, h('option', { value: '' }, 'Loading…'));
      sel.disabled = true;
      custom.addEventListener('input', () => { onChange(custom.value); markDirty(); });
      sel.addEventListener('change', () => {
        if (sel.value === '__custom') { custom.hidden = false; custom.focus(); return; }
        custom.hidden = true;
        custom.value = sel.value;
        onChange(sel.value);
        markDirty();
      });
      const fill = (items) => {
        sel.textContent = '';
        sel.appendChild(h('option', { value: '' }, noneLabel));
        items.forEach((i) => sel.appendChild(h('option', { value: String(i.id) }, i.name)));
        sel.appendChild(h('option', { value: '__custom' }, 'Other: type an ID or formula…'));
        const current = value || '';
        if (current && !items.some((i) => String(i.id) === current)) { sel.value = '__custom'; custom.hidden = false; }
        else sel.value = current;
        sel.disabled = false;
      };
      window.SF.loadLookup(source).then(fill).catch(() => fill([]));
      wrap.append(sel, custom);
      return wrap;
    }

    /** Dropdown whose options arrive from the server ([[value, label], …]); keeps an unknown saved value visible. */
    function asyncSelect(loader, value, onChange, noneLabel) {
      const sel = h('select', { disabled: true }, h('option', { value: '' }, 'Loading…'));
      sel.addEventListener('change', () => { onChange(sel.value); markDirty(); });
      loader().then((options) => {
        sel.textContent = '';
        sel.appendChild(h('option', { value: '' }, noneLabel));
        options.forEach(([v, label]) => sel.appendChild(h('option', { value: String(v) }, label)));
        if (value && !options.some(([v]) => String(v) === String(value))) sel.appendChild(h('option', { value }, 'No longer available (#' + value + ')'));
        sel.value = value || '';
        sel.disabled = false;
      }).catch(() => {
        sel.textContent = '';
        sel.appendChild(h('option', { value: value || '' }, 'Could not load the list'));
      });
      return sel;
    }

    function customFieldsEditor(node, catalogItem) {
      const box = h('div', { class: 'b-cf' });
      let rows = Object.entries(node.customFields || {}).map(([name, value]) => ({ name, value }));
      const commit = () => {
        node.customFields = {};
        rows.forEach((r) => { if (r.name.trim()) node.customFields[r.name.trim()] = r.value; });
        markDirty();
      };
      const render = () => {
        box.textContent = '';
        rows.forEach((r, i) => {
          const name = h('input', { type: 'text', value: r.name, placeholder: 'Field label or name in Freshservice', class: 'mono', spellcheck: 'false' });
          name.addEventListener('input', () => { r.name = name.value; commit(); });
          box.appendChild(h('div', { class: 'b-cf-row' },
            h('div', { class: 'row-between' }, name,
              h('button', { type: 'button', class: 'icon-btn danger', 'aria-label': 'Remove', onclick: () => { rows.splice(i, 1); commit(); render(); } }, '×')),
            formulaInput(r.value, (v) => { r.value = v; commit(); }, { template: true, context: 'flow', rows: 1, placeholder: 'Value, e.g. {{total}}' })));
        });
        box.appendChild(h('button', { type: 'button', class: 'btn small', onclick: () => { rows.push({ name: '', value: '' }); render(); } }, '+ Map a custom field'));
      };
      render();
      if (catalogItem)
        return h('div', null, h('h4', { class: 'b-section' }, 'The catalog item\'s fields'),
          h('p', { class: 'b-help' }, 'Name each of the catalog item\'s own fields as Freshservice shows it — its label (e.g. Room Number) or its API name (cf_room_number). Greenlight reads the item\'s fields when the request is placed, matches each name and matches dropdown values to the field\'s choices; anything that does not fit is left out and noted on the request\'s timeline instead of stopping the request. A single {{formula}} keeps its type, so numbers stay numbers.'), box);
      return h('div', null, h('h4', { class: 'b-section' }, 'Custom ticket fields'),
        h('p', { class: 'b-help' }, 'Name each field as it appears on the Freshservice ticket form — its label (e.g. Room Number) or its API name (cf_room_number). Greenlight matches it to the form when the ticket is created, and matches dropdown values to the field\'s choices; anything that does not fit is left out and noted on the request\'s timeline instead of stopping the ticket. A single {{formula}} keeps its type, so numbers stay numbers.'), box);
    }

    function renderNodeInspector(panel, node) {
      const info = NODE_INFO[node.type] || { label: node.type };
      const c = node.config;
      const refreshNode = () => {
        const el = nodeEls.get(node.id);
        if (!el) return;
        el.querySelector('.fl-node-head strong').textContent = node.label || info.label;
        el.querySelector('.fl-node-sum').textContent = nodeSummary(node);
        drawEdges();
      };
      const set = (key) => (v) => { if (v === '' || v === null) delete c[key]; else c[key] = v; refreshNode(); };
      const tpl = (key, rows, placeholder) => formulaInput(c[key], set(key), { template: true, context: 'flow', rows: rows || 1, placeholder });
      const fx = (key, placeholder) => formulaInput(c[key], set(key), { context: 'flow', placeholder });
      const PRIORITY = [['1', 'Low'], ['2', 'Medium'], ['3', 'High'], ['4', 'Urgent']];
      const STATUS = state.ticketStatuses;
      /** The help desk's statuses by name (custom ones included), or the number of one not listed. */
      const statusControl = (c, allowBlank) => {
        const standard = STATUS.map((s) => s[0]);
        const isCustom = () => !!c.status && !standard.includes(String(c.status));
        const number = h('input', { type: 'number', min: 6, max: 999, step: 1, placeholder: 'Status number from Freshservice', value: isCustom() ? c.status : '', hidden: !isCustom(), 'aria-label': 'Custom status number' });
        number.addEventListener('input', () => { c.status = number.value.trim(); markDirty(); });
        const options = (allowBlank ? [['', 'Don\'t change']] : []).concat(STATUS, [['custom', 'Another status number…']]);
        const choice = select(isCustom() ? 'custom' : (c.status || (allowBlank ? '' : '2')), options, (v) => {
          number.hidden = v !== 'custom';
          c.status = v === 'custom' ? number.value.trim() : v;
          markDirty();
        });
        return h('div', { class: 'b-status' }, choice, number,
          h('p', { class: 'b-help' }, 'Statuses added in Freshservice are listed by name. If one is missing, enter its number (Freshservice: Admin → Field Manager → Ticket Fields → Status).'));
      };
      // Reminder and escalation settings shared by the two approval steps.
      const people = (key, placeholder) => {
        const input = tpl(key, 1, placeholder);
        // Suggest staff addresses as the builder types (the last address in the list is completed).
        const box = input.matches && input.matches('input, textarea') ? input : input.querySelector && input.querySelector('textarea, input');
        if (box) { box.setAttribute('data-people', 'multi'); box.setAttribute('autocomplete', 'off'); }
        if (!state.teams.length) return input;
        const pick = select('', [['', 'Add a team…']].concat(state.teams.map((t) => [t, t])), (v) => {
          if (!v) return;
          const current = (c[key] || '').trim();
          set(key)(current ? current + ', [' + v + ']' : '[' + v + ']');
          renderAll();
        });
        pick.setAttribute('aria-label', 'Add a team');
        return h('div', { class: 'b-people' }, input, pick);
      };
      const followUp = () => [
        h('h4', { class: 'b-section' }, 'If nobody decides'),
        h('div', { class: 'b-pair' },
          row('Remind every (school days)', textInput(c.remindDays, set('remindDays'), { inputmode: 'numeric', placeholder: siteRemind }), `0 for no reminders. Up to 5 are sent. Blank = the site default (${siteRemind === '0' ? 'no reminders' : siteRemind + ' school days'}, set on Admin → Settings).`),
          row('Escalate after (school days)', textInput(c.escalateDays, set('escalateDays'), { inputmode: 'numeric', placeholder: siteEscalate === '0' ? 'never' : siteEscalate }))),
        row('Escalate to', tpl('escalateTo', 1, 'e.g. principal@school.org'), 'After that long with no decision, these people can also decide the step. Leave blank for no escalation. Days left blank use the site default.'),
        h('h4', { class: 'b-section' }, 'Due date'),
        row('Due by (formula giving a date)', fx('dueDate', "e.g. DATEADD(to_date, 21) — 3 weeks after the return date"),
          'Optional. Worked out when the step is reached. The person gets a heads-up 3 days before, and an overdue notice on the day if it is still not done.'),
        row('If overdue, also tell', people('dueNotify', 'e.g. a team or office@school.org'), 'They are told once, on the due date. Leave blank to remind only the person who owes it.'),
      ];
      // Queue #97: the form answers the person at this step may correct themselves (same rule as AnswerCorrections on the server).
      const CANNOT_CORRECT = ['calculated', 'attachments', 'signature', 'student', 'perdiem', 'request', 'section', 'page', 'worksheet', 'break', 'instructions', 'task_answer'];
      const correctAnswers = () => {
        if (!isFormTrigger()) return [];
        const fields = state.def.form.fields.filter((f) => f.key && !CANNOT_CORRECT.includes(f.type) && f.readOnly !== true);
        const box = h('div', { class: 'b-correct' });
        const summary = h('span', { class: 'muted small' });
        const draw = () => {
          box.textContent = '';
          const chosen = (c.editFields || '').split(',').map((k) => k.trim()).filter(Boolean);
          const all = chosen.includes('*');
          summary.textContent = all ? 'every answer' : chosen.length ? chosen.length + ' chosen' : 'off';
          const save = (list) => { set('editFields')(list.join(',')); draw(); };
          box.append(toggle('Every answer that can be corrected', all, (v) => save(v ? ['*'] : [])));
          if (all) return;
          if (!fields.length) box.append(h('p', { class: 'muted small' }, 'The form has no answers that can be corrected.'));
          fields.forEach((f) => box.append(toggle(f.label || f.key, chosen.includes(f.key),
            (v) => save(v ? chosen.concat(f.key) : chosen.filter((k) => k !== f.key)))));
        };
        draw();
        return [h('details', { class: 'b-task-field b-correct-fold', open: c.editFields ? true : null },
          h('summary', null, h('span', { class: 'b-label' }, 'Can correct answers'), ' ', summary),
          h('p', { class: 'b-help' }, 'Lets the person at this step fix a mistake in the requester\'s answers (a typo, a wrong date) without sending the request back. Pick the answers, or tick “Every answer” for all of them. The requester is emailed what changed, and the request shows “Edited · was: …”. Worked-out answers, files, signatures, students, per diem rates and read-only fields cannot be corrected. A change that decides who approves, or a higher amount after someone approved, still has to go back to the requester.'),
          box)];
      };
      /** A "who" setting: emails, {{formulas}}, or a team picked from the list (written as [Team name]). */
      const WHO_HELP = 'Emails separated by commas, or a team from Admin → Teams (written as [Team name]). Any one of them can act.';
      const ticketRow = () => row('Which ticket', tpl('ticketId', 1, '{{ticket.id}}'), 'Leave blank to use the ticket this request created or was started by.');

      panel.append(
        h('div', { class: 'row-between' }, h('h3', null, info.label),
          node.type !== 'start' ? h('div', { class: 'row' },
            h('button', { type: 'button', class: 'btn small', onclick: () => duplicateNode(node.id) }, 'Duplicate step'),
            h('button', { type: 'button', class: 'btn small ghost-danger', onclick: () => removeNode(node.id) }, 'Delete step')) : null),
        row('Name', textInput(node.label, (v) => { node.label = v; refreshNode(); })));

      switch (node.type) {
        case 'start':
          panel.append(h('p', { class: 'muted' }, isFormTrigger()
            ? 'The flow begins when someone submits the form. Every field is available to the steps below by its key.'
            : 'The flow begins when Freshservice sends a ticket event that passes the start condition (see the Settings tab). The ticket is available as ticket.id, ticket.status and so on.'));
          break;
        case 'condition':
          panel.append(row('Condition', rules.condition(c.expression, set('expression'), { context: 'flow', placeholder: 'e.g. total >= 500' }),
            'When it is true the request follows the Yes line; otherwise the No line.'));
          break;
        case 'approval':
          panel.append(
            row('Approvers', people('approvers', 'e.g. {{approver_email}} or principal@school.org'), 'Emails separated by commas, or a team from Admin → Teams (written as [Team name]).'),
            row('If there is more than one', select(c.rule || 'any', [['any', 'Any one of them can decide'], ['all', 'All of them must approve']], (v) => { set('rule')(v === 'any' ? '' : v); })),
            row('Instructions for the approver', tpl('instructions', 4, 'What should they check? e.g. Total: {{TEXT(total, "C2")}}')),
            row('Approver signs', (() => {
              const lines = state.def.form.fields.filter((f) => f.type === 'signature' && f.key).map((f) => [f.key, f.label || f.key]);
              return lines.length
                ? select(c.signs || '', [['', 'No signature line']].concat(lines), set('signs'))
                : h('p', { class: 'muted small' }, 'Add a Signature field on the Form tab to have this approver sign it.');
            })(), 'The approver signs this line on the form by approving (name, plus their signature picture if they uploaded one). The requester cannot fill it in; it shows “To be signed by the approver” until then.'),
            h('p', { class: 'b-help' }, 'For several approvers in sequence, or a department\'s final approver, use an “Approval chain” step instead.'),
            ...correctAnswers(),
            ...followUp());
          break;
        case 'approval_chain': {
          const fieldsOf = (type) => state.def.form.fields.filter((f) => f.type === type).map((f) => [f.key, f.label || f.key]);
          const chainFields = fieldsOf('approval_chain');
          const departmentFields = fieldsOf('department');
          panel.append(row('First, these approvers', select(c.chainSource || '', [
            ['', 'None — only the department\'s final approver'],
            ['field', 'The chain the requester builds on the form'],
            ['template', 'A saved chain template (same for everyone)'],
          ], (v) => { set('chainSource')(v); renderAll(); })));
          if (c.chainSource === 'field')
            panel.append(row('Form field', chainFields.length
              ? select(c.chainField || '', [['', 'Choose a field…']].concat(chainFields), set('chainField'))
              : h('p', { class: 'b-fx-status bad' }, 'The form has no Approval chain field yet. Add one on the Form tab.')));
          if (c.chainSource === 'template')
            panel.append(row('Chain template', asyncSelect(() => api('GET', '/api/chains').then((d) => d.shared.map((ch) => [ch.id, ch.name])), c.chainId, set('chainId'), 'Choose a template…'),
              'Shared templates are managed under Approval chains in the menu.'));
          panel.append(row('Then, the department\'s final approver', select(c.departmentSource || '', [
            ['', 'None'],
            ['field', 'For the department chosen on the form'],
            ['fixed', 'Always the same department'],
          ], (v) => { set('departmentSource')(v); renderAll(); }), 'Admins set each department\'s final approver. Requesters cannot change or skip it.'));
          if (c.departmentSource === 'field')
            panel.append(row('Form field', departmentFields.length
              ? select(c.departmentField || '', [['', 'Choose a field…']].concat(departmentFields), set('departmentField'))
              : h('p', { class: 'b-fx-status bad' }, 'The form has no Department field yet. Add one on the Form tab.')));
          if (c.departmentSource === 'fixed')
            panel.append(row('Department', asyncSelect(() => api('GET', '/api/departments').then((d) => d.items.map((dep) => [dep.id, dep.name])), c.departmentId, set('departmentId'), 'Choose a department…')));
          // Signature lines per position (queue #56): Step 1, Step 2, … and the department's final approver.
          {
            const lines = state.def.form.fields.filter((f) => f.type === 'signature' && f.key).map((f) => [f.key, f.label || f.key]);
            const box = h('div', { class: 'b-sign-lines' });
            const draw = () => {
              box.textContent = '';
              if (!lines.length) {
                box.append(h('p', { class: 'muted small' }, 'Add Signature fields on the Form tab to have the chain\'s approvers sign them.'));
                return;
              }
              const choose = (slot, label) => row(label, select(c['signs.' + slot] || '', [['', 'No signature line']].concat(lines), (v) => { set('signs.' + slot)(v); draw(); }));
              let last = 0;
              for (let i = 1; i <= 8; i++) if (c['signs.' + i]) last = i;
              // Numbered steps only come from a template or the requester's chain.
              if (c.chainSource) for (let i = 1; i <= Math.min(8, last + 1); i++) box.append(choose(String(i), 'Step ' + i + ' signs'));
              if (c.departmentSource === 'field' || c.departmentSource === 'fixed') box.append(choose('final', 'The department\'s final approver signs'));
            };
            draw();
            panel.append(h('h4', { class: 'b-section' }, 'Signature lines'), box,
              h('p', { class: 'b-help' }, 'Whoever approves at that position signs the line by approving (their name, plus their signature picture if they uploaded one). The requester cannot fill these lines in. A chain shorter than the lines you pick leaves the extra ones “Not signed”.'));
          }
          panel.append(row('Instructions for the approvers', tpl('instructions', 4, 'Shown at every step. e.g. Trip to {{destination}} on {{TEXT(trip_date, "MMM d")}}')),
            h('p', { class: 'b-help' }, 'Each step waits for its approver(s) before the next begins. A rejection at any step follows the Rejected line. Approvers can also send a request back to the requester for changes; it returns to the same step when resubmitted.'),
            ...correctAnswers(),
            ...followUp());
          break;
        }
        case 'task': {
          node.fields = node.fields || [];
          const taken = (except) => {
            const keys = new Set(state.def.form.fields.map((f) => f.key));
            state.def.flow.nodes.forEach((n) => (n.fields || []).forEach((f) => { if (f !== except) keys.add(f.key); }));
            return [...keys];
          };
          const list = h('div');
          const renderFields = () => {
            list.textContent = '';
            node.fields.forEach((f, i) => {
              const keyInput = textInput(f.key, (v) => { f.key = v.trim(); autoKeys.delete(f); refreshNode(); }, { spellcheck: 'false', class: 'mono' });
              const box = h('div', { class: 'b-task-field' },
                h('div', { class: 'row-between' }, h('span', { class: 'b-label' }, 'Field ' + (i + 1)),
                  h('button', { type: 'button', class: 'icon-btn danger', 'aria-label': 'Remove field ' + (i + 1), onclick: () => { node.fields.splice(i, 1); markDirty(); renderFields(); refreshNode(); } }, '×')),
                row('Label', textInput(f.label, (v) => {
                  f.label = v;
                  if (autoKeys.has(f)) { f.key = uniqueKey(slug(v), taken(f)); keyInput.value = f.key; }
                  refreshNode();
                })),
                row('Key', keyInput, 'The name later steps and messages use, e.g. {{' + (f.key || 'key') + '}}.'),
                row('Type', select(f.type, TASK_FIELD_TYPES, (v) => {
                  f.type = v;
                  if (['select', 'radio', 'multiselect'].includes(v)) f.options = f.options || ['Option 1', 'Option 2']; else delete f.options;
                  if (!['number', 'currency'].includes(v)) { delete f.min; delete f.max; }
                  if (v !== 'attachments') delete f.maxFiles;
                  if (v !== 'calculated') delete f.formula;
                  renderFields();
                })));
              if (['number', 'currency'].includes(f.type))
                box.append(h('div', { class: 'b-pair' },
                  row('Minimum', numberInput(f.min, (v) => { f.min = v; }, { step: 'any' })),
                  row('Maximum', numberInput(f.max, (v) => { f.max = v; }, { step: 'any' }))));
              if (f.type === 'attachments')
                box.append(row('Most files allowed', numberInput(f.maxFiles, (v) => { f.maxFiles = v === null ? null : Math.max(1, Math.min(20, Math.round(v))); }, { min: 1, max: 20, step: 1, placeholder: '5' })));
              if (['select', 'radio', 'multiselect'].includes(f.type))
                box.append(row('Options', textArea((f.options || []).join('\n'), (v) => { f.options = v.split('\n').map((o) => o.trim()).filter(Boolean); }, 3), 'One option per line.'));
              if (f.type === 'section') { list.appendChild(box); return; }
              if (f.type === 'calculated')
                box.append(row('Calculation', rules.calc(f.formula, (v) => { f.formula = v; }, { context: 'flow', placeholder: 'e.g. total - actual_total' })));
              else
                box.append(
                  toggle('Required', f.required, (v) => { f.required = v; }),
                  row('Required when', rules.condition(f.requiredWhen, (v) => { f.requiredWhen = clean(v); }, { context: 'flow', placeholder: 'e.g. total >= 150', empty: 'Never, unless "Required" is ticked.' })));
              box.append(row('Show only when', rules.condition(f.visibleWhen, (v) => { f.visibleWhen = clean(v); }, { context: 'flow', placeholder: 'Always shown', empty: 'Always shown.' })));
              if (!['calculated', 'attachments', 'checkbox'].includes(f.type))
                box.append(row('Starts as (formula)', formulaInput(f.default, (v) => { f.default = clean(v); }, { context: 'flow', placeholder: 'e.g. budget_account' }), 'Filled in when the task opens. Can use the request\'s answers.'));
              if (!['calculated', 'section'].includes(f.type))
                box.append(toggle('Read only (shows its starting value)', f.readOnly === true, (v) => { if (v) f.readOnly = true; else delete f.readOnly; }));
              box.append(row('Help text', textInput(f.help, (v) => { f.help = clean(v); })));
              list.appendChild(box);
            });
            list.appendChild(h('button', { type: 'button', class: 'btn small', onclick: () => {
              const field = { key: uniqueKey('answer', taken()), label: 'New field', type: 'text' };
              autoKeys.add(field);
              node.fields.push(field);
              markDirty();
              renderFields();
              refreshNode();
            } }, '+ Add a field'));
          };
          renderFields();
          panel.append(
            row('Who does this', people('assignees', 'e.g. {{submitter.email}} or a team'), WHO_HELP),
            row('Instructions', tpl('instructions', 4, 'What should they do? e.g. Record the purchase order number.')),
            h('h4', { class: 'b-section' }, 'What they fill in'),
            h('p', { class: 'b-help' }, 'The request waits here until one of these people completes the task. What they enter is added to the request and can be used by later steps. With no fields, the task is simply marked as done.'),
            list,
            ...correctAnswers(),
            ...followUp());
          break;
        }
        case 'notify':
          panel.append(
            row('Send to', people('to', 'e.g. {{submitter.email}}, office@school.org'), 'Emails separated by commas, or a team. Staff also see it in their Notifications; outside addresses only get the email.'),
            row('Subject', tpl('subject', 1, 'e.g. Your trip to {{destination}} is approved')),
            row('Message', tpl('message', 5, 'Plain text. Use {{field}} placeholders.')),
            h('p', { class: 'b-help' }, 'Approvers and requesters are notified automatically (approval needed, completed, not approved). Use this step for anything extra.'));
          break;
        case 'memo': {
          // Queue #58/#59: one memo layout (letterhead, heading, TO/FROM/DATE/RE, approved line, paragraphs).
          const m = node.memo = node.memo || {};
          m.paragraphs = m.paragraphs || [];
          const mset = (key) => (v) => { if (v === '' || v === null) delete m[key]; else m[key] = v; refreshNode(); };
          const mtpl = (key, rows, placeholder) => formulaInput(m[key], mset(key), { template: true, context: 'flow', rows: rows || 1, placeholder });
          // Queue #65: TO/FROM from the staff list (addresses, {{field}} or [Team]); suggestions as for other people boxes.
          const STAFF_LINE_HELP = 'Their name and title are taken from the staff list when the memo is made (e.g. “Pat Lee, Assistant Superintendent”). Several people are separated by “;”. Blank = type the line instead.';
          const mpeople = (key, placeholder) => {
            const input = mtpl(key, 1, placeholder);
            const box = input.matches && input.matches('input, textarea') ? input : input.querySelector && input.querySelector('textarea, input');
            if (box) { box.setAttribute('data-people', 'multi'); box.setAttribute('autocomplete', 'off'); }
            return input;
          };
          // Who can sign the approved line: approval steps, and each position of an approval chain.
          const signers = [['', 'No approved line']];
          state.def.flow.nodes.forEach((n) => {
            const name = n.label || (NODE_INFO[n.type] || {}).label || n.id;
            if (n.type === 'approval') signers.push([n.id, 'Whoever approves “' + name + '”']);
            if (n.type === 'approval_chain') {
              const cc = n.config || {};
              if (cc.chainSource) for (let i = 1; i <= 8; i++) signers.push([n.id + ':' + i, '“' + name + '”, step ' + i]);
              if (cc.departmentSource === 'field' || cc.departmentSource === 'fixed') signers.push([n.id + ':final', '“' + name + '”, the department\'s final approver']);
            }
          });
          const list = h('div');
          const renderParagraphs = () => {
            list.textContent = '';
            m.paragraphs.forEach((p, i) => {
              const move = (to) => { const [item] = m.paragraphs.splice(i, 1); m.paragraphs.splice(to, 0, item); markDirty(); renderParagraphs(); refreshNode(); };
              list.appendChild(h('details', { class: 'b-task-field', open: !p.text || m.paragraphs.length <= 3 },
                h('summary', null, h('span', { class: 'b-label' }, 'Paragraph ' + (i + 1)), ' ',
                  h('span', { class: 'muted small' }, ((p.text || '').trim().slice(0, 60) || 'empty') + (p.when ? ' · only when…' : ''))),
                row('Text', formulaInput(p.text, (v) => { p.text = v; refreshNode(); }, { template: true, context: 'flow', rows: 4,
                  placeholder: 'e.g. This memo requests approval from the Board of Education for home instruction for a {{school}} student, {{INITIALS(student)}}, which began {{TEXT(start_date, "MMMM d, yyyy")}}.' })),
                row('Show only when', rules.condition(p.when, (v) => { if (v) p.when = v; else delete p.when; refreshNode(); }, { context: 'flow', placeholder: 'Always shown', empty: 'Always shown.' })),
                h('div', { class: 'row' },
                  i > 0 ? h('button', { type: 'button', class: 'btn small', onclick: () => move(i - 1) }, 'Move up') : null,
                  i < m.paragraphs.length - 1 ? h('button', { type: 'button', class: 'btn small', onclick: () => move(i + 1) }, 'Move down') : null,
                  h('button', { type: 'button', class: 'btn small ghost-danger', onclick: () => { m.paragraphs.splice(i, 1); markDirty(); renderParagraphs(); refreshNode(); } }, 'Remove'))));
            });
            list.appendChild(h('button', { type: 'button', class: 'btn small', onclick: () => { m.paragraphs.push({ text: '' }); markDirty(); renderParagraphs(); refreshNode(); } }, '+ Add a paragraph'));
          };
          renderParagraphs();
          panel.append(
            h('p', { class: 'b-help' }, 'Fills in the memo when the request reaches this step and keeps it on the request (Open / Download PDF). If the form saves PDFs to a network folder, the memo is saved there too. Test requests make a memo, so use the Test button to see it.'),
            h('h4', { class: 'b-section' }, 'Top of the memo'),
            // Queue #72: a letterhead from the library, or the form's own.
            row('Letterhead', select(m.letterhead ? String(m.letterhead) : '', [['', 'The form\'s letterhead']]
              .concat((state.letterheads || []).map((l) => [String(l.id), l.name]))
              .concat(m.letterhead && !(state.letterheads || []).some((l) => l.id === m.letterhead) ? [[String(m.letterhead), 'Removed from the library (the form\'s is used)']] : []),
            (v) => { if (v) m.letterhead = Number(v); else delete m.letterhead; refreshNode(); }),
              'Admins add letterheads on Admin → Letterheads.'),
            row('Heading', mtpl('heading', 1, 'e.g. BERGEN COUNTY TECHNICAL SCHOOLS'), 'Bold line under the letterhead picture. Blank for none.'),
            row('Under the heading', mtpl('subheading', 1, 'Interoffice Memorandum')),
            row('Approved line', select(m.approvedBy || '', signers, (v) => { mset('approvedBy')(v); }),
              'Signed with the name, title and date of whoever approved that step (so it follows each district\'s approver). Put this step after that approval.'),
            row('Approved line words', textInput(m.approvedLabel, mset('approvedLabel'), { placeholder: 'Administratively Approved:', maxlength: 120 })),
            h('h4', { class: 'b-section' }, 'Memo lines'),
            row('TO from the staff list', mpeople('toPeople', 'e.g. assistant.supt@yourschool.org'), STAFF_LINE_HELP),
            row('TO (typed)', mtpl('to', 1, m.toPeople ? 'Used only if nobody is found' : 'e.g. Pat Lee, Assistant Superintendent')),
            row('FROM from the staff list', mpeople('fromPeople', 'e.g. {{submitter.email}}'), STAFF_LINE_HELP),
            row('FROM (typed)', mtpl('from', 1, m.fromPeople ? 'Used only if nobody is found' : 'e.g. {{submitter.name}}, Supervisor of Special Education')),
            row('DATE', mtpl('date', 1, '{{TEXT(TODAY(), "MM/dd/yyyy")}}'), 'Blank for the day the memo is made.'),
            row('RE', mtpl('re', 1, 'e.g. Home Instruction Request for {{INITIALS(student)}} – {{school}}')),
            h('h4', { class: 'b-section' }, 'Paragraphs'),
            h('p', { class: 'b-help' }, 'Use ƒx Insert to drop in answers. INITIALS(student) gives the student\'s initials (R.J.); with several students, INITIALS(student1, student2) gives “R.J. and A.B.”. Student details are looked up when the memo is shown, never saved. A paragraph with “Show only when” appears only when its rule matches.'),
            list,
            h('h4', { class: 'b-section' }, 'Check the wording first (optional)'),
            row('Who checks the wording', people('reviewers', 'Blank = the memo is final at once'), 'They can change the paragraphs for this one request, then make the memo final. ' + WHO_HELP),
            row('Instructions for them', tpl('instructions', 2, 'e.g. Check the dates and the rate before the memo goes to the board.')));
          if (c.reviewers) panel.append(...followUp());
          break;
        }
        case 'set_variable':
          panel.append(
            row('Value name', textInput(c.name, set('name'), { class: 'mono', spellcheck: 'false', placeholder: 'e.g. priority_level' }), 'Later steps can use this name in formulas.'),
            row('Formula', fx('expression', 'e.g. IF(total > 1000, 3, 2)')));
          break;
        case 'fs_create_ticket':
          panel.append(
            row('Subject', tpl('subject', 1, 'e.g. Purchase request: {{title}}')),
            row('Description', tpl('description', 6, 'Plain text. Use {{field}} placeholders.')),
            row('Requester email', tpl('requesterEmail', 1, '{{submitter.email}}'), 'Leave blank for the person who submitted the form.'),
            row('CC', tpl('cc', 1, 'e.g. {{cc}}'), 'People copied on the ticket: addresses separated by commas, or a form field that holds them.'),
            h('div', { class: 'b-pair' },
              row('Priority', select(c.priority || '2', PRIORITY, set('priority'))),
              row('Status', statusControl(c, false))),
            row('Priority formula (optional)', fx('priorityFormula', 'e.g. IF(total > 1000, 3, 2)'), 'Overrides Priority. Must give 1 (Low) to 4 (Urgent).'),
            row('Assign to group', lookupSelect('groups', c.groupId, set('groupId'), 'No group')),
            row('Department', tpl('departmentId', 1, 'e.g. {{department}}'), 'A Department lookup field, or a department ID.'),
            h('div', { class: 'b-pair' },
              row('Category', tpl('category', 1)),
              row('Sub-category', tpl('subCategory', 1))),
            row('Item', tpl('itemCategory', 1), 'The third level of the category, if your Freshservice uses one. Each level must match a choice in Freshservice exactly (Admin → Settings → Freshservice ticket fields lists them).'),
            row('Tags', tpl('tags', 1, 'comma, separated')),
            toggle('Attach the request\'s files to the ticket', c.attachFiles === 'true', (v) => { set('attachFiles')(v ? 'true' : ''); }),
            h('p', { class: 'b-help' }, 'Sends everything uploaded through Attachments fields. If Freshservice refuses a file the ticket is still created, and the request\'s timeline says which files were left out.'),
            customFieldsEditor(node));
          break;
        case 'fs_service_request':
          panel.append(
            row('Catalog item ID', tpl('itemId', 1, 'e.g. 42'), 'The number at the end of the item\'s URL in the service catalog.'),
            row('Requester email', tpl('requesterEmail', 1, '{{submitter.email}}')),
            row('Quantity', tpl('quantity', 1, '1')),
            toggle('Attach the request\'s files to the service request', c.attachFiles === 'true', (v) => { set('attachFiles')(v ? 'true' : ''); }),
            customFieldsEditor(node, true));
          break;
        case 'fs_update_ticket':
          panel.append(ticketRow(),
            h('div', { class: 'b-pair' },
              row('Status', statusControl(c, true)),
              row('Priority', select(c.priority || '', [['', 'Don\'t change']].concat(PRIORITY), set('priority')))),
            row('Priority formula (optional)', fx('priorityFormula')),
            row('Move to group', lookupSelect('groups', c.groupId, set('groupId'), 'Don\'t change')),
            row('Assign to agent', lookupSelect('agents', c.responderId, set('responderId'), 'Don\'t change')),
            customFieldsEditor(node));
          break;
        case 'fs_add_note':
          panel.append(ticketRow(),
            row('Note', tpl('body', 5, 'e.g. Approved by {{approval.by}}')),
            row('Who can see it', select(c.visibility || 'private', [['private', 'Private (agents only)'], ['public', 'Public (requester can see it)']], set('visibility'))));
          break;
        case 'fs_lookup':
          panel.append(
            row('Look up', select(c.kind || 'requester', [['requester', 'A person, by email'], ['ticket', 'A ticket, by number']], (v) => { set('kind')(v); renderAll(); })),
            row(c.kind === 'ticket' ? 'Ticket number' : 'Email', tpl('value', 1, c.kind === 'ticket' ? '{{ticket.id}}' : '{{submitter.email}}')),
            row('Save as', textInput(c.saveAs, set('saveAs'), { class: 'mono', spellcheck: 'false' }),
              'Later steps read it like ' + (c.saveAs || 'person') + (c.kind === 'ticket' ? '.status' : '.name') + '. Blank if nothing is found.'));
          break;
        case 'wait_ticket':
          panel.append(ticketRow(),
            row('Continue when', rules.condition(c.until, set('until'), { context: 'flow', placeholder: 'e.g. IN(ticket.status, 4, 5)', empty: 'Continues on any change.' }), 'Checked each time Freshservice reports a change to the ticket. Leave blank to continue on any change.'),
            h('p', { class: 'b-help' }, 'Needs the Freshservice webhook to be set up (Admin → Settings).'));
          break;
        case 'end':
          panel.append(row('Finish as', select(c.outcome || 'completed', [['completed', 'Completed'], ['rejected', 'Not approved']], (v) => { set('outcome')(v === 'completed' ? '' : v); })));
          break;
      }
    }

    return { renderNodeInspector };
  };
})();
