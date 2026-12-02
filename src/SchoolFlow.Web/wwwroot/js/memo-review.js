// Page script for /Requests/Detail/{id} when the person's task is checking a memo's wording (queue #59).
// Each paragraph is a box they can change; parts in {{ }} are filled in from the request (student details).
(function () {
  'use strict';
  const { api, h, toastAfterLoad, tip } = window.SF;
  const root = document.getElementById('memo-review');
  if (!root) return;
  const taskId = Number(root.dataset.taskId);
  const paragraphs = JSON.parse(document.getElementById('memo-paragraphs').textContent || '[]');
  const list = h('div', { class: 'memo-review' });
  const error = h('p', { class: 'flash bad', hidden: true, role: 'alert' });

  function box(text) {
    const area = h('textarea', { rows: 4, maxlength: 4000, 'aria-label': 'Paragraph' });
    area.value = text;
    const item = h('div', { class: 'memo-review-item' }, area,
      h('div', { class: 'row' },
        h('button', { type: 'button', class: 'btn small ghost-danger', onclick: () => { item.remove(); } }, 'Remove paragraph')));
    return item;
  }

  paragraphs.forEach((p) => list.append(box(p)));
  const add = h('button', { type: 'button', class: 'btn small', onclick: () => { list.append(box('')); list.lastChild.querySelector('textarea').focus(); } }, '+ Add a paragraph');
  const help = h('p', { class: 'muted small' }, 'Change the wording as needed. ');
  const note = 'Parts in {{ }} are filled in from the request when the memo is shown (for example the student initials). You can move or remove them, but not add new ones.';
  if (tip) help.append(tip(note)); else help.append(note);
  const done = h('button', { type: 'button', class: 'btn primary' }, 'Make the memo final');
  done.addEventListener('click', async () => {
    error.hidden = true;
    done.disabled = true;
    const texts = [...list.querySelectorAll('textarea')].map((t) => t.value);
    try {
      await api('POST', '/api/tasks/' + taskId + '/complete', { values: { _memo: texts } });
      toastAfterLoad('Memo made final. The request has moved on.');
      window.location.reload();
    } catch (e) {
      error.textContent = e.message;
      error.hidden = false;
      done.disabled = false;
    }
  });
  root.append(help, list, h('div', { class: 'row' }, add), error, h('div', { class: 'actions' }, done));
})();
