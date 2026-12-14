// Browser test area: 13aa. paper look: every label stays level with its box (queue #120, after #42 and #48)
// Run through tests/e2e/run.js (see its header); this file is one part of the whole run.
// The form has one field of every type (tests/e2e/fixtures/paper-every-field.json; a unit test makes sure a new
// field type is added there). After real answers that add lines under boxes (a picked person, a department's final
// approver), the test also puts two made-up lines under every box, so whatever a field shows later is covered too.
const fs = require('fs');
const path = require('path');
const { S, base, note, check, login } = require('../helpers');

module.exports = async (c) => {
  const { page } = c;
  note('13aa. paper look: every label stays level with its box');
  const definition = JSON.parse(fs.readFileSync(path.join(__dirname, '..', 'fixtures', 'paper-every-field.json'), 'utf8'));
  delete definition._about;
  await login(page, 'admin@example.org');
  await page.goto(base + '/Builder');
  await page.click('[data-open-dialog]');
  await page.fill('#new-name', 'Paper labels');
  await page.click('dialog button.primary');
  await page.waitForSelector('.bld-palette');
  const id = Number(page.url().split('/').pop());
  const saved = await page.evaluate(async ([id, definition]) => {
    const w = await window.SF.api('GET', '/api/builder/' + id);
    const body = { name: w.name, description: '', category: w.category, color: w.color, definition };
    await window.SF.api('PUT', '/api/builder/' + id, body);
    try {
      const r = await window.SF.api('POST', '/api/builder/' + id + '/publish', body);
      return r && r.ok === false ? (r.issues || []).map((i) => i.message).join(' / ') : 'ok';
    } catch (e) { return e.message; }
  }, [id, definition]);
  check(saved === 'ok', 'the form with every field type publishes (' + saved + ')');

  await login(page, 'teacher@example.org');
  await page.goto(base + '/Start/' + id);
  await page.waitForSelector('.sf-form.sf-paper');
  // Real lines under boxes: the signed-in person's details, a picked supervisor, a department's final approver.
  await page.waitForFunction(() => [...document.querySelectorAll('.sf-typeahead .sf-help')].some((p) => !p.hidden), null, { timeout: 5000 }).catch(() => {});
  const sup = page.locator('.sf-field:has(> .sf-label:has-text("Supervisor")) .sf-typeahead input');
  await sup.pressSequentially('Pat', { delay: 30 });
  await page.waitForSelector('.sf-suggest-item:has-text("Pat Principal")', { timeout: 5000 }).catch(() => {});
  if (await page.locator('.sf-suggest-item:has-text("Pat Principal")').count()) await page.click('.sf-suggest-item:has-text("Pat Principal")');
  const dept = page.locator('.sf-field:has(> .sf-label:has-text("Department")) select');
  if (await dept.locator('option:has-text("Science")').count()) await dept.selectOption({ label: 'Science' });
  await page.locator('.sf-field:has(> .sf-label:text-is("Text")) input').click(); // close any open suggestion list
  await page.waitForTimeout(400);

  const measure = () => page.evaluate(() => {
    const boxSel = 'input:not([type=checkbox]):not([type=radio]):not([type=hidden]):not([type=file]), select, output, .sf-calc, .sf-later';
    const out = [];
    for (const f of document.querySelectorAll('.sf-paper .sf-field')) {
      if (getComputedStyle(f).display !== 'grid' || !f.offsetParent) continue; // stacked fields put the label above
      const label = f.querySelector(':scope > .sf-label');
      const box = [...f.querySelectorAll(boxSel)].find((e) => e.offsetParent && !e.closest('.sf-suggest'));
      const name = label ? label.textContent.replace(/\s+/g, ' ').trim() : '(no label)';
      if (!label || !box) { out.push({ name, skipped: true }); continue; }
      const l = label.getBoundingClientRect(), b = box.getBoundingClientRect();
      out.push({ name, diff: Math.round(((l.top + l.bottom) / 2 - (b.top + b.bottom) / 2) * 10) / 10 });
    }
    return out;
  });
  const report = (rows, when) => {
    const bad = rows.filter((r) => !r.skipped && Math.abs(r.diff) > 6);
    const done = rows.filter((r) => !r.skipped);
    check(done.length >= 18 && bad.length === 0, `every label is level with its box ${when} (${done.length} fields checked`
      + (bad.length ? '; off: ' + bad.map((r) => r.name + ' ' + r.diff + 'px').join(', ') : '') + ')');
    const skipped = rows.filter((r) => r.skipped).map((r) => r.name);
    if (skipped.length) note('       no text box to line up with: ' + skipped.join(', '));
  };
  report(await measure(), 'with real answers');
  check(await page.locator('.sf-field:has(> .sf-label:has-text("Employee Name")) .sf-typeahead .sf-help:not([hidden])').count() === 1,
    'the employee name shows the email/title line under the box');
  await page.screenshot({ path: S + '/shots/120-paper-labels.png', fullPage: true });

  // Anything a field shows under its box later on: two extra lines inside each field's answer area.
  const added = await page.evaluate(() => {
    let n = 0;
    for (const f of document.querySelectorAll('.sf-paper .sf-field')) {
      if (getComputedStyle(f).display !== 'grid') continue;
      const body = [...f.children].find((e) => !e.matches('.sf-label, .sf-help, .sf-error'));
      if (!body || body.matches('input, select, output')) continue;
      const extra = document.createElement('p');
      extra.className = 'sf-help e2e-extra';
      extra.textContent = 'made-up line one\nmade-up line two';
      body.appendChild(extra);
      n++;
    }
    return n;
  });
  note('       made-up lines added under ' + added + ' boxes');
  report(await measure(), 'with two more lines under every box');
  await page.screenshot({ path: S + '/shots/120-paper-labels-extra.png', fullPage: true });
};
