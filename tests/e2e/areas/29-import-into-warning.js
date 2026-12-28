// Browser test area: 13ab. Dec 17 batch: a red warning that does not block (queue #130) and importing a file into an
// existing workflow (queue #129).
// Run through tests/e2e/run.js (see its header); this file is one part of the whole run.
const fs = require('fs');
const { S, base, note, check, login } = require('../helpers');

const field = (key, label, type, extra) => Object.assign({ key, label, type }, extra || {});
const definition = (fields, chainId) => ({
  trigger: { type: 'form' },
  form: { fields },
  flow: {
    nodes: [
      { id: 'start', type: 'start', label: 'Form submitted', x: 150, y: 40 },
      { id: 'end', type: 'end', label: 'Done', x: 150, y: 320 },
    ],
    edges: [{ from: 'start', port: 'next', to: 'end' }],
  },
});

module.exports = async (c) => {
  const { page } = c;
  note('13ab. Dec 17 batch: red warning that does not block (#130), import a file into a workflow (#129)');
  await login(page, 'admin@example.org');
  await page.goto(base + '/Builder');
  await page.click('[data-open-dialog]');
  await page.fill('#new-name', 'Shared costs');
  await page.click('dialog button.primary');
  await page.waitForSelector('.bld-palette');
  const id = Number(page.url().split('/').pop());
  const v1 = definition([
    field('event_name', 'Event', 'text', { required: true }),
    field('same_costs', 'Same costs for everyone?', 'radio', { options: ['Yes', 'No'], required: true }),
    field('own_request', '', 'instructions', { format: 'warning', help: 'Staff with different costs need their own request.', visibleWhen: 'same_costs == "No"' }),
    field('old_note', 'Old note', 'text'),
  ]);
  const saved = await page.evaluate(async ([id, definition]) => {
    const w = await window.SF.api('GET', '/api/builder/' + id);
    const body = { name: w.name, description: '', category: w.category, color: w.color, definition };
    try {
      const r = await window.SF.api('POST', '/api/builder/' + id + '/publish', body);
      return r && r.ok === false ? (r.issues || []).map((i) => i.message).join(' / ') : 'ok';
    } catch (e) { return e.message; }
  }, [id, v1]);
  check(saved === 'ok', 'a form with a red warning block publishes (' + saved + ')');

  // #130: the warning shows in red only for "No", and the form can still be sent.
  await login(page, 'teacher@example.org');
  await page.goto(base + '/Start/' + id);
  await page.waitForSelector('.sf-form');
  check(!(await page.locator('.sf-warning-block').isVisible().catch(() => false)), 'the warning is hidden until "No" is picked');
  await page.locator('.sf-field:has-text("Event") input[type=text]').first().fill('Science fair');
  await page.click('label.sf-option:has-text("No")');
  await page.waitForSelector('.sf-warning-block:visible', { timeout: 5000 }).catch(() => {});
  const look = await page.evaluate(() => {
    const el = document.querySelector('.sf-warning-block');
    return el && el.offsetParent ? { text: el.textContent, color: getComputedStyle(el).color } : null;
  });
  check(!!look && look.text.includes('need their own request') && look.color === 'rgb(192, 40, 58)', 'picking "No" shows the warning in red (' + JSON.stringify(look) + ')');
  await page.screenshot({ path: S + '/shots/130-warning-block.png', fullPage: true });
  await page.click('button[type=submit]:has-text("Submit")');
  await page.waitForURL(/Requests\/Detail\/[0-9a-f]{32}/, { timeout: 10000 }).catch(() => {});
  const runId = /Requests\/Detail\/([0-9a-f]{32})/.exec(page.url());
  check(!!runId, 'the form is sent with the warning showing (it does not block)');
  if (runId) {
    await page.goto(base + '/Requests/Print/' + runId[1]);
    const printed = await page.locator('body').textContent();
    check(printed.includes('Science fair') && !printed.includes('need their own request'), 'the printout leaves the warning out');
  }

  // #129: import a file into the existing workflow. A teacher's saved draft stays.
  await page.goto(base + '/Start/' + id);
  await page.waitForSelector('.sf-form');
  const draft = await page.evaluate(async (wid) => {
    try { await window.SF.api('POST', '/api/forms/drafts', { workflowId: wid, values: { event_name: 'Robotics', old_note: 'x' } }); return 'ok'; } catch (e) { return e.message; }
  }, id);
  note('       saved draft for the teacher: ' + draft);

  const v2 = { schoolflow: 1, name: 'Shared costs (new name in the file)', description: 'From the file', definition: definition([
    field('event_name', 'Event name', 'text', { required: true }),
    field('same_costs', 'Same costs for everyone?', 'radio', { options: ['Yes', 'No'], required: true }),
    field('new_question', 'New question', 'text'),
  ]) };
  const file = S + '/import-into.json';
  fs.writeFileSync(file, JSON.stringify(v2));

  // The import button is for administrators only: a teacher's call is refused.
  const refused = await page.evaluate(async (wid) => {
    try { await window.SF.api('POST', '/api/builder/' + wid + '/import', { file: '{}', confirm: true }); return 'accepted'; } catch (e) { return 'refused'; }
  }, id);
  check(refused === 'refused', 'a teacher cannot import into a workflow');

  await login(page, 'admin@example.org');
  await page.goto(base + '/Builder/Edit/' + id);
  await page.waitForSelector('.bld-palette');
  await page.click('.bld-tabs button:has-text("Settings"), [role=tab]:has-text("Settings")').catch(() => {});
  await page.waitForSelector('label[for=import-into-file]', { timeout: 5000 });
  await page.setInputFiles('#import-into-file', file);
  await page.waitForSelector('.import-into-result .flash.warn', { timeout: 5000 }).catch(() => {});
  const preview = (await page.locator('.import-into-result').textContent()) || '';
  // Queue #132: the hidden file input used to push the whole page down, cutting the builder off after a file was chosen.
  const layout = await page.evaluate(() => ({ doc: document.scrollingElement.scrollHeight - innerHeight, box: document.querySelector('.import-into-result').getBoundingClientRect().bottom - innerHeight }));
  check(layout.doc <= 1 && layout.box <= 1, 'the page does not shift and the whole confirm box is on screen (' + JSON.stringify(layout) + ')');
  check(preview.includes('Old note') && preview.includes('old_note') && preview.includes('own_request') === false,
    'before replacing, it lists the fields that disappear (' + preview.slice(0, 160).replace(/\s+/g, ' ') + '…)');
  check(/saved draft/.test(preview) || draft !== 'ok', 'it says the saved draft loses those answers');
  await page.locator('.import-into-result').scrollIntoViewIfNeeded();
  await page.screenshot({ path: S + '/shots/129-import-into-check.png', fullPage: true });
  const before = await page.evaluate((wid) => window.SF.api('GET', '/api/builder/' + wid), id);
  await page.click('.import-into-result button:has-text("Replace the draft")');
  await page.waitForLoadState('load');
  await page.waitForSelector('.bld-palette');
  const after = await page.evaluate((wid) => window.SF.api('GET', '/api/builder/' + wid), id);
  const keys = (after.definition && after.definition.form ? after.definition.form.fields : []).map((f) => f.key);
  check(after.id === id && after.name === before.name && keys.includes('new_question') && !keys.includes('old_note'),
    'the draft is replaced in the same workflow; its name stays (' + after.name + '; ' + keys.join(', ') + ')');
  check(after.hasUnpublishedChanges === true || after.isPublished === true, 'the live version is unchanged until Publish');
  await login(page, 'teacher@example.org');
  await page.goto(base + '/Start/' + id);
  await page.waitForSelector('.sf-form');
  check(await page.locator('.sf-label:has-text("New question")').count() === 0, 'staff still see the live form until it is published');
};
