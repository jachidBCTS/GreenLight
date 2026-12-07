// Browser test area: 13w. name and collapsible menus
// Run through tests/e2e/run.js (see its header); this file is one part of the whole run.
const { S, base, note, check, login } = require('../helpers');

module.exports = async (c) => {
  const { page } = c;
  note('13w. name and collapsible menus');
  await login(page, 'admin@example.org');
  check((await page.locator('.brand').textContent()).includes('Greenlight') && (await page.title()).endsWith('Greenlight'), 'the site is called Greenlight');
  const adminGroup = page.locator('details.nav-group[data-nav-group="admin"]');
  check(await adminGroup.evaluate((d) => !d.open), 'the Admin menu starts closed away from admin pages');
  await adminGroup.locator('summary').click();
  check(await adminGroup.locator('a[href="/Admin/Teams"]').isVisible(), 'clicking Admin opens it');
  await page.waitForFunction(() => localStorage.getItem('sf_nav_admin') === '1');
  await page.goto(base + '/Approvals');
  check(await page.locator('details.nav-group[data-nav-group="admin"]').evaluate((d) => d.open), 'an opened menu stays open from page to page');
  await page.locator('details.nav-group[data-nav-group="admin"] summary').click();
  await page.goto(base + '/Admin/Rates');
  check(await page.locator('details.nav-group[data-nav-group="admin"]').evaluate((d) => d.open), 'the menu holding the current page is always open');
  await page.screenshot({ path: S + '/shots/64-sidebar.png' });
};
