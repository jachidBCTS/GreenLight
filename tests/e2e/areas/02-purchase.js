// Browser test area: 2. purchase form / 3. approval / 4. webhook
// Run through tests/e2e/run.js (see its header); this file is one part of the whole run.
const { S, base, note, check, login } = require('../helpers');

module.exports = async (c) => {
  const { page } = c;
  note('2. purchase form');
  await page.goto(base + '/');
  await page.click('.wf-card:has-text("Technology Purchase")');
  await page.waitForSelector('.sf-form');
  await page.waitForFunction(() => document.querySelector('input[type=date]')?.value);
  const field = (label) => page.locator(`.sf-field:has(> .sf-label:has-text("${label}")), .sf-field:has(> .sf-check:has-text("${label}"))`).first();
  check(await field('License length').isHidden(), 'license years hidden initially');
  check(await field("Approver's email").isHidden(), 'approver hidden initially');
  await field('What do you need?').locator('input').fill('Graphing calculators');
  await field('Department').locator('select').selectOption({ label: 'Mathematics' });
  await page.locator('.sf-option:has-text("Both")').click();
  await field('License length').waitFor({ state: 'visible' });
  check(true, 'license years appears for Both');
  await field('License length').locator('input').fill('2');
  const row = page.locator('.sf-table tbody tr').first();
  await row.locator('input').nth(0).fill('TI-84');
  await row.locator('select').selectOption('Hardware');
  await row.locator('input').nth(1).fill('10');
  await row.locator('input').nth(2).fill('20');
  await page.click('text=+ Add row');
  const row2 = page.locator('.sf-table tbody tr').nth(1);
  await row2.locator('input').nth(0).fill('Desmos Pro');
  await row2.locator('select').selectOption('Software');
  await row2.locator('input').nth(1).fill('3');
  await row2.locator('input').nth(2).fill('50.5');
  await page.keyboard.press('Tab');
  await page.waitForFunction(() => [...document.querySelectorAll('.sf-field.is-calc')].some((f) => f.textContent.includes('Order total') && f.textContent.includes('$503.00')), null, { timeout: 5000 }).catch(() => {});
  const calcText = async (label) => (await field(label).locator('output').textContent());
  check(await row.locator('output').textContent() === '$200.00', 'hardware line = $200.00 (got ' + await row.locator('output').textContent() + ')');
  check(await row2.locator('output').textContent() === '$303.00', 'software line x2 years = $303.00 (got ' + await row2.locator('output').textContent() + ')');
  check(await calcText('Subtotal') === '$503.00', 'subtotal $503.00 (got ' + await calcText('Subtotal') + ')');
  check(await calcText('Estimated shipping') === '$0.00', 'shipping $0.00 (order over $250) (got ' + await calcText('Estimated shipping') + ')');
  check(await calcText('Order total') === '$503.00', 'total $503.00 (got ' + await calcText('Order total') + ')');
  check(await field("Approver's email").isVisible(), 'approver appears at >= $500');
  await page.screenshot({ path: S + '/shots/02-form.png', fullPage: true });

  await page.click('main button[type=submit]');
  await page.waitForSelector('.sf-banner:not([hidden])');
  check((await field("Approver's email").locator('.sf-error').textContent()).includes('required'), 'submit blocked: approver required');
  check((await field('Justification').locator('.sf-error').textContent()).includes('required'), 'submit blocked: justification required when >= 500');
  await field("Approver's email").locator('input').fill('teacher@example.org');
  await field('Justification').locator('textarea').fill('Needed for <b>algebra</b> & "stats"');
  await page.click('main button[type=submit]');
  await page.waitForTimeout(600);
  check((await field("Approver's email").locator('.sf-error').textContent()).includes('own request'), 'custom rule: cannot approve own request');
  await field("Approver's email").locator('input').fill('principal@example.org');
  await page.click('main button[type=submit]');
  await page.waitForURL(/Requests\/Detail\/[0-9a-f]{32}/);
  const runUrl = page.url();
  check((await page.locator('.page-head .pill').textContent()) === 'Awaiting approval', 'run is awaiting approval');
  check(await page.locator('.approve-box').count() === 0, 'submitter cannot approve');
  check((await page.locator('.answers').textContent()).includes('<b>algebra</b>'), 'HTML in answers is shown as text, not rendered');
  await page.screenshot({ path: S + '/shots/03-detail-waiting.png', fullPage: true });

  note('3. approval');
  await login(page, 'principal@example.org');
  check((await page.locator('.sidebar a[href="/Approvals"] .badge').textContent()).trim() === '1', 'approver sees badge 1');
  await page.goto(base + '/Approvals');
  await page.screenshot({ path: S + '/shots/04-approvals.png' });
  check((await page.locator('.approve-box .pre').textContent()).includes('$503.00'), 'approval instructions rendered with total');
  await page.click('.approve-box a.btn');
  await page.fill('.approve-box textarea', 'Go ahead');
  await page.click('button[name=decision][value=approve]');
  await page.waitForSelector('.flash.ok');
  check((await page.locator('.page-head .pill').textContent()) === 'With help desk', 'after approval: waiting on ticket');
  const timeline = await page.locator('.timeline').textContent();
  check(timeline.includes('[Simulated] Created Freshservice ticket #90001'), 'ticket created (simulated)');
  check(timeline.includes('Added a private note'), 'approval note added');
  await page.screenshot({ path: S + '/shots/05-detail-ticket.png', fullPage: true });

  note('4. webhook');
  const hook = async (body, secret) => page.evaluate(async ([b, s]) => {
    const r = await fetch('/api/webhooks/freshservice', { method: 'POST', headers: Object.assign({ 'Content-Type': 'application/json' }, s ? { 'X-SchoolFlow-Secret': s } : {}), body: JSON.stringify(b) });
    return [r.status, await r.text()];
  }, [body, secret]);
  check((await hook({ ticket: { id: 90001, status: 5 } }, 'wrong'))[0] === 401, 'webhook rejects wrong secret');
  check((await hook({ ticket: { id: 90001, status: 5 } }, null))[0] === 401, 'webhook rejects missing secret');
  let r = await hook({ event: 'ticket_updated', ticket: { id: 'INC-90001', status: 3 } }, 'test-secret-1234567890');
  check(r[0] === 200 && r[1].includes('resumed 0'), 'status 3 does not resume: ' + r[1]);
  r = await hook({ event: 'ticket_updated', ticket: { id: 'INC-90001', status: 5 } }, 'test-secret-1234567890');
  check(r[0] === 200 && r[1].includes('resumed 1'), 'status 5 resumes: ' + r[1]);
  await page.goto(runUrl);
  check((await page.locator('.page-head .pill').textContent()) === 'Completed', 'run completed after webhook');

  Object.assign(c, { field });
};
