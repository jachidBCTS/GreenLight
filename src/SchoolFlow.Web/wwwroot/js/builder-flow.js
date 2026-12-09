// Workflow builder: the Flow tab canvas (steps as boxes, dragging, arrows between them).
// Split out of builder.js (queue #108). builder.js calls SF.builderFlow(ctx) once, with the shared helpers and state;
// all text is placed with textContent (through SF.h), never innerHTML.
(function () {
  'use strict';

  window.SF.builderFlow = function (ctx) {
    const { state, NODE_INFO, remember, isFormTrigger, portsOf, markDirty, renderAll, toast, fieldKeys, uniqueKey, h,
      NODE_TYPES, HELP_DESK_STEPS, body, NODE_W, issueTargets, undoStack, renderTop } = ctx;

    // ---- flow tab ----------------------------------------------------------------------

    let canvas = null, canvasInner = null, svg = null;
    const nodeEls = new Map();
    const SVG_NS = 'http://www.w3.org/2000/svg';
    const nodeById = (id) => state.def.flow.nodes.find((n) => n.id === id);

    function newNodeId(type) {
      const base = type.replace(/^fs_/, '');
      let id;
      do { id = base + '_' + Math.random().toString(36).slice(2, 7); } while (nodeById(id));
      return id;
    }

    function addNode(type) {
      const info = NODE_INFO[type];
      const anchor = nodeById(state.selNode);
      let x, y;
      if (anchor) { x = anchor.x; y = anchor.y + ((nodeEls.get(anchor.id)?.offsetHeight) || 90) + 50; }
      else { x = Math.round((canvas.scrollLeft + 80) / 10) * 10; y = Math.round((canvas.scrollTop + 60) / 10) * 10; }
      // Nudge sideways until it does not sit on top of another step.
      while (state.def.flow.nodes.some((n) => Math.abs(n.x - x) < 40 && Math.abs(n.y - y) < 40)) x += 260;
      remember();
      const node = { id: newNodeId(type), type, label: info.label, x, y, config: {}, customFields: {} };
      if (type === 'fs_create_ticket') Object.assign(node.config, { subject: '', priority: '2', status: '2', attachFiles: 'true' });
      if (type === 'fs_add_note') node.config.visibility = 'private';
      if (type === 'task') node.fields = [];
      if (type === 'fs_lookup') Object.assign(node.config, { kind: 'requester', saveAs: 'person' });
      if (type === 'wait_ticket') node.config.until = 'IN(ticket.status, 4, 5)';
      if (type === 'end') node.label = 'Done';
      if (type === 'approval_chain') {
        // Point at the form's chain and department fields when it has them.
        const chainField = state.def.form.fields.find((f) => f.type === 'approval_chain');
        const departmentField = state.def.form.fields.find((f) => f.type === 'department');
        if (chainField) Object.assign(node.config, { chainSource: 'field', chainField: chainField.key });
        if (departmentField) Object.assign(node.config, { departmentSource: 'field', departmentField: departmentField.key });
      }
      if (type === 'notify') Object.assign(node.config, { to: isFormTrigger() ? '{{submitter.email}}' : '', subject: '' });
      if (type === 'memo') {
        node.label = 'Board memo';
        node.memo = { paragraphs: [{ text: '' }] };
      }
      state.def.flow.nodes.push(node);
      // Convenience: if the selected step has a free single output, connect it.
      if (anchor) {
        const free = portsOf(anchor.type).map(([p]) => p).filter((p) => !state.def.flow.edges.some((e) => e.from === anchor.id && e.port === p));
        if (free.length === 1) state.def.flow.edges.push({ from: anchor.id, port: free[0], to: node.id });
      }
      state.selNode = node.id;
      state.selEdge = -1;
      markDirty();
      renderAll();
      nodeEls.get(node.id)?.scrollIntoView({ block: 'nearest', inline: 'nearest' });
    }

    function removeNode(id) {
      const node = nodeById(id);
      if (!node) return;
      if (node.type === 'start') { toast('The Start step cannot be removed.', 'bad'); return; }
      remember();
      state.def.flow.nodes = state.def.flow.nodes.filter((n) => n.id !== id);
      state.def.flow.edges = state.def.flow.edges.filter((e) => e.from !== id && e.to !== id);
      state.selNode = null;
      markDirty();
      renderAll();
    }

    /** Copies a step (with its settings and, for a task, its fields under new keys) next to the original. */
    function duplicateNode(id) {
      const node = nodeById(id);
      if (!node || node.type === 'start') return;
      remember();
      const copy = JSON.parse(JSON.stringify(node));
      copy.id = newNodeId(node.type);
      copy.x = node.x + 30;
      copy.y = node.y + 30;
      copy.label = (node.label || '') + ' (copy)';
      if (Array.isArray(copy.fields) && copy.fields.length) {
        // Answers are stored by key, and keys must be unique across the form and every task.
        const taken = fieldKeys().concat(state.def.flow.nodes.flatMap((n) => (n.fields || []).map((f) => f.key)));
        const renamed = {};
        for (const f of copy.fields) {
          if (!f.key) continue;
          const fresh = uniqueKey(f.key, taken);
          taken.push(fresh);
          renamed[f.key] = fresh;
          f.key = fresh;
        }
        // Formulas inside the copied task that read its own fields read the copies.
        const swap = (text) => typeof text !== 'string' ? text
          : text.replace(/[A-Za-z_][A-Za-z0-9_]*/g, (word) => Object.prototype.hasOwnProperty.call(renamed, word) ? renamed[word] : word);
        for (const f of copy.fields) {
          for (const prop of ['formula', 'default', 'requiredWhen', 'visibleWhen']) if (f[prop]) f[prop] = swap(f[prop]);
          for (const rule of f.rules || []) rule.check = swap(rule.check);
        }
      }
      state.def.flow.nodes.push(copy);
      state.selNode = copy.id;
      state.selEdge = -1;
      markDirty();
      renderAll();
      toast('Step duplicated. Connect it where it should run.');
    }

    function removeEdge(index) {
      remember();
      state.def.flow.edges.splice(index, 1);
      state.selEdge = -1;
      markDirty();
      renderAll();
    }

    function nodeSummary(n) {
      const c = n.config || {};
      switch (n.type) {
        case 'start': return isFormTrigger() ? 'When the form is submitted' : 'When Freshservice sends a ticket event';
        case 'condition': return c.expression || 'No condition yet';
        case 'approval': return c.approvers ? 'Ask ' + c.approvers : 'No approver yet';
        case 'approval_chain': {
          const parts = [];
          if (c.chainSource === 'template') parts.push('a saved chain');
          if (c.chainSource === 'field') parts.push('the requester\'s chain');
          if (c.departmentSource === 'field' || c.departmentSource === 'fixed') parts.push('the department\'s final approver');
          return parts.length ? 'Runs ' + parts.join(', then ') : 'Nobody to approve yet';
        }
        case 'task': return (c.assignees ? c.assignees + ' ' : 'Nobody yet — ') + ((n.fields || []).length ? 'fills in ' + n.fields.map((f) => f.label || f.key).join(', ') : 'marks it done');
        case 'notify': return c.to ? 'To ' + c.to + (c.subject ? ': ' + c.subject : '') : 'No recipients yet';
        case 'memo': {
          const m = n.memo || {};
          const count = (m.paragraphs || []).filter((p) => (p.text || '').trim()).length;
          return (m.re ? 'RE: ' + m.re : count + ' paragraph' + (count === 1 ? '' : 's')) + (c.reviewers ? ' · checked by ' + c.reviewers : '');
        }
        case 'fs_create_ticket': return c.subject || 'No subject yet';
        case 'fs_update_ticket': return 'Change ' + (['status', 'priority', 'priorityFormula', 'groupId', 'responderId'].filter((k) => c[k]).map((k) => k.replace('Formula', '').replace('Id', '')).concat(Object.keys(n.customFields || {})).join(', ') || 'nothing yet');
        case 'fs_add_note': return (c.visibility === 'public' ? 'Public: ' : 'Private: ') + (c.body || 'empty');
        case 'fs_service_request': return c.itemId ? 'Catalog item ' + c.itemId : 'No catalog item yet';
        case 'fs_lookup': return (c.kind === 'ticket' ? 'Ticket' : 'Person') + ' → ' + (c.saveAs || '?');
        case 'wait_ticket': return c.until ? 'Until ' + c.until : 'Until any update';
        case 'set_variable': return (c.name || '?') + ' = ' + (c.expression || '?');
        case 'end': return c.outcome === 'rejected' ? 'Ends as “Not approved”' : 'Ends as “Completed”';
        default: return '';
      }
    }

    function renderFlowTab() {
      const palette = h('aside', { class: 'bld-palette' }, h('h3', null, 'Add a step'),
        NODE_TYPES.filter((t) => state.isAdmin || !HELP_DESK_STEPS.includes(t.type)).map((t) => h('button', { type: 'button', class: 'pal-item tone-' + t.tone, onclick: () => addNode(t.type) },
          h('strong', null, t.label), h('small', null, t.hint))),
        state.isAdmin ? null : h('p', { class: 'b-help' }, 'Help desk (Freshservice) steps are added by administrators.'),
        h('p', { class: 'b-help' }, 'Drag from a dot under a step to another step to connect them. Select a step or line and press Delete to remove it.'));
      svg = document.createElementNS(SVG_NS, 'svg');
      svg.setAttribute('class', 'fl-edges');
      canvasInner = h('div', { class: 'fl-inner' });
      canvasInner.appendChild(svg);
      canvas = h('section', { class: 'bld-center fl-canvas', onpointerdown: (e) => {
        if (e.target === canvas || e.target === canvasInner || e.target === svg) {
          if (state.selNode || state.selEdge >= 0) { state.selNode = null; state.selEdge = -1; renderAll(); }
        }
      } }, canvasInner);
      const inspector = h('aside', { class: 'bld-inspector' });
      body.append(palette, canvas, inspector);
      renderNodes();
      if (!lastScroll.set) {
        // First visit: on a narrow screen, bring the Start step into view instead of an empty corner.
        const start = state.def.flow.nodes.find((n) => n.type === 'start') || state.def.flow.nodes[0];
        if (start) {
          lastScroll.left = Math.max(0, start.x - Math.max(12, (canvas.clientWidth - NODE_W) / 2));
          lastScroll.top = Math.max(0, start.y - 30);
        }
        lastScroll.set = true;
      }
      canvas.scrollLeft = lastScroll.left;
      canvas.scrollTop = lastScroll.top;
      canvas.addEventListener('scroll', () => { lastScroll.left = canvas.scrollLeft; lastScroll.top = canvas.scrollTop; });

      const node = nodeById(state.selNode);
      if (node) ctx.renderNodeInspector(inspector, node);
      else if (state.selEdge >= 0 && state.def.flow.edges[state.selEdge]) {
        const edge = state.def.flow.edges[state.selEdge];
        inspector.append(h('h3', null, 'Connection'),
          h('p', { class: 'muted' }, 'From “' + (nodeById(edge.from)?.label || edge.from) + '” to “' + (nodeById(edge.to)?.label || edge.to) + '”.'),
          h('button', { type: 'button', class: 'btn danger', onclick: () => removeEdge(state.selEdge) }, 'Delete connection'));
      } else {
        inspector.append(h('h3', null, 'Flow'),
          h('p', { class: 'muted' }, 'The flow runs from Start, following the lines. Select a step to edit it.'),
          h('ul', { class: 'b-tips' },
            h('li', null, h('strong', null, 'Decision'), ' sends the request down Yes or No.'),
            h('li', null, h('strong', null, 'Approval'), ' pauses until an approver decides.'),
            h('li', null, h('strong', null, 'Wait for ticket'), ' pauses until Freshservice reports a change (needs the webhook, see Settings in the admin menu).'),
            h('li', null, 'A branch with no line simply ends the request.')));
      }
    }
    const lastScroll = { left: 0, top: 0, set: false };

    function renderNodes() {
      nodeEls.clear();
      const bad = issueTargets('flow');
      for (const el of Array.from(canvasInner.querySelectorAll('.fl-node'))) el.remove();
      for (const node of state.def.flow.nodes) {
        const info = NODE_INFO[node.type] || { label: node.type, tone: 'slate' };
        const ports = portsOf(node.type);
        const el = h('div', {
          class: 'fl-node tone-' + info.tone + (node.id === state.selNode ? ' selected' : '') + (bad.has(node.id) ? ' invalid' : '') + (node.type === 'start' || node.type === 'end' ? ' terminal' : ''),
          dataset: { id: node.id }, tabindex: '0',
          onkeydown: (e) => { if (e.key === 'Enter' && e.target === el) { state.selNode = node.id; state.selEdge = -1; renderAll(); } },
        },
        h('div', { class: 'fl-node-head' }, h('span', { class: 'fl-kind' }, info.label), h('strong', null, node.label || info.label)),
        h('div', { class: 'fl-node-sum' }, nodeSummary(node)),
        ports.length ? h('div', { class: 'fl-ports' }, ports.map(([port, label]) =>
          h('div', { class: 'fl-port port-' + port, dataset: { port }, title: 'Drag to another step to connect' },
            label ? h('span', null, label) : null, h('i', null)))) : null);
        el.style.left = node.x + 'px';
        el.style.top = node.y + 'px';
        el.style.width = NODE_W + 'px';
        el.addEventListener('pointerdown', (e) => onNodePointerDown(e, node, el));
        canvasInner.appendChild(el);
        nodeEls.set(node.id, el);
      }
      resizeCanvas();
      drawEdges();
    }

    function resizeCanvas() {
      let w = 1400, hgt = 900;
      for (const n of state.def.flow.nodes) {
        w = Math.max(w, n.x + NODE_W + 400);
        hgt = Math.max(hgt, n.y + 500);
      }
      canvasInner.style.width = w + 'px';
      canvasInner.style.height = hgt + 'px';
      svg.setAttribute('width', w);
      svg.setAttribute('height', hgt);
    }

    function portPoint(node, port) {
      const el = nodeEls.get(node.id);
      const dot = el && el.querySelector('.fl-port[data-port="' + port + '"] i');
      if (!el) return { x: node.x + NODE_W / 2, y: node.y + 80 };
      if (!dot) return { x: node.x + NODE_W / 2, y: node.y + el.offsetHeight };
      const a = dot.getBoundingClientRect();
      const b = canvasInner.getBoundingClientRect();
      return { x: a.left - b.left + a.width / 2, y: a.top - b.top + a.height / 2 };
    }

    function curve(a, b) {
      const dy = Math.max(40, Math.abs(b.y - a.y) / 2);
      return 'M' + a.x + ',' + a.y + ' C' + a.x + ',' + (a.y + dy) + ' ' + b.x + ',' + (b.y - dy) + ' ' + b.x + ',' + b.y;
    }

    function svgEl(name, attrs) {
      const el = document.createElementNS(SVG_NS, name);
      for (const [k, v] of Object.entries(attrs)) el.setAttribute(k, v);
      return el;
    }

    function drawEdges(temp) {
      while (svg.firstChild) svg.removeChild(svg.firstChild);
      const defs = svgEl('defs', {});
      for (const [id, cls] of [['arrow', 'fl-arrow'], ['arrow-sel', 'fl-arrow sel']]) {
        const marker = svgEl('marker', { id, viewBox: '0 0 10 10', refX: '9', refY: '5', markerWidth: '7', markerHeight: '7', orient: 'auto-start-reverse' });
        marker.appendChild(svgEl('path', { d: 'M0,0 L10,5 L0,10 z', class: cls }));
        defs.appendChild(marker);
      }
      svg.appendChild(defs);
      state.def.flow.edges.forEach((edge, index) => {
        const from = nodeById(edge.from), to = nodeById(edge.to);
        if (!from || !to) return;
        const a = portPoint(from, edge.port);
        const b = { x: to.x + NODE_W / 2, y: to.y - 2 };
        const d = curve(a, b);
        const selected = index === state.selEdge;
        svg.appendChild(svgEl('path', { d, class: 'fl-edge port-' + edge.port + (selected ? ' selected' : ''), 'marker-end': 'url(#' + (selected ? 'arrow-sel' : 'arrow') + ')' }));
        const hit = svgEl('path', { d, class: 'fl-edge-hit' });
        hit.addEventListener('pointerdown', (e) => { e.stopPropagation(); state.selEdge = index; state.selNode = null; renderAll(); });
        svg.appendChild(hit);
      });
      if (temp) svg.appendChild(svgEl('path', { d: curve(temp.a, temp.b), class: 'fl-edge temp' }));
    }

    function onNodePointerDown(e, node, el) {
      if (e.button !== undefined && e.button !== 0) return;
      const portEl = e.target.closest('.fl-port');
      e.stopPropagation();
      if (portEl) { startConnect(e, node, portEl.dataset.port); return; }

      const startX = e.clientX, startY = e.clientY, originX = node.x, originY = node.y;
      const before = JSON.stringify(state.def); // kept for Undo only if the step is actually moved
      let moved = false;
      el.setPointerCapture(e.pointerId);
      const move = (ev) => {
        const dx = ev.clientX - startX, dy = ev.clientY - startY;
        if (!moved && Math.abs(dx) + Math.abs(dy) < 4) return;
        moved = true;
        node.x = Math.max(10, Math.round((originX + dx) / 10) * 10);
        node.y = Math.max(10, Math.round((originY + dy) / 10) * 10);
        el.style.left = node.x + 'px';
        el.style.top = node.y + 'px';
        drawEdges();
      };
      const up = () => {
        el.removeEventListener('pointermove', move);
        el.removeEventListener('pointerup', up);
        el.removeEventListener('pointercancel', up);
        if (moved) { undoStack.push(before); if (undoStack.length > 30) undoStack.shift(); markDirty(); renderTop(); resizeCanvas(); drawEdges(); }
        if (state.selNode !== node.id || state.selEdge >= 0) { state.selNode = node.id; state.selEdge = -1; renderAll(); }
      };
      el.addEventListener('pointermove', move);
      el.addEventListener('pointerup', up);
      el.addEventListener('pointercancel', up);
    }

    function startConnect(e, node, port) {
      e.preventDefault();
      const a = portPoint(node, port);
      const origin = canvasInner.getBoundingClientRect();
      let target = null;
      const move = (ev) => {
        const b = { x: ev.clientX - origin.left, y: ev.clientY - origin.top };
        const under = document.elementFromPoint(ev.clientX, ev.clientY);
        const overEl = under && under.closest ? under.closest('.fl-node') : null;
        const over = overEl ? nodeById(overEl.dataset.id) : null;
        const valid = over && over.id !== node.id && over.type !== 'start';
        for (const el of nodeEls.values()) el.classList.remove('drop-ok');
        target = valid ? over : null;
        if (target) nodeEls.get(target.id).classList.add('drop-ok');
        drawEdges({ a, b: target ? { x: target.x + NODE_W / 2, y: target.y - 2 } : b });
      };
      const up = () => {
        document.removeEventListener('pointermove', move);
        document.removeEventListener('pointerup', up);
        document.removeEventListener('pointercancel', up);
        if (target) {
          // One line per output: a new line replaces the old one.
          remember();
          state.def.flow.edges = state.def.flow.edges.filter((ed) => !(ed.from === node.id && ed.port === port));
          state.def.flow.edges.push({ from: node.id, port, to: target.id });
          markDirty();
        }
        renderAll();
      };
      document.addEventListener('pointermove', move);
      document.addEventListener('pointerup', up);
      document.addEventListener('pointercancel', up);
    }

    /** Dropdown fed from Freshservice (groups, agents) with a fallback for typing an ID or {{formula}}. */

    return { renderFlowTab, nodeById, removeEdge, removeNode, nodeEls, nodeSummary, drawEdges, duplicateNode };
  };
})();
