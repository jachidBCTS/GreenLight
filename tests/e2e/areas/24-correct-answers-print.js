// Browser test area: 19. Dec 7 batch: correcting answers at a step (#97) and the printouts of a finished request (#96)
// Run through tests/e2e/run.js (see its header); this file is one part of the whole run.
const fs = require('fs');
const { S, base, note, check, login } = require('../helpers');

module.exports = async (c) => {
  const { page, field } = c;
  note('19. Dec 7 batch: correcting answers at a step (#97), printouts of a finished request (#96)');
  await login(page, 'admin@example.org');
  await page.goto(base + '/Builder');
  fs.writeFileSync(S + '/supplies.schoolflow.json', JSON.stringify({
    schoolflow: 1, name: 'Supplies order', description: 'Order supplies, with a memo', category: 'Purchasing', color: 'teal',
    definition: {
      trigger: { type: 'form' },
      form: { fields: [
        { key: 'item', label: 'Item', type: 'text', required: true },
        { key: 'needed_by', label: 'Needed by', type: 'date', required: true },
        { key: 'room', label: 'Room', type: 'text' },
        { key: 'files', label: 'Quotes and photos', type: 'attachments' },
      ] },
      flow: {
        nodes: [
          { id: 'start', type: 'start', label: 'Form submitted', x: 150, y: 40 },
          { id: 'ok', type: 'approval', label: 'Office approval', x: 150, y: 170, config: { approvers: 'principal@example.org', editFields: 'item,needed_by' } },
          { id: 'memo', type: 'memo', label: 'Order memo', x: 150, y: 320,
            memo: { heading: 'Supplies Order', to: 'Business Office', from: '{{submitter.name}}', re: 'Order of {{item}}', approvedBy: 'ok',
              paragraphs: [{ text: 'Please order {{item}} for room {{room}} by {{TEXT(needed_by, "MMMM d, yyyy")}}.' }] } },
          { id: 'end', type: 'end', label: 'Done', x: 150, y: 470 },
        ],
        edges: [{ from: 'start', to: 'ok' }, { from: 'ok', port: 'approved', to: 'memo' }, { from: 'memo', to: 'end' }],
      },
    },
  }));
  await page.setInputFiles('#import-file', S + '/supplies.schoolflow.json');
  await page.waitForURL(/Builder\/Edit\/\d+/);
  const formId = Number(page.url().split('/').pop());
  await page.waitForSelector('.bld-title');
  const published = await page.evaluate(async (id) => {
    const w = await window.SF.api('GET', '/api/builder/' + id);
    try { return (await window.SF.api('POST', '/api/builder/' + id + '/publish', { name: w.name, description: w.description, category: w.category, color: w.color, definition: w.definition })).ok; } catch (e) { return e.message; }
  }, formId);
  check(published === true, 'a form whose approval step may correct answers publishes (' + published + ')');
  await page.reload();
  await page.waitForSelector('.bld-tabs');
  await page.click('.bld-tabs button:has-text("Flow")');
  await page.click('.fl-node:has-text("Office approval")');
  await page.waitForSelector('summary:has-text("Can correct answers")');
  check((await page.locator('summary:has-text("Can correct answers")').textContent()).includes('2 chosen')
    && await page.locator('.b-correct-fold label:has-text("Room")').count() === 1
    && await page.locator('.b-correct-fold label:has-text("Quotes and photos")').count() === 0,
  'the builder shows the step\'s “Can correct answers” with the chosen answers (files cannot be picked)');
  await page.screenshot({ path: S + '/shots/93-builder-correct-answers.png', fullPage: true });

  // The requester sends it, with a real PDF and a picture.
  await login(page, 'teacher@example.org');
  await page.goto(base + '/Start/' + formId);
  await page.waitForSelector('.sf-form');
  const quote = await page.pdf();
  await field('Item').locator('input').fill('Whiteboard markrs');
  await field('Needed by').locator('input').fill('2027-01-15');
  await field('Room').locator('input').fill('214');
  await page.setInputFiles('.sf-file-input', { name: 'quote.pdf', mimeType: 'application/pdf', buffer: quote });
  await page.waitForSelector('.sf-files li');
  await page.setInputFiles('.sf-file-input', { name: 'shelf.png', mimeType: 'image/png',
    buffer: Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAIAAAABCAIAAAB7QOjdAAAADUlEQVR4nGP4z8AARAAI/gH/xp559wAAAABJRU5ErkJggg==', 'base64') });
  await page.waitForFunction(() => document.querySelectorAll('.sf-files li').length === 2);
  await page.click('main button[type=submit]');
  await page.waitForURL(/Requests\/Detail\/[0-9a-f]{32}/);
  const runUrl = page.url();
  check(await page.locator('summary:has-text("Correct answers")').count() === 0, 'the requester is not offered “Correct answers”');

  // The approver fixes the typo instead of sending it back.
  await login(page, 'principal@example.org');
  await page.goto(runUrl);
  await page.click('summary:has-text("Correct answers")');
  await page.waitForSelector('#correct-root .sf-field');
  check(await page.locator('#correct-root .sf-field').count() === 2 && await page.locator('#correct-root .sf-label:has-text("Room")').count() === 0,
    'the approver can correct only the answers the step allows');
  await page.locator('#correct-root .sf-field:has(.sf-label:has-text("Item")) input').fill('Whiteboard markers');
  await page.waitForSelector('#correct-root .sf-was:not([hidden])');
  await page.fill('#correct-note', 'Fixed the spelling');
  await page.screenshot({ path: S + '/shots/94-correct-answers.png', fullPage: true });
  await Promise.all([page.waitForNavigation(), page.click('#correct-root button[type=submit]')]);
  await page.waitForSelector('.timeline', { state: 'attached' });
  const timeline = await page.locator('.timeline').textContent();
  check(timeline.includes('Answers corrected by') && timeline.includes('adjusted: Item') && timeline.includes('Fixed the spelling'),
    'the correction is on the timeline with who made it and why');
  check((await page.locator('main').textContent()).includes('Whiteboard markers') && await page.locator('.edit-badge').count() >= 1,
    'the request shows the corrected answer, marked as edited');
  check(await page.locator('section.approve-box button[value=approve]').count() === 1, 'the request is still waiting for the approver');
  // Sent outside the page, so the refusal is not a console error.
  const token = await page.locator('meta[name=csrf-token]').getAttribute('content');
  const taskId = await page.locator('#correct-root').getAttribute('data-task-id');
  const sneaky = (await page.request.post(base + '/api/tasks/' + taskId + '/correct', { headers: { RequestVerificationToken: token }, data: { values: { room: '999' } } })).status();
  check(sneaky === 409, 'an answer the step may not correct is not changed, even when sent directly (' + sneaky + ')');
  await Promise.all([page.waitForNavigation(), page.click('section.approve-box button[value=approve]')]);

  // Finished: three printouts.
  await login(page, 'teacher@example.org');
  await page.goto(runUrl);
  await page.click('.print-choices > summary');
  const choices = await page.locator('.print-menu a').allTextContents();
  check(choices.length === 3 && choices[0].includes('Just the request') && choices[1].includes('memo + the request') && choices[2].includes('all attachments'),
    'a finished request offers three printouts in order (' + choices.join(' / ') + ')');
  await page.screenshot({ path: S + '/shots/95-print-choices.png' });
  await page.setViewportSize({ width: 390, height: 844 });
  await page.screenshot({ path: S + '/shots/95b-print-choices-phone.png' });
  await page.setViewportSize({ width: 1360, height: 900 });
  await page.goto(runUrl.replace('/Detail/', '/Print/'));
  const plain = await page.locator('.print-page').textContent();
  check(!plain.includes('History') && !plain.includes('Approvals') && plain.includes('Whiteboard markers') && !plain.includes('Supplies Order'),
    'the printout has the request without approvals, history or memo');
  await page.goto(runUrl.replace('/Detail/', '/Print/') + '?with=memo');
  const withMemo = await page.locator('.print-page').textContent();
  check(withMemo.indexOf('Supplies Order') >= 0 && withMemo.indexOf('Supplies Order') < withMemo.indexOf('Submitted by') && withMemo.includes('Order of Whiteboard markers'),
    'the memo + request printout starts with the memo');
  await page.screenshot({ path: S + '/shots/96-print-memo-request.png', fullPage: true });
  const bundle = await page.request.get(runUrl.replace('/Detail/', '/Print/') + '?handler=Pdf');
  const bytes = await bundle.body();
  const pages = (bytes.toString('latin1').match(/\/Type\s*\/Page[^s]/g) || []).length;
  check(bundle.headers()['content-type'] === 'application/pdf' && bytes.slice(0, 4).toString() === '%PDF' && pages >= 4,
    'the memo, request and attachments download as one PDF (' + bundle.headers()['content-type'] + ', ' + pages + ' pages)');
  fs.writeFileSync(S + '/shots/97-request-bundle.pdf', bytes);
};
