// Workflow builder: form designer, field logic, flow canvas, settings and live preview.
// All text is placed with textContent (through SF.h), never innerHTML.
(function () {
  'use strict';
  const { h, api, debounce, toast } = window.SF;
  const root = document.getElementById('builder');
  if (!root) return;

  const workflowId = Number(root.dataset.workflowId);
  // Site defaults for blank reminder/escalation boxes (Admin → Settings, queue #36).
  const siteRemind = /^\d+$/.test(root.dataset.remindDays || '') ? root.dataset.remindDays : '2';
  const siteEscalate = /^\d+$/.test(root.dataset.escalateDays || '') ? root.dataset.escalateDays : '0';
  const catalog = JSON.parse(document.getElementById('function-catalog').textContent);

  const FIELD_TYPES = [
    { type: 'text', label: 'Short text', hint: 'One line' },
    { type: 'textarea', label: 'Long text', hint: 'Paragraph' },
    { type: 'number', label: 'Number', hint: 'Quantity, count' },
    { type: 'currency', label: 'Currency', hint: 'Dollar amount' },
    { type: 'date', label: 'Date', hint: 'Calendar picker' },
    { type: 'select', label: 'Dropdown', hint: 'Pick one' },
    { type: 'radio', label: 'Choice buttons', hint: 'Pick one, all visible' },
    { type: 'multiselect', label: 'Checkboxes', hint: 'Pick several' },
    { type: 'checkbox', label: 'Yes / no', hint: 'Single tick box' },
    { type: 'email', label: 'Email', hint: 'e.g. an approver' },
    { type: 'time', label: 'Time', hint: 'e.g. departure time' },
    { type: 'phone', label: 'Phone number', hint: 'Checked for digits' },
    { type: 'lookup', label: 'Freshservice lookup', hint: 'Device, location…' },
    { type: 'student', label: 'Student', hint: 'Needs student access' },
    { type: 'staff', label: 'Staff member', hint: 'Pick someone from the staff list' },
    { type: 'request', label: 'Earlier request', hint: 'Pick one of your own earlier requests' },
    { type: 'perdiem', label: 'Per diem rates', hint: 'Meals and hotel limit (GSA by ZIP, or abroad)' },
    { type: 'department', label: 'Department or school', hint: 'Sets the final approver' },
    { type: 'approval_chain', label: 'Approval chain', hint: 'Requester picks approvers' },
    { type: 'location', label: 'Location', hint: 'Building or room' },
    { type: 'attachments', label: 'Attachments', hint: 'Upload files' },
    { type: 'calculated', label: 'Calculated', hint: 'Formula result' },
    { type: 'table', label: 'Table', hint: 'Repeating rows' },
    { type: 'signature', label: 'Signature', hint: 'Type your name to sign' },
    { type: 'section', label: 'Section heading', hint: 'Group fields' },
    { type: 'instructions', label: 'Instructions', hint: 'Text that is always shown' },
    { type: 'task_answer', label: 'Answer from a task', hint: 'Filled in later by a Task step' },
    { type: 'page', label: 'Page break', hint: 'Start a new page (on the form and on the printout)' },
    { type: 'break', label: 'Line break', hint: 'Next field starts on a new line' },
    { type: 'worksheet', label: 'Worksheet', hint: 'Table with fields inside its rows' },
  ];
  // The "Add a field" list, in groups (each one a fold-out menu).
  const FIELD_GROUPS = [
    { name: 'Basic answers', types: ['text', 'textarea', 'number', 'currency', 'date', 'time', 'email', 'phone'] },
    { name: 'Choices', types: ['select', 'radio', 'multiselect', 'checkbox'] },
    { name: 'School information', types: ['department', 'location', 'staff', 'student', 'request', 'approval_chain', 'lookup'] },
    { name: 'Calculations and tables', types: ['calculated', 'table', 'worksheet', 'perdiem'] },
    { name: 'Files and signing', types: ['attachments', 'signature'] },
    { name: 'Layout', types: ['section', 'instructions', 'break', 'page'] },
    { name: 'Filled in later', types: ['task_answer'] },
  ];
  const openGroups = new Set(['Basic answers']);
  const COLUMN_TYPES = [['text', 'Text'], ['number', 'Number'], ['currency', 'Currency'], ['date', 'Date'], ['select', 'Dropdown'], ['checkbox', 'Yes / no'], ['calculated', 'Calculated']];
  const LOOKUP_SOURCES = [['departments', 'Freshservice departments'], ['locations', 'Freshservice locations (live)'], ['my_assets', "The person's own devices"], ['requesters', 'People (search by name)'], ['groups', 'Agent groups']];
  const NODE_TYPES = [
    { type: 'condition', label: 'Decision', hint: 'Yes / No branch from a formula', tone: 'amber' },
    { type: 'approval', label: 'Approval', hint: 'Wait for someone to approve', tone: 'violet' },
    { type: 'approval_chain', label: 'Approval chain', hint: 'Several approvers in order, then the department', tone: 'violet' },
    { type: 'task', label: 'Task', hint: 'Someone fills in details or adds documents', tone: 'violet' },
    { type: 'notify', label: 'Send notification', hint: 'In the app and by email', tone: 'rose' },
    { type: 'memo', label: 'Make memo', hint: 'A board memo filled in from the form (PDF)', tone: 'rose' },
    { type: 'fs_create_ticket', label: 'Create ticket', hint: 'Open a Freshservice ticket', tone: 'teal' },
    { type: 'fs_update_ticket', label: 'Update ticket', hint: 'Status, priority, group, fields', tone: 'teal' },
    { type: 'fs_add_note', label: 'Add note', hint: 'Private or public note', tone: 'teal' },
    { type: 'fs_service_request', label: 'Service request', hint: 'Order a catalog item', tone: 'teal' },
    { type: 'fs_lookup', label: 'Look up', hint: 'Fetch a person or ticket', tone: 'teal' },
    { type: 'wait_ticket', label: 'Wait for ticket', hint: 'Pause until Freshservice updates it', tone: 'blue' },
    { type: 'set_variable', label: 'Set value', hint: 'Calculate and remember a value', tone: 'slate' },
    { type: 'end', label: 'End', hint: 'Finish the request', tone: 'green' },
  ];
  const LAYOUT = ['section', 'page', 'worksheet', 'break', 'instructions', 'task_answer'];
  const NODE_INFO = Object.fromEntries(NODE_TYPES.map((n) => [n.type, n]));
  // Steps and fields that reach into the Freshservice help desk: administrators only.
  const HELP_DESK_STEPS = ['fs_create_ticket', 'fs_update_ticket', 'fs_add_note', 'fs_service_request', 'fs_lookup', 'wait_ticket'];
  // Matches FieldTypes.InTask on the server.
  const TASK_FIELD_TYPES = [['text', 'Text'], ['textarea', 'Paragraph'], ['email', 'Email'], ['phone', 'Phone number'], ['number', 'Number'], ['currency', 'Currency'],
    ['date', 'Date'], ['time', 'Time'], ['select', 'Dropdown'], ['radio', 'Choice buttons'], ['multiselect', 'Checkboxes'], ['checkbox', 'Yes / no'],
    ['attachments', 'Attachments'], ['calculated', 'Calculated'], ['staff', 'Staff member'], ['signature', 'Signature'], ['section', 'Section heading']];
  NODE_INFO.start = { type: 'start', label: 'Start', hint: '', tone: 'indigo' };
  const APPROVAL_PORTS = [['approved', 'Approved'], ['rejected', 'Rejected']];
  const PORTS = { condition: [['true', 'Yes'], ['false', 'No']], approval: APPROVAL_PORTS, approval_chain: APPROVAL_PORTS, end: [] };
  const portsOf = (type) => PORTS[type] || [['next', '']];
  const COLORS = ['indigo', 'blue', 'teal', 'green', 'amber', 'rose', 'violet', 'slate'];
  const NODE_W = 230;

  const state = {
    meta: { name: '', description: '', category: '', color: 'indigo' },
    def: null,
    tab: 'form',
    selField: -1,
    selNode: null,
    selEdge: -1,
    dirty: false,
    saving: false,
    issues: [],
    showIssues: false,
    publishedVersion: 0,
    isPublished: false,
    hasUnpublishedChanges: false,
    isAdmin: false,
    canEditForm: true,
    teams: [],
    // The help desk's ticket statuses, custom ones included ([number, name]); the standard four until loaded.
    ticketStatuses: [['2', 'Open'], ['3', 'Pending'], ['4', 'Resolved'], ['5', 'Closed']],
  };
  const autoKeys = new WeakSet(); // fields whose key still follows the label
  let preview = null;

  // ---- utilities ---------------------------------------------------------------------

  const slug = (text) => {
    let s = String(text || '').toLowerCase().replace(/[^a-z0-9]+/g, '_').replace(/^_+|_+$/g, '').slice(0, 40);
    if (!s) s = 'field';
    if (/^[0-9]/.test(s)) s = 'f_' + s;
    return s;
  };
  const RESERVED = ['submitter', 'ticket', 'approval', 'approvals', 'run', 'event', 'chain', 'attachments', 'rates', 'task', '_previous', '_restart', '_signatures', '_signedat', '_title', '_for', 'true', 'false', 'null', 'blank', 'and', 'or', 'not'];
  function uniqueKey(base, taken) {
    let key = RESERVED.includes(base) ? base + '_field' : base;
    let n = 2;
    while (taken.includes(key)) key = base + '_' + (n++);
    return key;
  }
  const fieldKeys = (except) => state.def.form.fields.filter((f) => f !== except).map((f) => f.key);
  const isFormTrigger = () => state.def.trigger.type !== 'ticket';

  // ---- undo ---------------------------------------------------------------------------
  // A copy of the whole definition is kept before each structural change (adding, removing, duplicating
  // or moving a step or field, connecting steps); Undo or Ctrl+Z puts the last one back. Up to 30.
  const undoStack = [];
  function remember() {
    undoStack.push(JSON.stringify(state.def));
    if (undoStack.length > 30) undoStack.shift();
  }
  function undo() {
    if (!undoStack.length) { toast('Nothing to undo.'); return; }
    state.def = JSON.parse(undoStack.pop());
    if (state.selNode && !nodeById(state.selNode)) state.selNode = null;
    state.selEdge = -1;
    if (state.selField >= state.def.form.fields.length) state.selField = -1;
    state.dirty = false; // markDirty re-renders the top bar (and the Undo button with it)
    markDirty();
    renderAll();
    toast('Undone.');
  }

  let edits = 0; // bumped on every edit, so a save only clears dirty if nothing changed while it ran
  function markDirty() {
    edits++;
    if (!state.dirty) { state.dirty = true; renderTop(); }
  }
  function clean(value) { return value === '' || value === undefined ? null : value; }

  // ---- loading and saving ------------------------------------------------------------

  async function load() {
    try {
      const data = await api('GET', '/api/builder/' + workflowId);
      state.categories = data.categories || [];
      state.letterhead = data.letterhead || null;
      state.letterheads = data.letterheads || [];
      state.meta = { name: data.name, description: data.description || '', category: data.category || '', color: data.color || 'indigo',
        owners: data.owners || [], audienceGroups: data.audienceGroups || [] };
      state.groups = data.groups || [];
      state.isAdmin = !!data.isAdmin;
      state.canEditForm = data.canEditForm !== false;
      state.teams = data.teams || [];
      if (data.ticketStatuses && data.ticketStatuses.length) state.ticketStatuses = data.ticketStatuses.map((s) => [String(s.value), s.label]);
      state.def = normalise(data.definition);
      state.publishedVersion = data.publishedVersion;
      state.isPublished = data.isPublished;
      state.hasUnpublishedChanges = data.hasUnpublishedChanges;
      if (!isFormTrigger() || !state.canEditForm) state.tab = 'flow';
      renderAll();
    } catch (e) {
      root.textContent = '';
      root.appendChild(h('div', { class: 'flash bad' }, e.message));
    }
  }

  function normalise(def) {
    def = def || {};
    def.trigger = def.trigger || { type: 'form' };
    def.form = def.form || {};
    def.form.fields = def.form.fields || [];
    def.flow = def.flow || {};
    def.flow.nodes = def.flow.nodes || [];
    def.flow.edges = def.flow.edges || [];
    for (const n of def.flow.nodes) { n.config = n.config || {}; n.customFields = n.customFields || {}; }
    return def;
  }

  const payload = () => Object.assign({}, state.meta, { definition: state.def });

  async function save(publish) {
    if (state.saving) return;
    state.saving = true;
    renderTop();
    const editsAtStart = edits;
    try {
      const result = publish
        ? await api('POST', '/api/builder/' + workflowId + '/publish', payload())
        : await api('PUT', '/api/builder/' + workflowId, payload());
      if (edits === editsAtStart) state.dirty = false;
      state.issues = result.issues || [];
      const errors = state.issues.filter((i) => i.severity === 'error').length;
      if (publish) {
        if (result.ok) {
          state.isPublished = true;
          state.hasUnpublishedChanges = false;
          state.publishedVersion = result.publishedVersion;
          toast('Published version ' + result.publishedVersion + '. It is live now.');
        } else {
          state.hasUnpublishedChanges = state.isPublished;
          state.showIssues = true;
          toast('Draft saved, but not published: fix ' + errors + ' problem' + (errors === 1 ? '' : 's') + ' first.', 'bad');
        }
      } else {
        state.hasUnpublishedChanges = !!result.hasUnpublishedChanges;
        toast(errors ? 'Draft saved. ' + errors + ' problem' + (errors === 1 ? '' : 's') + ' to fix before publishing.' : 'Draft saved.');
        if (errors) state.showIssues = true;
      }
    } catch (e) {
      toast(e.message, 'bad');
    } finally {
      state.saving = false;
      renderAll();
    }
  }

  async function check() {
    try {
      const result = await api('POST', '/api/builder/validate', state.def);
      state.issues = result.issues || [];
      state.showIssues = true;
      if (state.issues.length === 0) toast('No problems found.');
      renderAll();
    } catch (e) {
      toast(e.message, 'bad');
    }
  }

  window.addEventListener('beforeunload', (e) => {
    if (state.dirty) { e.preventDefault(); e.returnValue = ''; }
  });
  document.addEventListener('keydown', (e) => {
    if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 's') { e.preventDefault(); save(false); return; }
    const typing = e.target.closest && e.target.closest('input, textarea, select, dialog, [contenteditable]');
    if (typing) return; // inside a text box, Ctrl+Z undoes typing as usual
    if ((e.ctrlKey || e.metaKey) && !e.shiftKey && e.key.toLowerCase() === 'z') { e.preventDefault(); undo(); return; }
    if (state.tab !== 'flow') return;
    if (e.key === 'Delete' || e.key === 'Backspace') {
      if (state.selEdge >= 0) { e.preventDefault(); removeEdge(state.selEdge); }
      else if (state.selNode) { e.preventDefault(); removeNode(state.selNode); }
    }
  });

  // ---- shared inputs -----------------------------------------------------------------

  let rowIds = 0;
  function row(label, control, help) {
    const caption = h('label', { class: 'b-label' }, label);
    // Tie the label to its control so screen readers announce it and clicking the label focuses it.
    const target = control && control.matches && control.matches('input, select, textarea') ? control
      : control && control.querySelector ? control.querySelector('input, select, textarea') : null;
    if (target) {
      if (!target.id) target.id = 'b-field-' + (++rowIds);
      caption.setAttribute('for', target.id);
    }
    return h('div', { class: 'b-row' }, caption, control, help ? h('p', { class: 'b-help' }, help) : null);
  }

  function textInput(value, onChange, attrs) {
    const el = h('input', Object.assign({ type: 'text', value: value || '' }, attrs || {}));
    el.addEventListener('input', () => { onChange(el.value); markDirty(); });
    return el;
  }

  /** Grows a textarea to fit its text (up to a limit) so long templates are never clipped. */
  function autosize(el) {
    const fit = () => {
      el.style.height = 'auto';
      el.style.height = Math.min(el.scrollHeight + 2, 340) + 'px';
    };
    el.addEventListener('input', fit);
    requestAnimationFrame(fit);
  }

  function textArea(value, onChange, rows) {
    const el = h('textarea', { rows: rows || 3 });
    el.value = value || '';
    el.addEventListener('input', () => { onChange(el.value); markDirty(); });
    autosize(el);
    return el;
  }

  function numberInput(value, onChange, attrs) {
    const el = h('input', Object.assign({ type: 'number', value: value === null || value === undefined ? '' : value }, attrs || {}));
    el.addEventListener('input', () => {
      const n = el.value === '' ? null : Number(el.value);
      onChange(Number.isFinite(n) ? n : null);
      markDirty();
    });
    return el;
  }

  function select(value, options, onChange) {
    const el = h('select', null, options.map(([v, label]) => h('option', { value: v }, label)));
    el.value = value || '';
    if (el.value !== (value || '') && value) {
      el.appendChild(h('option', { value }, value + ' (unknown)'));
      el.value = value;
    }
    el.addEventListener('change', () => { onChange(el.value); markDirty(); });
    return el;
  }

  function toggle(label, checked, onChange) {
    const box = h('input', { type: 'checkbox', checked: !!checked });
    box.addEventListener('change', () => { onChange(box.checked); markDirty(); });
    return h('label', { class: 'b-toggle' }, box, h('span', null, label));
  }

  /**
   * Formula or template editor with live checking and an insert picker.
   * template=true means plain text with {{formula}} placeholders.
   */
  function formulaInput(value, onChange, opts) {
    opts = opts || {};
    const area = h('textarea', { rows: opts.rows || 2, class: opts.template ? 'b-template' : 'b-formula', spellcheck: opts.template ? 'true' : 'false',
      placeholder: opts.placeholder || null });
    area.value = value || '';
    autosize(area);
    const status = h('div', { class: 'b-fx-status' });
    let token = 0;
    const verify = debounce(async () => {
      const source = area.value;
      const mine = ++token;
      if (!source.trim() || (opts.template && !source.includes('{{'))) { status.textContent = ''; status.className = 'b-fx-status'; return; }
      try {
        const result = await api('POST', '/api/builder/check-formula', { source, template: !!opts.template });
        if (mine !== token) return;
        if (!result.ok) { status.textContent = result.error; status.className = 'b-fx-status bad'; return; }
        const known = knownNames(opts.context);
        const unknown = (result.references || []).filter((r) => !known.has(r.toLowerCase()) && !(opts.extra || []).includes(r.toLowerCase()));
        if (unknown.length) {
          status.textContent = 'Unknown name' + (unknown.length > 1 ? 's' : '') + ': ' + unknown.join(', ') + ' — will be treated as blank.';
          status.className = 'b-fx-status warn';
        } else {
          status.textContent = '✓ Looks good';
          status.className = 'b-fx-status ok';
        }
      } catch (e) {
        if (mine === token) { status.textContent = ''; status.className = 'b-fx-status'; }
      }
    }, 350);
    area.addEventListener('input', () => { onChange(area.value); markDirty(); verify(); });
    if (area.value.trim()) verify();
    const insert = h('button', { type: 'button', class: 'b-fx-btn', title: 'Insert a field or function',
      onclick: () => openPicker(area, opts, () => { onChange(area.value); markDirty(); verify(); }) }, 'ƒx Insert');
    return h('div', { class: 'b-fx' }, area, h('div', { class: 'b-fx-foot' }, status, insert));
  }

  /** Names a formula may mention, for the "unknown name" hint. */
  function knownNames(context) {
    const names = new Set(RESERVED);
    if (isFormTrigger()) state.def.form.fields.forEach((f) => { if (f.key && !LAYOUT.includes(f.type)) names.add(f.key.toLowerCase()); });
    if (context === 'flow') {
      state.def.flow.nodes.forEach((n) => {
        if (n.type === 'task') (n.fields || []).forEach((f) => { if (f.key) names.add(f.key.toLowerCase()); });
        if (n.type === 'set_variable' && n.config.name) names.add(n.config.name.trim().toLowerCase());
        if (n.type === 'fs_lookup' && n.config.saveAs) names.add(n.config.saveAs.trim().toLowerCase());
      });
    }
    return names;
  }

  // The parts of a person picked in a Staff or Student field. A Staff field on its own gives the name in text;
  // in "who" settings it gives the email address.
  function personParts(f) {
    const name = f.label || f.key;
    const parts = f.type === 'staff'
      ? [['email', 'email'], ['name', 'name'], ['title', 'title'], ['location', 'location'], ['department', 'department'], ['district', 'district']]
      : [['name', 'name'], ['id', 'student ID'], ['first', 'first name'], ['last', 'last name'], ['school', 'school'], ['grade', 'grade'], ['academy', 'academy']];
    return parts.map(([part, label]) => [f.key + '.' + part, name + ' (' + label + ')']);
  }

  function pickerValues(opts) {
    const items = [];
    if (opts.columns) opts.columns.forEach((c) => { if (c.key) items.push([c.key, 'This row: ' + (c.label || c.key)]); });
    if (isFormTrigger()) {
      for (const f of state.def.form.fields) {
        if (!f.key || LAYOUT.includes(f.type)) continue;
        if (f.type === 'table') {
          items.push(['COUNT(' + f.key + ')', 'Number of rows in ' + (f.label || f.key)]);
          (f.columns || []).forEach((c) => { if (c.key) items.push([f.key + '.' + c.key, (f.label || f.key) + ' → ' + (c.label || c.key) + ' (list)']); });
        } else if (f.type === 'lookup') {
          items.push([f.key + '.name', (f.label || f.key) + ' (name)']);
          items.push([f.key + '.id', (f.label || f.key) + ' (Freshservice ID)']);
        } else if (f.type === 'department' || f.type === 'location') {
          items.push([f.key + '.name', (f.label || f.key) + ' (name)']);
        } else if (f.type === 'staff' || f.type === 'student') {
          items.push(...personParts(f));
        } else if (f.type === 'attachments') {
          items.push(['COUNT(' + f.key + ')', 'Number of files in ' + (f.label || f.key)]);
        } else if (f.type === 'perdiem') {
          items.push([f.key + '.meals', (f.label || f.key) + ': meals & incidentals a day']);
          items.push([f.key + '.first_last_day', (f.label || f.key) + ': first / last day meals (75%)']);
          items.push([f.key + '.lodging', (f.label || f.key) + ': hotel limit a night']);
        } else if (f.type === 'approval_chain') {
          // A chain is not a simple value; it is used by the "Approval chain" flow step.
        } else {
          items.push([f.key, f.label || f.key]);
        }
      }
      items.push(['submitter.name', 'Name of the person submitting'], ['submitter.email', 'Email of the person submitting']);
    }
    if (opts.context === 'flow') {
      items.push(['ticket.id', 'Ticket number'], ['ticket.status', 'Ticket status (' + state.ticketStatuses.map((s) => s[0] + ' ' + s[1]).join(', ') + ')'],
        ['ticket.priority', 'Ticket priority (1 Low … 4 Urgent)'], ['ticket.subject', 'Ticket subject'],
        ['approval.by', 'Who made the last approval decision'], ['approval.comment', "The approver's comment"],
        ['approval.approved', 'True if the last decision was Approve'], ['run.id', 'Request number in Greenlight'],
        ['JOIN(attachments.name, ", ")', 'Names of all the files uploaded with the request'], ['COUNT(attachments)', 'How many files were uploaded']);
      state.def.flow.nodes.forEach((n) => {
        if (n.type === 'set_variable' && n.config.name) items.push([n.config.name.trim(), 'Value set by “' + (n.label || 'Set value') + '”']);
        if (n.type === 'fs_lookup' && n.config.saveAs) items.push([n.config.saveAs.trim() + '.name', 'Looked up by “' + (n.label || 'Look up') + '”']);
        if (n.type === 'task') (n.fields || []).forEach((f) => {
          if (!f.key || LAYOUT.includes(f.type)) return;
          const at = ' — filled in at “' + (n.label || 'Task') + '”';
          if (f.type === 'staff') personParts(f).forEach(([code, label]) => items.push([code, label + at]));
          else items.push([f.type === 'attachments' ? 'COUNT(' + f.key + ')' : f.key, (f.label || f.key) + at]);
        });
      });
      if (state.def.flow.nodes.some((n) => n.type === 'task'))
        items.push(['task.by', 'Who completed the last task'], ['task.step', 'Name of the last task completed']);
    }
    return items;
  }

  /** Fields a rule can test, with the kind of value each holds (for the plain-language rule maker). */
  function ruleSubjects(opts) {
    const byKey = new Map();
    const add = (f) => { if (f.key) byKey.set(f.key.toLowerCase(), f); };
    (opts.columns || []).forEach(add);
    if (isFormTrigger()) state.def.form.fields.forEach(add);
    if (opts.context === 'flow') state.def.flow.nodes.forEach((n) => { if (n.type === 'task') (n.fields || []).forEach(add); });
    const numeric = ['number', 'currency', 'calculated'];
    const kindOf = (f) => {
      const choices = (f.options || []).map((o) => [o, o]);
      if (numeric.includes(f.type)) return { kind: 'number' };
      if (f.type === 'date') return { kind: 'date' };
      if (f.type === 'select' || f.type === 'radio') return { kind: 'choice', options: choices };
      if (f.type === 'multiselect') return { kind: 'multi', options: choices };
      if (f.type === 'checkbox') return { kind: 'bool' };
      return { kind: 'text' };
    };
    const FLOW = {
      'ticket.priority': { kind: 'numchoice', options: [['1', 'Low'], ['2', 'Medium'], ['3', 'High'], ['4', 'Urgent']] },
      'ticket.status': { kind: 'numchoice', options: state.ticketStatuses },
      'approval.approved': { kind: 'bool' }, 'ticket.id': { kind: 'number' }, 'run.id': { kind: 'number' },
    };
    const out = [];
    for (const [code, label] of pickerValues(opts)) {
      if (/^COUNT\(/i.test(code)) { out.push({ code, label, kind: 'number' }); continue; }
      if (code.includes('(')) continue;
      const dot = code.indexOf('.');
      const f = byKey.get((dot < 0 ? code : code.slice(0, dot)).toLowerCase());
      if (FLOW[code]) out.push(Object.assign({ code, label }, FLOW[code]));
      else if (f && dot < 0) out.push(Object.assign({ code, label }, kindOf(f)));
      else if (f && f.type === 'table') {
        const col = (f.columns || []).find((c) => c.key && c.key.toLowerCase() === code.slice(dot + 1).toLowerCase());
        if (opts.forCalc && col && numeric.includes(col.type)) out.push({ code, label: (f.label || f.key) + ' → ' + (col.label || col.key) + ' (all rows)', kind: 'column' });
      } else if (f && (f.type === 'lookup' && code.endsWith('.id') || f.type === 'perdiem')) out.push({ code, label, kind: 'number' });
      else if (f || dot >= 0) out.push({ code, label, kind: 'text' });
      else out.push({ code, label, kind: 'any' });  // a value set by a "Set value" step: could be text or a number
    }
    // Picked things (a device, a department, a person…) can at least be tested for "filled in / empty".
    for (const f of byKey.values())
      if (['lookup', 'department', 'location', 'staff', 'student'].includes(f.type) && !out.some((x) => x.code.toLowerCase() === f.key.toLowerCase()))
        out.push({ code: f.key, label: f.label || f.key, kind: 'presence' });
    return out;
  }

  const rules = SF.builderRules({ h, formulaInput, subjects: ruleSubjects });

  function openPicker(area, opts, done) {
    const search = h('input', { type: 'search', placeholder: 'Search fields and functions…' });
    const list = h('div', { class: 'picker-list' });
    const dialog = h('dialog', { class: 'dialog picker' },
      h('div', { class: 'row-between' }, h('h2', null, 'Insert'), h('button', { type: 'button', class: 'icon-btn', 'aria-label': 'Close', onclick: () => dialog.close() }, '×')),
      search, list);
    const start = area.selectionStart ?? area.value.length;
    const end = area.selectionEnd ?? area.value.length;

    function insert(text, isFunction) {
      let piece = text;
      if (opts.template) {
        // Inside an open {{ … the piece goes in bare; otherwise wrap it as a placeholder.
        const before = area.value.slice(0, start);
        const inside = before.lastIndexOf('{{') > before.lastIndexOf('}}');
        if (!inside) piece = '{{' + text + (isFunction ? ')' : '') + '}}';
      }
      area.value = area.value.slice(0, start) + piece + area.value.slice(end);
      dialog.close();
      area.focus();
      const caret = start + piece.length - (opts.template && piece.endsWith(')}}') ? 3 : 0);
      area.setSelectionRange(caret, caret);
      done();
    }

    function render() {
      const q = search.value.trim().toLowerCase();
      list.textContent = '';
      const valuesMatched = pickerValues(opts).filter(([code, label]) => !q || code.toLowerCase().includes(q) || label.toLowerCase().includes(q));
      if (valuesMatched.length) {
        list.appendChild(h('div', { class: 'picker-head' }, 'Fields and values'));
        valuesMatched.forEach(([code, label]) => list.appendChild(
          h('button', { type: 'button', class: 'picker-item', onclick: () => insert(code, false) }, h('code', null, code), h('span', null, label))));
      }
      const functions = catalog.filter((f) => !q || f.name.toLowerCase().includes(q) || f.description.toLowerCase().includes(q));
      let category = null;
      for (const f of functions) {
        if (f.category !== category) { category = f.category; list.appendChild(h('div', { class: 'picker-head' }, category + ' functions')); }
        list.appendChild(h('button', { type: 'button', class: 'picker-item', onclick: () => insert(f.name + '(', true) },
          h('code', null, f.signature), h('span', null, f.description)));
      }
      if (!list.firstChild) list.appendChild(h('p', { class: 'muted' }, 'Nothing matches.'));
    }
    search.addEventListener('input', render);
    dialog.addEventListener('close', () => dialog.remove());
    document.body.appendChild(dialog);
    render();
    dialog.showModal();
    search.focus();
  }

  // ---- top bar -----------------------------------------------------------------------

  const top = h('div', { class: 'bld-top' });
  const issuesBox = h('div', { class: 'bld-issues', hidden: true });
  const body = h('div', { class: 'bld-body' });

  function renderTop() {
    const errors = state.issues.filter((i) => i.severity === 'error').length;
    const warnings = state.issues.length - errors;
    const status = !state.isPublished ? h('span', { class: 'pill muted' }, 'Draft — not published')
      : state.hasUnpublishedChanges || state.dirty ? h('span', { class: 'pill warn' }, 'Live v' + state.publishedVersion + ' · unpublished changes')
        : h('span', { class: 'pill ok' }, 'Live · v' + state.publishedVersion);
    const tabs = [['form', 'Form'], ['flow', 'Flow'], ['preview', 'Preview'], ['settings', 'Settings']]
      .filter(([id]) => isFormTrigger() || (id !== 'form' && id !== 'preview'))
      // Owners who are not admins change the flow only; the form is the administrators'.
      .filter(([id]) => state.canEditForm || id !== 'form');
    top.textContent = '';
    top.append(
      h('div', { class: 'bld-title' },
        h('a', { class: 'icon-btn', href: '/Builder', title: 'Back to workflows', 'aria-label': 'Back to workflows' }, '←'),
        h('div', null, h('strong', null, state.meta.name || 'Untitled workflow'), h('div', null, status,
          state.dirty ? h('span', { class: 'muted small' }, ' Unsaved changes') : null))),
      h('div', { class: 'bld-tabs', role: 'tablist' }, tabs.map(([id, label]) =>
        h('button', { type: 'button', role: 'tab', class: state.tab === id ? 'on' : '', 'aria-selected': state.tab === id ? 'true' : 'false',
          onclick: () => { state.tab = id; renderAll(); } }, label))),
      h('div', { class: 'bld-actions' },
        state.issues.length ? h('button', { type: 'button', class: 'btn small ' + (errors ? 'ghost-danger' : ''),
          onclick: () => { state.showIssues = !state.showIssues; renderIssues(); } },
        (errors ? errors + ' problem' + (errors === 1 ? '' : 's') : '') + (errors && warnings ? ', ' : '') + (warnings ? warnings + ' warning' + (warnings === 1 ? '' : 's') : '')) : null,
        h('button', { type: 'button', class: 'btn small', disabled: !undoStack.length, title: 'Undo the last change to steps or fields (Ctrl+Z)', onclick: undo }, 'Undo'),
        h('button', { type: 'button', class: 'btn small', onclick: check }, 'Check'),
        h('button', { type: 'button', class: 'btn small', disabled: state.saving, onclick: () => save(false) }, state.saving ? 'Saving…' : 'Save draft'),
        isFormTrigger() ? h('button', { type: 'button', class: 'btn small', disabled: state.saving, onclick: testDraft,
          title: 'Fill in the draft form and send a test request: every step comes to you, help desk steps are pretend' }, 'Test') : null,
        isFormTrigger() ? h('button', { type: 'button', class: 'btn small', disabled: state.saving, onclick: printPreview,
          title: 'Save the draft and open its printout with blank answers, to check where the printed pages break' }, 'Print preview') : null,
        h('button', { type: 'button', class: 'btn small primary', disabled: state.saving, onclick: () => save(true) }, 'Publish')));
  }

  // Queue #28: save the draft, then fill it in as a test request (every approval and task comes to you).
  async function testDraft() {
    if (state.dirty) {
      await save(false);
      if (state.dirty) return; // the save failed and said why
    }
    const errors = state.issues.filter((i) => i.severity === 'error').length;
    if (errors) {
      state.showIssues = true;
      renderIssues();
      toast('Fix ' + errors + ' problem' + (errors === 1 ? '' : 's') + ' before testing.', 'bad');
      return;
    }
    window.location.href = '/Start/' + encodeURIComponent(workflowId) + '?test=1';
  }

  // Queue #133: the saved draft's printout (blank answers) in a new tab, to place page breaks.
  async function printPreview() {
    if (state.dirty) {
      await save(false);
      if (state.dirty) return; // the save failed and said why
    }
    const url = '/Builder/PrintPreview/' + encodeURIComponent(workflowId);
    if (!window.open(url, '_blank')) window.location.href = url;
  }

  function renderIssues() {
    issuesBox.hidden = !state.showIssues || state.issues.length === 0;
    issuesBox.textContent = '';
    if (issuesBox.hidden) return;
    issuesBox.appendChild(h('div', { class: 'row-between' }, h('strong', null, 'Check results'),
      h('button', { type: 'button', class: 'icon-btn', 'aria-label': 'Hide', onclick: () => { state.showIssues = false; renderIssues(); } }, '×')));
    for (const issue of state.issues) {
      issuesBox.appendChild(h('button', { type: 'button', class: 'issue ' + issue.severity, onclick: () => goToIssue(issue) },
        h('span', { class: 'pill ' + (issue.severity === 'error' ? 'bad' : 'warn') }, issue.severity === 'error' ? 'Problem' : 'Warning'),
        h('span', null, issue.message)));
    }
  }

  function goToIssue(issue) {
    if (issue.area === 'form') {
      state.tab = 'form';
      state.selField = state.def.form.fields.findIndex((f) => f.key === issue.target);
    } else if (issue.area === 'flow') {
      state.tab = 'flow';
      state.selNode = issue.target || null;
      state.selEdge = -1;
    } else {
      state.tab = 'settings';
    }
    renderAll();
  }

  const issueTargets = (area) => new Set(state.issues.filter((i) => i.area === area && i.severity === 'error' && i.target).map((i) => i.target));

  function renderAll() {
    if (preview) { preview.destroy(); preview = null; }
    renderTop();
    renderIssues();
    body.textContent = '';
    body.className = 'bld-body tab-' + state.tab;
    if (state.tab === 'form') renderFormTab();
    else if (state.tab === 'flow') renderFlowTab();
    else if (state.tab === 'preview') renderPreviewTab();
    else renderSettingsTab();
  }

  // ---- the tabs ------------------------------------------------------------------------
  // Queue #108: the Form tab, the Flow canvas and the step settings live in builder-form.js, builder-flow.js and
  // builder-steps.js (loaded before this file). Each gets the shared helpers and state through ctx.

  const ctx = { COLUMN_TYPES, FIELD_GROUPS, FIELD_TYPES, HELP_DESK_STEPS, LAYOUT, LOOKUP_SOURCES, NODE_INFO,
    NODE_TYPES, NODE_W, TASK_FIELD_TYPES, api, autoKeys, body, clean, fieldKeys, formulaInput, h, isFormTrigger,
    issueTargets, markDirty, numberInput, openGroups, portsOf, remember, renderAll, renderTop, row, rules,
    select, siteEscalate, siteRemind, slug, state, textArea, textInput, toast, toggle, undoStack, uniqueKey,
    workflowId };
  Object.assign(ctx, SF.builderForm(ctx));
  Object.assign(ctx, SF.builderFlow(ctx));
  Object.assign(ctx, SF.builderSteps(ctx));
  const { renderFormTab, renderFlowTab, nodeById, removeEdge, removeNode } = ctx;

  // ---- preview and settings ----------------------------------------------------------

  function renderPreviewTab() {
    const holder = h('div', { class: 'form-shell tone-' + state.meta.color + (state.letterhead ? ' has-letterhead' : '') },
      state.letterhead ? h('img', { class: 'letterhead', src: state.letterhead.url, alt: 'Letterhead' }) : null);
    body.append(h('section', { class: 'bld-preview' },
      h('p', { class: 'muted' }, 'This is the form as people will see it, using your unsaved changes. Field logic is live; submitting only checks validation.'),
      holder));
    const mount = h('div');
    holder.append(h('header', { class: 'form-head' }, h('div', null, h('h1', null, state.meta.name || 'Untitled workflow'),
      state.meta.description ? h('p', { class: 'sub' }, state.meta.description) : null)), mount);
    const definition = JSON.parse(JSON.stringify(state.def.form));
    const run = (values, init) => api('POST', '/api/forms/evaluate', { definition, values, init });
    preview = window.SF.mountForm(mount, {
      definition, preview: true,
      evaluate: run,
      submit: async (values) => {
        const result = await run(values, false);
        if (result.valid) toast('The form is valid. In the live form this would now start the flow.');
        return { ok: result.valid, state: result, runId: null };
      },
    });
  }

  /** "Everyone" or a set of registered Entra groups. Applies as soon as the workflow is saved, without publishing. */
  function audienceEditor() {
    const box = h('div', { class: 'b-audience' });
    const groups = state.groups || [];
    const limited = state.meta.audienceGroups.length > 0;
    const choice = (value, title, text) => {
      const radio = h('input', { type: 'radio', name: 'audience', checked: limited === value });
      radio.addEventListener('change', () => {
        state.meta.audienceGroups = value && groups.length ? [groups[0].id] : [];
        markDirty();
        renderAll();
      });
      radio.disabled = value && groups.length === 0;
      return h('label', { class: 'choice' }, radio, h('span', null, h('strong', null, title), h('small', null, text)));
    };
    box.append(
      choice(false, 'Everyone who can sign in', 'The form appears on the home page for all staff.'),
      choice(true, 'Only members of these groups', groups.length
        ? 'People outside the chosen groups do not see the form at all.'
        : 'No Entra groups have been registered yet. An admin adds them under Admin → People and Roles.'));
    if (limited) {
      const list = h('div', { class: 'b-checks' });
      for (const group of groups) {
        const check = h('input', { type: 'checkbox', checked: state.meta.audienceGroups.includes(group.id) });
        check.addEventListener('change', () => {
          const chosen = new Set(state.meta.audienceGroups);
          if (check.checked) chosen.add(group.id); else chosen.delete(group.id);
          // Unticking the last group would silently mean "everyone"; keep at least one ticked.
          if (chosen.size === 0) { check.checked = true; toast('Choose at least one group, or pick “Everyone who can sign in”.', 'bad'); return; }
          state.meta.audienceGroups = Array.from(chosen);
          markDirty();
        });
        list.appendChild(h('label', { class: 'b-toggle' }, check, h('span', null, group.name)));
      }
      const stale = state.meta.audienceGroups.filter((id) => !groups.some((g) => g.id === id));
      if (stale.length) list.appendChild(h('p', { class: 'b-fx-status bad' }, 'This workflow refers to a group that is no longer registered. Tick the groups you want and save.'));
      box.append(list, h('p', { class: 'b-help' }, 'This takes effect as soon as you save — it does not wait for Publish. Owners and admins can always open the form to test it.'));
    }
    return box;
  }

  function renderSettingsTab() {
    if (!state.canEditForm) {
      body.append(h('section', { class: 'bld-settings panel' },
        h('h3', null, 'About this workflow'),
        h('p', null, h('strong', null, state.meta.name)),
        state.meta.description ? h('p', { class: 'muted' }, state.meta.description) : null,
        h('p', { class: 'b-help' }, 'You are an owner of this workflow: you can change its steps on the Flow tab and publish them. The form — its questions, name, who can submit it and who looks after it — is changed by an administrator.'),
        h('h3', null, 'Owners'),
        h('p', null, (state.meta.owners || []).join(', ') || '—')));
      body.append(versionsPanel());
      return;
    }
    const trigger = state.def.trigger;
    const swatches = h('div', { class: 'swatches' }, COLORS.map((color) =>
      h('button', { type: 'button', class: 'swatch tone-' + color + (state.meta.color === color ? ' on' : ''), title: color, 'aria-label': color,
        onclick: () => { state.meta.color = color; markDirty(); renderAll(); } })));
    const triggerChoice = (value, title, text) => {
      const radio = h('input', { type: 'radio', name: 'trigger', checked: trigger.type === value });
      radio.addEventListener('change', () => {
        trigger.type = value;
        const start = state.def.flow.nodes.find((n) => n.type === 'start');
        if (start && ['Form submitted', 'Ticket event received'].includes(start.label)) start.label = value === 'ticket' ? 'Ticket event received' : 'Form submitted';
        markDirty();
        renderAll();
      });
      return h('label', { class: 'choice' }, radio, h('span', null, h('strong', null, title), h('small', null, text)));
    };
    const panel = h('section', { class: 'bld-settings panel' },
      h('h3', null, 'About this workflow'),
      row('Name', textInput(state.meta.name, (v) => { state.meta.name = v; renderTop(); }, { maxlength: 200 })),
      row('Description', textArea(state.meta.description, (v) => { state.meta.description = v; }, 2), 'Shown on the home page card.'),
      row('Category', select(state.meta.category || '', [['', 'No category (shown under “Other”)']]
        .concat((state.categories || []).map((c) => [c, c]))
        .concat(state.meta.category && !(state.categories || []).some((c) => c.toLowerCase() === state.meta.category.toLowerCase()) ? [[state.meta.category, state.meta.category + ' (not in the list)']] : []),
        (v) => { state.meta.category = v; }),
        'Forms are grouped by category on the home page.' + (state.isAdmin ? ' Admins add, rename and order categories on Admin → Categories.' : '')),
      row('Colour', swatches),
      h('h3', null, 'Who looks after it'),
      row('Owners', textArea(state.meta.owners.join('\n'), (v) => { state.meta.owners = v.split(/[\s,;]+/).map((o) => o.trim()).filter(Boolean); }, 3),
        'One email per line. Owners (and admins) can edit this workflow, and see, retry and cancel its requests. Other builders cannot.'),
      trigger.type === 'ticket' ? null : h('h3', null, 'Who can submit it'),
      trigger.type === 'ticket' ? null : audienceEditor(),
      h('h3', null, 'How it starts'),
      triggerChoice('form', 'Someone fills in a form', 'Appears on the home page for everyone who signs in.'),
      state.isAdmin || trigger.type === 'ticket' ? triggerChoice('ticket', 'A Freshservice ticket event', 'Starts when Freshservice sends a ticket to the Greenlight webhook. Runs once per ticket.') : null);
    if (trigger.type === 'ticket') {
      panel.append(row('Only start when', rules.condition(trigger.condition, (v) => { trigger.condition = clean(v); }, { context: 'flow', placeholder: 'e.g. ticket.priority >= 3', empty: 'Every ticket event starts it.' }),
        'Leave blank to start for every ticket event. Uses the ticket\'s API values: status 2 Open … 5 Closed, priority 1 Low … 4 Urgent.'));
      if (state.def.form.fields.length) panel.append(h('p', { class: 'flash warn' }, 'This workflow has form fields from when it was form-based. They are ignored while it starts from a ticket event.'));
    }
    body.append(panel);
    if (trigger.type !== 'ticket') body.append(letterheadPanel());
    body.append(versionsPanel());
  }

  /** The form's letterhead, picked from the library on Admin → Letterheads (queue #72; admins change it). */
  function letterheadPanel() {
    const current = state.letterhead;
    const choose = async (v) => {
      try {
        const result = await api('PUT', '/api/builder/' + workflowId + '/letterhead', { letterheadId: v ? Number(v) : null });
        state.letterhead = result.letterhead || null;
        window.SF.toast(state.letterhead ? 'Letterhead set. It shows on the form and its printout straight away.' : 'Letterhead removed from this form.');
      } catch (e) { window.SF.toast(e.message, 'bad'); }
      renderAll();
    };
    const canChange = state.canEditForm;
    const options = [['', 'No letterhead']].concat((state.letterheads || []).map((l) => [String(l.id), l.name]));
    // Saved at once, so not through select() (that would mark the form as having unsaved changes).
    const picker = h('select', null, options.map(([v, label]) => h('option', { value: v }, label)));
    picker.value = current ? String(current.id) : '';
    picker.addEventListener('change', () => choose(picker.value));
    return h('section', { class: 'bld-settings panel' },
      h('h3', null, 'Letterhead'),
      h('p', { class: 'b-help' }, 'A picture across the top of the form and of its printout or PDF, chosen from the letterheads admins upload on Admin → Letterheads. It takes effect straight away (it is not part of a published version).'),
      canChange
        ? row('Letterhead', picker,
          (state.letterheads || []).length ? null : 'The library is empty: upload one on Admin → Letterheads first.')
        : h('p', { class: 'muted small' }, current ? current.name + ' — only an administrator can change it.' : 'No letterhead. Only an administrator can change it.'),
      current ? h('div', { class: 'letterhead-preview' }, h('img', { src: current.url, alt: 'Current letterhead' }), h('span', { class: 'muted small' }, current.name)) : null);
  }

  function versionsPanel() {
    const list = h('div', { class: 'muted' }, 'Loading…');
    const panel = h('section', { class: 'bld-settings panel' },
      h('h3', null, 'Version history'),
      h('p', { class: 'b-help' }, state.canEditForm
        ? 'Every time you publish, that version is kept. Restoring one puts it back as the draft — staff see no change until you publish it.'
        : 'Every time the workflow is published, that version is kept. Restoring one puts its steps back into the draft (the form is not changed) — staff see no change until you publish it.'),
      list,
      h('h3', null, 'Move or back up'),
      h('p', { class: 'b-help' }, 'Export downloads this workflow (the current saved draft) as a file. Import it from the Workflows page, here or on another Greenlight site.'),
      h('a', { class: 'btn small', href: '/Builder?handler=Export&id=' + workflowId, download: '' }, 'Export this workflow'),
      state.canEditForm ? importIntoPanel() : null);
    api('GET', '/api/builder/' + workflowId + '/versions').then((data) => {
      list.textContent = '';
      list.className = '';
      if (!data.versions.length) { list.appendChild(h('p', { class: 'muted' }, state.isPublished ? 'History starts with the next version you publish.' : 'Nothing has been published yet.')); return; }
      list.appendChild(h('ul', { class: 'version-list' }, data.versions.map((v) => h('li', null,
        h('span', null, h('strong', null, 'Version ' + v.version), ' ', v.isLive ? h('span', { class: 'pill ok tiny' }, 'Live') : null,
          h('div', { class: 'muted small' }, v.publishedAt + (v.publishedBy ? ' · ' + v.publishedBy : ''))),
        v.sameAsDraft ? h('span', { class: 'muted small' }, 'Same as the draft')
          : h('button', { type: 'button', class: 'btn small', onclick: async () => {
            if (!window.confirm('Replace the current draft with version ' + v.version + '?' + (state.dirty ? ' Your unsaved changes will be lost.' : ' The draft as it is now will be lost unless it was published.'))) return;
            try {
              await api('POST', '/api/builder/' + workflowId + '/versions/' + v.version + '/restore');
              state.dirty = false;
              window.location.reload();
            } catch (e) { window.alert(e.message); }
          } }, 'Restore as draft')))));
    }).catch((e) => { list.textContent = e.message; });
    return panel;
  }

  /**
   * Queue #129: replace this workflow's draft with a workflow file. The server first says what would change (fields that
   * disappear, saved drafts, this site's settings it keeps); "Replace the draft" then saves it. Nothing goes live until Publish.
   */
  function importIntoPanel() {
    const result = h('div', { class: 'import-into-result', 'aria-live': 'polite' });
    const input = h('input', { type: 'file', id: 'import-into-file', class: 'visually-hidden', accept: '.json,application/json', 'aria-label': 'Import a workflow file into this workflow' });
    let file = null;
    const send = (confirm) => api('POST', '/api/builder/' + workflowId + '/import', { file: file.text, fileName: file.name, confirm });
    const show = (data) => {
      result.textContent = '';
      if (data.sameAsDraft) { result.append(h('p', { class: 'flash' }, 'That file is the same as the draft — nothing to change.')); return; }
      const box = h('div', { class: 'flash warn' }, h('strong', null, 'Replace the draft with “' + (data.fileName || file.name) + '”?'));
      const points = [];
      points.push(!data.isPublished ? 'This workflow has not been published yet, so the draft as it is now is replaced for good.'
        : data.unpublishedChanges ? 'The draft has changes that were never published; they are replaced for good. Published versions stay in the history above.'
          : 'Staff keep using the live version until you publish. You can go back with the version history above.');
      if (state.dirty) points.push('Your unsaved changes on this page are lost.');
      if (data.gone.length) {
        points.push(h('span', null, 'These fields are not in the file, so they disappear' + (data.savedDrafts ? ' and the ' + data.savedDrafts + ' saved draft' + (data.savedDrafts === 1 ? '' : 's') + ' (“Save for later”) lose those answers' : '') + ': ',
          data.gone.map((g, i) => h('span', null, i ? ', ' : '', h('strong', null, g.label), ' ', h('code', null, g.key)))));
      } else points.push('Every field of the draft is still in the file' + (data.savedDrafts ? ', so the ' + data.savedDrafts + ' saved draft' + (data.savedDrafts === 1 ? '' : 's') + ' keep their answers.' : '.'));
      (data.warnings || []).forEach((w) => points.push(h('strong', null, w)));
      if (data.kept.length) points.push('Kept from this site because the file leaves it blank: ' + data.kept.join('; ') + '.');
      points.push('Kept as it is: the name, description, colour, owners, who can submit, the letterhead, the link and every request already sent (they keep their own version).');
      if (data.problems) points.push(data.problems + ' thing' + (data.problems === 1 ? '' : 's') + ' to fix before it can be published — often an approval chain, department or group that does not exist on this site.');
      box.append(h('ul', null, points.map((p) => h('li', null, p))),
        h('div', { class: 'actions' },
          h('button', { type: 'button', class: 'btn small primary', onclick: async () => {
            try {
              await send(true);
              state.dirty = false;
              window.location.reload();
            } catch (e) { toast(e.message, 'bad'); }
          } }, 'Replace the draft'),
          h('button', { type: 'button', class: 'btn small', onclick: () => { result.textContent = ''; } }, 'Cancel')));
      result.append(box);
    };
    input.addEventListener('change', async () => {
      const chosen = input.files && input.files[0];
      input.value = '';
      if (!chosen) return;
      result.textContent = '';
      try {
        file = { name: chosen.name, text: await chosen.text() };
        show(await send(false));
      } catch (e) { result.append(h('p', { class: 'flash bad' }, e.message)); }
      result.scrollIntoView({ block: 'nearest' });   // Queue #132: show the whole confirm box or message
    });
    return h('div', { class: 'import-into' },
      h('p', { class: 'b-help' }, 'Import a file into this workflow to replace its draft with the file’s form and steps, for example an updated template. You see what changes before anything is replaced.'),
      h('label', { class: 'btn small', for: 'import-into-file' }, 'Import a file into this workflow'), input, result);
  }

  root.textContent = '';
  root.append(top, issuesBox, body);
  load();
})();
