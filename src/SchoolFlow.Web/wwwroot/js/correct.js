// Page script for /Requests/Detail/{id}: "Correct answers" (queue #97). The person at the step fixes some of the
// requester's answers; the server checks them against the whole form and keeps everything else as it was.
(function () {
  'use strict';
  const { api, mountForm } = window.SF;
  const root = document.getElementById('correct-root');
  if (!root) return;
  const taskId = Number(root.dataset.taskId);
  const note = document.getElementById('correct-note');
  const fold = root.closest('details');
  let mounted = false;
  function mount() {
    if (mounted) return;
    mounted = true;
    mountForm(root, {
      definition: JSON.parse(document.getElementById('correct-definition').textContent),
      workflowId: Number(root.dataset.workflowId),
      initialValues: JSON.parse(document.getElementById('correct-values').textContent || '{}'),
      previousDisplay: JSON.parse(document.getElementById('correct-previous').textContent || '{}'),
      evaluate: (values) => api('POST', '/api/tasks/' + taskId + '/correct/evaluate', { values }),
      submit: (values) => api('POST', '/api/tasks/' + taskId + '/correct', { values, note: note ? note.value : '' }),
      onSuccess: () => { window.SF.toastAfterLoad('Answers corrected. The requester has been told.'); window.location.reload(); },
    });
  }
  // Built when first opened, so the page does not check the form for nothing.
  if (fold && !fold.open) fold.addEventListener('toggle', () => { if (fold.open) mount(); });
  else mount();
})();
