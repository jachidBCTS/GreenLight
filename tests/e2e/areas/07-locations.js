// Browser test area: 10. locations
// Run through tests/e2e/run.js (see its header); this file is one part of the whole run.
const { S, base, note, check, login } = require('../helpers');

module.exports = async (c) => {
  const { page, getJson } = c;
  note('10. locations');
  await login(page, 'admin@example.org');
  await page.goto(base + '/Admin/Locations');
  check(await page.locator('.table tbody tr').count() === 3, 'sample locations present');
  await page.click('button:has-text("Sync from Freshservice")');
  await page.waitForSelector('.flash.ok');
  const synced = (await page.locator('.flash.ok').textContent()).trim();
  check(synced.includes('ticket form') && synced.includes('4 added') && synced.includes('1 switched off'), 'sync takes the ticket form\'s Location list and switches off the rest: ' + synced);
  check(await page.locator('tr:has(input[value="Main Building › Library"]) input[data-row-on]').isChecked() === false, 'a location not on the ticket list is switched off');
  check(await page.locator('tr:has(input[value="Academy"]) input[name$=".Name"]').count() === 0, 'names from the ticket list cannot be changed here');
  await page.click('button:has-text("Sync from Freshservice")');
  await page.waitForSelector('.flash.ok');
  check((await page.locator('.flash.ok').textContent()).includes('Already up to date'), 'second sync changes nothing');
  await page.fill('input[name=name][placeholder]', 'Annex › Room 12');
  await page.click('button:has-text("Add location")');
  await page.waitForSelector('.flash.ok');
  // Several changes, one save: nothing is sent until "Save changes".
  const onBox = (name) => page.locator(`tr:has(input[value="${name}"]) input[type=checkbox][data-row-on]`);
  check(await page.locator('[data-batch-save]').isDisabled(), 'Save changes is off until something changes');
  await onBox('Gymnasium').uncheck();
  await onBox('Teterboro').uncheck();
  await page.locator('tr:has(input[value="Annex › Room 12"]) input[name$=".Name"]').fill('Annex › Room 14');
  check(await page.locator('tr.row-changed').count() === 3 && /3 rows changed/.test(await page.locator('.save-bar-text').textContent()), 'changed rows are marked and counted before saving');
  await page.click('[data-batch-undo]');
  await page.waitForFunction(() => !document.querySelector('tr.row-changed'));
  check(await page.locator('tr.row-changed').count() === 0 && await onBox('Gymnasium').isChecked(), 'Undo changes puts every row back');
  await onBox('Gymnasium').uncheck();
  await onBox('Teterboro').uncheck();
  await page.locator('tr:has(input[value="Annex › Room 12"]) input[name$=".Name"]').fill('Annex › Room 14');
  await page.click('[data-batch-save]');
  await page.waitForSelector('.flash.ok');
  check((await page.locator('.flash.ok').textContent()).includes('Saved 3 locations'), 'one save stores every change: ' + (await page.locator('.flash.ok').textContent()).trim());
  await page.locator('tr:has(input[value="Annex › Room 14"]) input[name$=".Name"]').fill('Main Building');
  await page.click('[data-batch-save]');
  await page.waitForSelector('.flash.bad');
  check((await page.locator('.flash.bad').textContent()).includes('already a location called'), 'a new name that is already taken is refused, and nothing is saved');
  await page.locator('tr:has(input[value="Annex › Room 14"]) input[name$=".Name"]').fill('Annex › Room 12');
  await onBox('Teterboro').check();
  await page.click('[data-batch-save]');
  await page.waitForSelector('.flash.ok');
  await page.screenshot({ path: S + '/shots/23-locations.png', fullPage: true });
  await login(page, 'teacher@example.org');
  const locs = await getJson('/api/locations');
  const locNames = locs[1].items.map((i) => i.name);
  check(locNames.includes('Annex › Room 12') && !locNames.includes('Gymnasium'), 'forms offer active locations only');
  await page.goto(base + '/Start/2');
  await page.waitForSelector('.sf-form');
  await page.waitForFunction(() => [...document.querySelectorAll('.sf-field')].some((f) => f.textContent.includes('Where can we pick it up') && f.querySelectorAll('option').length > 3));
  check(true, 'repair form lists locations from the table');
  const spoof = await page.evaluate(async () => {
    const r = await fetch('/api/forms/evaluate', { method: 'POST', headers: { 'Content-Type': 'application/json', RequestVerificationToken: document.querySelector('meta[name=csrf-token]').content },
      body: JSON.stringify({ workflowId: 2, values: { location: { id: 99999, name: 'Nowhere' } } }) });
    return (await r.json()).fields.location.errors.join(' ');
  });
  check(spoof.includes('no longer available'), 'a made-up location is refused');
};
