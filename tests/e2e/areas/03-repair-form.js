// Browser test area: 5. repair form (lookup, conditional)
// Run through tests/e2e/run.js (see its header); this file is one part of the whole run.
const { S, base, note, check, login } = require('../helpers');

module.exports = async (c) => {
  const { page, field } = c;
  note('5. repair form (lookup, conditional)');
  await login(page, 'teacher@example.org');
  await page.click('.wf-card:has-text("Device Repair")');
  await page.waitForSelector('.sf-form');
  await page.waitForFunction(() => document.querySelectorAll('.sf-field select option').length > 3);
  check(await field('Device name or asset tag').isVisible(), 'device_other visible while no device chosen');
  await field('Which device?').locator('select').selectOption({ index: 1 });
  await field('Device name or asset tag').waitFor({ state: 'hidden' });
  check(true, 'device_other hides once a device is picked');
  await field('What is wrong?').locator('select').selectOption('Lost or stolen');
  await field('A police report').waitFor({ state: 'visible' });
  check(await field('Where can we pick it up?').isHidden(), 'location hidden for lost/stolen');
  await page.click('main button[type=submit]');
  await page.waitForSelector('.sf-banner:not([hidden])');
  check((await field('Details').locator('.sf-error').textContent()).includes('required'), 'details required for lost/stolen');
  await field('Details').locator('textarea').fill('Left on the bus');
  await page.click('main button[type=submit]');
  await page.waitForURL(/Requests\/Detail\/[0-9a-f]{32}/);
  check((await page.locator('.page-head .pill').textContent()) === 'Submitted', 'repair run reads Submitted (its ticket is open)');
  const liveTicket = await page.locator('.ticket-live').textContent();
  check(liveTicket.includes('Help desk ticket #') && liveTicket.includes('Open') && liveTicket.includes('a technician will be in touch'), 'the request page shows the ticket status and the help desk reply');
  await page.screenshot({ path: S + '/shots/05b-ticket-live.png', fullPage: true });
  const t2 = await page.locator('.timeline').textContent();
  check(t2.includes('Set priority_level = 4'), 'priority computed as 4');
  check(t2.includes('private note'), 'lost/stolen branch taken');
  await page.goto(base + '/Requests');
  check(await page.locator('.table tbody tr').count() === 2, 'my requests lists 2');
  // other user's run is not visible
  await login(page, 'principal@example.org');
  const other = await page.goto(page.url().replace(/\/$/, '') + '/Requests/Detail/2');
  check(other.status() === 404, "another person's unrelated request is 404 (" + other.status() + ')');
};
