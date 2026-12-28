// Browser test area: 20. Dec 7 batch: building viewers (#105) — secretaries and principals read their buildings' requests
// Run through tests/e2e/run.js (see its header); this file is one part of the whole run.
const { S, base, note, check, login } = require('../helpers');

module.exports = async (c) => {
  const { page } = c;
  note('20. Dec 7 batch: building viewers (#105)');

  // An admin gives a secretary the teacher's building (Teterboro on the sample staff list).
  await login(page, 'admin@example.org');
  await page.goto(base + '/Admin/BuildingViewers');
  check(await page.locator('form[action*="Add"] .building-choices label:has-text("Teterboro")').count() === 1, 'the buildings come from the staff list');
  await page.fill('#bv-email', 'secretary@example.org');
  await page.check('form[action*="Add"] .building-choices label:has-text("Teterboro") input');
  await page.click('form[action*="Add"] button:has-text("Give access")');
  await page.waitForSelector('.flash');
  check((await page.locator('table').textContent()).includes('secretary@example.org') && (await page.locator('table').textContent()).includes('Teterboro'),
    'the secretary is listed with their building');
  await page.screenshot({ path: S + '/shots/96-building-viewers.png', fullPage: true });

  // The form setting in the builder.
  await page.goto(base + '/Builder/Edit/1');
  await page.waitForSelector('.bld-title');
  check(await page.locator('label.b-toggle:has-text("Hide from building viewers")').count() === 1, 'the builder offers “Hide from building viewers” in the form settings');

  // The secretary (not on the sign-in list: typed in) sees the teacher's requests, read-only.
  await page.goto(base + '/Account/SignOut');
  if (await page.locator('main form button:has-text("Sign out")').count()) {
    await page.click('main form button:has-text("Sign out")');
    await page.waitForURL(/DevLogin/);
  }
  await page.goto(base + '/Account/DevLogin');
  await page.fill('#custom', 'secretary@example.org');
  await page.click('button:has-text("Sign in")');
  // Queue #157: not on the staff list, so refused until an admin lets them in.
  await page.waitForURL(/NotStaff/);
  check((await page.locator('h1').textContent()).includes('for district staff'), 'someone not on the staff list gets the “staff only” page');
  check((await page.goto(base + '/Requests')).url().includes('NotStaff') && (await page.request.get(base + '/api/people?q=te')).status() === 403, 'and nothing else opens, API included');
  await page.screenshot({ path: S + '/shots/110-not-staff.png' });
  await login(page, 'admin@example.org');
  await page.goto(base + '/Admin/People');
  check((await page.locator('#staff-only').textContent()).includes('secretary@example.org'), 'admins see who was refused');
  await page.screenshot({ path: S + '/shots/111-staff-only.png', fullPage: true });
  await page.click('#staff-only li:has-text("secretary@example.org") button:has-text("Let in")');
  await page.waitForSelector('.flash.ok');
  await page.goto(base + '/Account/SignOut');
  await page.click('main form button:has-text("Sign out")');
  await page.waitForURL(/DevLogin/);
  await page.fill('#custom', 'secretary@example.org');
  await page.click('button:has-text("Sign in")');
  await page.waitForURL(base + '/');
  await page.goto(base + '/Requests?scope=buildings&period=all');
  check(await page.locator('.seg a:has-text("My buildings").on').count() === 1, 'the secretary has a “My buildings” list');
  const rows = await page.locator('tbody tr').count();
  check(rows > 0 && (await page.locator('tbody').textContent()).includes('Taylor Teacher'), `the teacher's requests are listed (${rows})`);
  check(await page.locator('a:has-text("Export to spreadsheet")').count() === 0 && await page.locator('.pager a:has-text("Reports")').count() === 0,
    'no spreadsheet export or reports on My buildings');
  await page.screenshot({ path: S + '/shots/97-my-buildings.png', fullPage: true });
  const exported = await page.request.get(base + '/Requests?handler=Export&scope=buildings&period=all');
  check(exported.status() === 404, 'the export address refuses My buildings (' + exported.status() + ')');

  await page.click('tbody tr:first-child a[href*="/Requests/Detail/"]');
  await page.waitForURL(/Requests\/Detail\/[0-9a-f]{32}/);
  const id = page.url().split('/').pop().split('?')[0].split('#')[0];
  check(await page.locator('button:has-text("Approve")').count() === 0 && await page.locator('form[action*="Comment"]').count() === 0,
    'on the request: no approving and no writing in the discussion');
  const print = await page.request.get(base + '/Requests/Print/' + id);
  check(print.status() === 200, 'the secretary can open the printout (' + print.status() + ')');
  await page.screenshot({ path: S + '/shots/98-building-viewer-request.png' });

  await login(page, 'teacher@example.org');
};
