// Browser test area: 22. Dec 11 batch: schools from the staff list + deleting unused entries (#117), version (#116)
// Run through tests/e2e/run.js (see its header); this file is one part of the whole run.
const { S, base, note, check, login } = require('../helpers');

module.exports = async (c) => {
  const { page, submitTrip } = c;
  note('22. Dec 11 batch: schools from the staff list, delete unused entries, version on System check');
  await submitTrip('Botanical garden'); // a Science request, so Science is "used"
  await login(page, 'admin@example.org');
  // The delete list is a fold-out remembered per device: open it only when it is shut.
  const openDeleteList = async () => {
    if (!(await page.locator('details[data-fold="dept-delete"]').evaluate((d) => d.open))) await page.click('summary:has-text("Delete entries you don\'t need")');
  };

  // #116: System check says which build runs and on which .NET.
  await page.goto(base + '/Admin/SystemCheck');
  const version = await page.locator('#version').textContent();
  check(version.includes('Built on this computer') && version.includes('.NET'), 'System check shows the build and .NET version');
  await page.locator('#version').screenshot({ path: S + '/shots/27-version.png' });

  // #117: schools from the staff list, switched off, with their district.
  await page.goto(base + '/Admin/Departments');
  await page.click('button:has-text("Add schools from the staff list")');
  await page.waitForSelector('.flash.ok');
  check((await page.locator('.flash.ok').textContent()).includes('school'), 'schools added from the staff list');
  const academy = page.locator('details.team-card:has(.team-name:text-is("ACADEMY"))');
  check(await academy.count() === 1, 'a staff-list school is on the page');
  check((await academy.locator('summary').textContent()).includes('BCTS') && (await academy.locator('summary').textContent()).includes('Off'),
    'the school keeps its district and is switched off');
  await page.click('button:has-text("Add schools from the staff list")');
  await page.waitForSelector('.flash.ok');
  check((await page.locator('.flash.ok').textContent()).includes('already here'), 'adding schools again adds nothing');

  // A department used by requests has no Delete button and is not in the delete list.
  const science = page.locator('details.team-card:has(.team-name:text-is("Science"))');
  check(await science.locator('button:has-text("Delete")').count() === 0, 'a department with requests cannot be deleted');
  await openDeleteList();
  check(await page.locator('.dept-picks label:has-text("Science")').count() === 0, 'used departments are not offered for deleting');
  await page.screenshot({ path: S + '/shots/27-departments-delete.png', fullPage: true });

  // Delete one from its card.
  await academy.locator('summary').click();
  page.once('dialog', (d) => d.accept());
  await academy.locator('button:has-text("Delete")').click();
  await page.waitForSelector('.flash.ok');
  check(await page.locator('.team-name:text-is("ACADEMY")').count() === 0, 'a school deleted from its card');

  // Delete the ticked ones.
  await openDeleteList();
  await page.locator('.dept-picks label:has-text("VENTURE") input').check();
  page.once('dialog', (d) => d.accept());
  await page.click('button:has-text("Delete ticked")');
  await page.waitForSelector('.flash.ok');
  check(await page.locator('.team-name:text-is("VENTURE")').count() === 0 && await page.locator('.team-name:text-is("BLESHMAN")').count() === 1,
    'only the ticked entry is deleted');

  // Delete every switched-off unused one; used and active ones stay.
  await openDeleteList();
  page.once('dialog', (d) => d.accept());
  await page.click('button:has-text("Delete every switched-off one")');
  await page.waitForSelector('.flash.ok');
  check(await page.locator('.team-name:text-is("BLESHMAN")').count() === 0, 'switched-off unused entries deleted');
  check(await page.locator('.team-name:text-is("Science")').count() === 1 && await page.locator('.team-name:text-is("Music")').count() === 1,
    'used and active departments stay');
};
