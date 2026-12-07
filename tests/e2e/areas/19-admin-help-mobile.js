// Browser test area: 14. admin + help + mobile
// Run through tests/e2e/run.js (see its header); this file is one part of the whole run.
const { S, base, note, check, login } = require('../helpers');

module.exports = async (c) => {
  const { page } = c;
  note('14. admin + help + mobile');
  await login(page, 'admin@example.org');
  await page.goto(base + '/Admin/Settings');
  await page.click('button:has-text("Test connection")');
  check((await page.locator('.panel .flash').first().textContent()).includes('Simulation mode'), 'test connection reports simulation');
  check((await page.locator('body').textContent()).includes('resumed 1 waiting'), 'webhook log shown');
  await page.screenshot({ path: S + '/shots/12-settings.png', fullPage: true });
  await page.click('button:has-text("Show ticket fields")');
  check((await page.locator('body').textContent()).includes('6 Pending client info'), 'settings lists custom ticket statuses');
  await page.goto(base + '/Builder/Edit/1');
  check(await page.evaluate(async () => {
    const r = await fetch('/api/builder/1');
    const d = await r.json();
    return (d.ticketStatuses || []).some((s) => s.value === 6 && s.label === 'Pending client info');
  }), 'builder gets custom ticket statuses');
  await page.goto(base + '/Admin/Settings');
  await page.locator('tr:has-text("teacher@example.org") select').selectOption('Builder');
  await page.waitForSelector('.flash.ok');
  await page.goto(base + '/Help/Formulas');
  check(await page.locator('.fn-table tr').count() > 50, 'formula guide lists functions');
  await page.setViewportSize({ width: 390, height: 800 });
  await page.goto(base + '/');
  await page.screenshot({ path: S + '/shots/13-mobile-home.png' });
  const overflow = await page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth);
  check(overflow <= 0, 'no horizontal overflow on phone home (' + overflow + ')');
  await page.click('.wf-card:has-text("Technology Purchase")');
  await page.waitForSelector('.sf-form');
  const overflow2 = await page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth);
  check(overflow2 <= 0, 'no horizontal overflow on phone form (' + overflow2 + ')');
  await page.screenshot({ path: S + '/shots/14-mobile-form.png', fullPage: true });
};
