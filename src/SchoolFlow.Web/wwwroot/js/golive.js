// Page script for /Admin/GoLive (queue #161): "All of these" per person, and how many requests are ticked.
(function () {
  'use strict';
  const pick = document.getElementById('golive-pick');
  if (!pick) return;
  const people = Array.from(pick.querySelectorAll('.golive-person'));

  function show() {
    const chosen = document.querySelector('[data-golive-what]:checked');
    pick.hidden = !chosen || chosen.value !== 'some';
    let total = 0;
    for (const person of people) {
      const boxes = Array.from(person.querySelectorAll('input[name="runs"], input[name="drafts"]'));
      const ticked = boxes.filter((b) => b.checked).length;
      const all = person.querySelector('[data-golive-all]');
      all.checked = ticked === boxes.length;
      all.indeterminate = ticked > 0 && ticked < boxes.length;
      const pill = person.querySelector('[data-golive-ticked]');
      pill.hidden = ticked === 0;
      pill.textContent = ticked + ' to delete';
      total += person.querySelectorAll('input[name="runs"]:checked').length;
    }
    pick.querySelector('[data-golive-count]').textContent = total === 0 ? 'No requests ticked' : total + (total === 1 ? ' request' : ' requests') + ' ticked to delete';
  }

  pick.querySelectorAll('[data-needs-js]').forEach((el) => { el.hidden = false; });
  document.addEventListener('change', (e) => {
    if (e.target.matches('[data-golive-all]'))
      e.target.closest('.golive-person').querySelectorAll('input[name="runs"], input[name="drafts"]').forEach((b) => { b.checked = e.target.checked; });
    show();
  });
  show();
})();
