// Browser test area: 13y. where each request is, in lists
// Run through tests/e2e/run.js (see its header); this file is one part of the whole run.
const { S, base, note, check, login } = require('../helpers');

module.exports = async (c) => {
  const { page } = c;
  note('13y. where each request is, in lists');
  await login(page, 'admin@example.org');
  await page.goto(base + '/Requests?scope=managed');
  const listLines = await page.locator('.stop-line').allTextContents();
  check(listLines.length >= 1 && listLines.every((t) => /Waiting on /.test(t) && /(Here now · today|Waiting \d+ school days?|Overdue)/.test(t)),
    'the request list shows each waiting request\'s stop, whose desk and how long (' + listLines.length + ')');
  await page.screenshot({ path: S + '/shots/61-requests-list.png', fullPage: true });
  await login(page, 'teacher@example.org');
  await page.goto(base + '/');
  check(await page.locator('.table .stop-line').count() === await page.locator('.table tbody tr:has(.pill.warn)').count(), 'recent requests on Home show where each waiting one is (' + await page.locator('.table .stop-line').count() + ')');
  check(await page.locator('.wf-card .wf-dot svg').count() === await page.locator('.wf-card').count(), 'every form tile has a picture');
  await page.screenshot({ path: S + '/shots/60-home-icons.png', fullPage: true });
  await login(page, 'admin@example.org');
  await page.goto(base + '/Approvals');
  check(await page.locator('.approve-box .stop-line .age-pill').count() >= 1, 'the approvals inbox shows how long each one has waited');
};
