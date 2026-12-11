// Browser test area: 15. Nov 29 batch: system check, test requests, approve several, lookup limit, view as, go live
// Run through tests/e2e/run.js (see its header); this file is one part of the whole run.
const { S, base, note, check, login } = require('../helpers');

module.exports = async (c) => {
  const { page } = c;
  note('15. Nov 29 batch: system check, test requests, approve several, lookup limit, view as, go live');
  await page.setViewportSize({ width: 1360, height: 900 });
  await login(page, 'admin@example.org');
  const post = (url, body) => page.evaluate(async ([u, b]) => {
    const r = await fetch(u, { method: 'POST', headers: { 'Content-Type': 'application/json', 'Accept': 'application/json',
      'RequestVerificationToken': document.querySelector('meta[name=csrf-token]').content }, body: JSON.stringify(b) });
    let data = null; try { data = await r.json(); } catch (e) { /* not JSON */ }
    return [r.status, data];
  }, [url, body]);

  const headers = (await page.request.get(base + '/Admin/SystemCheck')).headers();
  check(headers['content-security-policy']?.includes("script-src 'self'") && headers['x-frame-options'] === 'DENY', 'pages carry the security headers');

  // #23/#24 System check
  await page.goto(base + '/Admin/SystemCheck');
  check(await page.locator('.check-row').count() >= 15, 'system check lists connections and background jobs (' + await page.locator('.check-row').count() + ')');
  await page.click('main button:has-text("Run the checks")');
  await page.waitForSelector('.check-row');
  const dbRow = page.locator('.check-row:has(strong:text-is("Database"))').first();
  check(await dbRow.locator('.light.ok').count() === 1, 'system check: database is green');
  check((await page.locator('body').textContent()).includes('Simulation mode'), 'system check: simulated Freshservice is grey, not red');
  // #112 Recent errors (a development site shows the developer error page, so none are recorded here)
  check((await page.locator('#errors summary').textContent()).includes('None in 30 days'), 'system check: Recent errors fold-out shows none');
  await page.screenshot({ path: S + '/shots/80-system-check.png', fullPage: true });

  // #28 Test requests
  await page.goto(base + '/Builder/Edit/1');
  await page.waitForSelector('.bld-actions');
  check(await page.locator('.bld-actions button:text-is("Test")').count() === 1, 'the builder has a Test button');
  await page.goto(base + '/Start/1?test=1');
  await page.waitForSelector('.sf-form');
  check(await page.locator('.test-bar').isVisible(), 'testing the draft shows the test bar');
  check(await page.locator('button:has-text("Save for later")').count() === 0, 'a test has no Save for later');
  await page.screenshot({ path: S + '/shots/81-test-form.png', fullPage: true });
  const testValues = (title) => ({
    title, department: { id: 104, name: 'Mathematics' }, needed_by: new Date(Date.now() + 30 * 864e5).toISOString().slice(0, 10), kind: 'Hardware',
    items: [{ item: 'Projector', category: 'Hardware', qty: 1, unit_price: 900 }], approver_email: 'principal@example.org', justification: 'Testing',
  });
  const test1 = await post('/api/forms/submit', { workflowId: 1, test: true, values: testValues('Test one') });
  const test2 = await post('/api/forms/submit', { workflowId: 1, test: true, values: testValues('Test two') });
  check(test1[0] === 200 && test1[1].ok && test2[1].ok, 'two test requests start (' + test1[0] + ')');
  await page.goto(base + '/Requests/Detail/' + test1[1].runId);
  const detail = await page.locator('body').textContent();
  check(detail.includes('Test request') && detail.includes('would ask principal@example.org'), 'the test request says who would really have been asked');
  await page.screenshot({ path: S + '/shots/82-test-request.png', fullPage: true });
  await page.goto(base + '/Requests?scope=managed');
  check(await page.locator(`main a[href="/Requests/Detail/${test1[1].runId}"]`).count() === 0, 'test requests are not in the all-requests list');

  // #30 Approve several at once (the two test approvals came to the tester)
  await page.goto(base + '/Approvals');
  check(await page.locator('details.bulk-bar').count() === 1, 'approvals offers "approve several at once"');
  for (const t of [test1, test2]) await page.locator(`section.approve-box:has-text("#${t[1].runId} ")`).locator('input.bulk-pick').check();
  await page.click('details.bulk-bar > summary');
  await page.screenshot({ path: S + '/shots/83-approve-several.png', fullPage: true });
  await page.click('details.bulk-bar button[type=submit]');
  await page.waitForSelector('.flash');
  check((await page.locator('.flash').first().textContent()).includes('Approved 2 requests'), 'both ticked requests are approved (' + (await page.locator('.flash').first().textContent()).trim() + ')');

  // #27 Lookup limit
  // Through the browser's cookies but not a page, so the refusals are not logged as page errors.
  const statuses = [];
  for (let i = 0; i < 70; i++) statuses.push((await page.request.get(base + '/api/people?q=ab' + i)).status());
  check(statuses.filter((s) => s === 429).length > 0 && statuses.slice(0, 50).every((s) => s === 200), 'lookups are limited per person after a burst (' + statuses.filter((s) => s === 429).length + ' refused)');

  // #29 View as
  await page.goto(base + '/Admin/ViewAs');
  await page.fill('#va-email', 'principal@example.org');
  await page.click('main form.dept-form button');
  await page.waitForSelector('.viewas-bar');
  check((await page.locator('.viewas-bar').textContent()).includes('principal@example.org'), 'view as shows whose view it is');
  check(await page.locator('nav a[href="/Admin/Settings"]').count() === 0, 'viewing as a staff member hides the Admin menu');
  await page.screenshot({ path: S + '/shots/84-view-as.png', fullPage: true });
  const blocked = await post('/api/forms/drafts', { workflowId: 1, values: {} });
  check(blocked[0] === 403 && /Read only/.test(blocked[1].error), 'view as is read only (' + blocked[0] + ')');
  // A form still works while viewing as someone: its live checking is a read (queue #38).
  const evalStatus = page.waitForResponse((r) => r.url().endsWith('/api/forms/evaluate'));
  await page.goto(base + '/Start/2');
  check((await evalStatus).status() === 200, 'view as: the form\'s live checking is allowed');
  await page.waitForSelector('.sf-form');
  check(await page.locator('.sf-banner:not([hidden])').count() === 0, 'view as: no "read only" error on a form');
  await page.click('.viewas-bar button');
  await page.waitForURL(/Admin\/ViewAs/);
  check(await page.locator('.viewas-bar').count() === 0, 'stop viewing returns to the admin');
  await page.goto(base + '/Admin/Audit');
  check((await page.locator('main').textContent()).includes('View As started'), 'view as is in the audit log (in plain words)');

  // #33 Last 30 days by default, "Needs action" on My Requests, recent decisions on Approvals
  await page.goto(base + '/Requests');
  check(await page.locator('select[name=period]').inputValue() === '30', 'my requests open on the last 30 days');
  check(await page.locator('input[name=action]').count() === 1, 'my requests has a "Needs action" filter');
  await page.locator('input[name=action]').check();
  await page.waitForURL(/action=true/);
  const actionPills = await page.locator('.table tbody .pill').allTextContents();
  check(actionPills.every((t) => /changes|task/i.test(t)), 'needs action shows only requests waiting on me (' + actionPills.join(', ') + ')');
  await page.screenshot({ path: S + '/shots/86-needs-action.png', fullPage: true });
  await page.goto(base + '/Requests?scope=managed&period=all');
  const allCount = await page.locator('.table tbody tr').count();
  check(allCount > 0, 'all time still lists everything (' + allCount + ')');
  await page.goto(base + '/Approvals');
  check((await page.locator('main').textContent()).includes('last 30 days'), 'approvals shows decisions from the last 30 days, with older on request');

  Object.assign(c, { post });
};
