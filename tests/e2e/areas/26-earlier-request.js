// Browser test area: 21. Dec 8 batch: "Earlier request" fields (#107)
// Run through tests/e2e/run.js (see its header); this file is one part of the whole run.
const { requestNumber, S, base, note, check, login } = require('../helpers');

module.exports = async (c) => {
  const { page } = c;
  note('21. Dec 8 batch: "Earlier request" fields (#107)');

  // Import a form and publish it (as the admin, who is on the Builder page).
  const importForm = async (def) => {
    await page.goto(base + '/Builder');
    await page.setInputFiles('#import-file', { name: 'form.json', mimeType: 'application/json', buffer: Buffer.from(JSON.stringify(def)) });
    await page.waitForURL(/Builder\/Edit\/\d+/);
    await page.waitForSelector('.bld-title');
    return Number(page.url().split('/').pop());
  };
  const publish = (wid) => page.evaluate(async (id) => {
    const w = await window.SF.api('GET', '/api/builder/' + id);
    const r = await window.SF.api('POST', '/api/builder/' + id + '/publish', { name: w.name, description: w.description, category: w.category, color: w.color, definition: w.definition });
    return r.ok ? 'true' : JSON.stringify(r.issues);
  }, wid);
  const simpleFlow = { nodes: [{ id: 's', type: 'start', label: 'Form submitted', x: 290, y: 40 }, { id: 'e', type: 'end', label: 'Done', x: 290, y: 190 }],
    edges: [{ from: 's', port: 'next', to: 'e' }] };

  // A first form, and a request on it that the teacher sends (it completes at once).
  await login(page, 'admin@example.org');
  const source = 'Equipment Loan';
  const sourceId = await importForm({ schoolflow: 1, name: source, description: 'Borrow equipment.', category: 'Testing', color: 'indigo',
    definition: { trigger: { type: 'form' }, form: { fields: [{ key: 'title', label: 'What to borrow', type: 'text', required: true }] }, flow: simpleFlow } });
  check(await publish(sourceId) === 'true', 'a first form to link to is published');
  await login(page, 'teacher@example.org');
  await page.goto(base + '/');
  const sent = await page.evaluate(async (wid) => (await window.SF.api('POST', '/api/forms/submit', { workflowId: wid, values: { title: 'Projector cart', _title: 'Science fair' } })).runId, sourceId);
  check(Number(sent) > 0, 'the teacher sends a request on it (#' + sent + ')');

  // An admin imports a follow-up form that picks the person's earlier request of that form, by NAME.
  await login(page, 'admin@example.org');
  const file = {
    schoolflow: 1, name: 'Loan Follow-up', description: 'Follow up on an earlier loan.', category: 'Testing', color: 'indigo',
    definition: {
      trigger: { type: 'form' },
      form: { fields: [
        { key: 'loan', label: 'Your loan request', type: 'request', required: true, link: { workflows: [source], status: 'any' } },
        { key: 'title', label: 'What was bought', type: 'text', required: true },
        { key: 'about', label: 'About', type: 'calculated', formula: '"Follows up #" & loan._id & ": " & loan.title' },
      ] },
      flow: simpleFlow,
    },
  };
  const id = await importForm(file);
  await page.click('.fld-card:has-text("Your loan request")');
  await page.waitForSelector('.bld-inspector .b-help:has-text("Picking a request fills in")');
  const fills = await page.locator('.bld-inspector .b-help:has-text("Picking a request fills in")').first().textContent();
  check(fills.includes('title'), 'the builder says which answers picking a request fills in (' + fills.trim() + ')');
  await page.screenshot({ path: S + '/shots/99-earlier-request-builder.png', fullPage: true });
  const published = await publish(id);
  check(published === 'true', 'the imported form names its workflow by name and publishes (' + published.slice(0, 160) + ')');

  // The teacher picks their own earlier request; the matching answer fills in and the formula reads it.
  await login(page, 'teacher@example.org');
  await page.goto(base + '/Start/' + id);
  await page.waitForFunction(() => { const s = document.querySelector('.sf-listed select'); return s && !s.disabled && s.options.length > 1; });
  const options = await page.locator('.sf-listed select option').allTextContents();
  check(options.slice(1).every((o) => /^#\d+ · /.test(o)), 'the list shows number, title and date (' + options.slice(1, 3).join(' | ') + ')');
  const picked = String(sent);
  await page.selectOption('.sf-listed select', picked);
  await page.waitForFunction(() => [...document.querySelectorAll('.sf-field input[type=text]')].some((i) => i.value === 'Projector cart'));
  await page.waitForFunction((n) => [...document.querySelectorAll('.sf-field.is-calc output')].some((o) => o.textContent.includes('#' + n)), picked);
  check(true, 'picking fills in the answer with the same field name, and the formula reads the earlier request');
  await page.screenshot({ path: S + '/shots/100-earlier-request-form.png', fullPage: true });

  // The browser cannot pick a request that is not the person's own.
  const forged = await page.evaluate(async (wid) => {
    try { await window.SF.api('POST', '/api/forms/link-fill', { workflowId: wid, field: 'loan', id: 999999 }); return 'ok'; } catch (e) { return 'refused'; }
  }, id);
  check(forged === 'refused', 'the fill-in refuses a request that is not one you can pick');

  await page.click('button[type=submit]:has-text("Submit")');
  await page.waitForURL(/Requests\/Detail\/[0-9a-f]{32}/);
  const newId = await requestNumber(page);
  const link = page.locator('dl.answers a[href^="/Requests/Detail/"]:has-text("#' + picked + '")');
  check(await link.count() === 1, 'the new request links to the earlier one');
  await page.screenshot({ path: S + '/shots/101-earlier-request-linked.png', fullPage: true });
  await link.click();
  await page.waitForLoadState();
  check((await page.locator('details:has-text("Linked requests")').textContent()).includes('#' + newId), 'the earlier request lists it under “Linked requests”');
};
