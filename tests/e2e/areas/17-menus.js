// Browser test area: 13w. name and collapsible menus
// Run through tests/e2e/run.js (see its header); this file is one part of the whole run.
const { S, base, note, check, login } = require('../helpers');

module.exports = async (c) => {
  const { page } = c;
  note('13w. name and collapsible menus');
  await login(page, 'admin@example.org');
  check((await page.locator('.brand').textContent()).includes('Greenlight') && (await page.title()).endsWith('Greenlight'), 'the site is called Greenlight');
  const group = (key) => page.locator(`details.nav-group[data-nav-group="${key}"]`);
  const isOpen = (key) => group(key).evaluate((d) => d.open);
  check((await page.locator('.sidebar nav .nav-heading').textContent()).trim() === 'Admin', 'admins see an Admin heading over their three menus');
  for (const key of ['me', 'setup', 'access', 'system']) check(!(await isOpen(key)), `the ${key} menu starts closed away from its pages`);
  const groupOf = async (href) => (await page.locator(`.sidebar a[href="${href}"]`).evaluate((a) => a.closest('details')?.getAttribute('data-nav-group')));
  check(await groupOf('/Admin/Calendar') === 'setup' && await groupOf('/Admin/ViewAs') === 'access' && await groupOf('/Admin/Audit') === 'system'
    && await groupOf('/Away') === 'me' && await groupOf('/Chains') === undefined, 'each link sits in its menu; Approval Chains stays at the top');
  const icons = await page.locator('.sidebar nav a svg.icon').evaluateAll((svgs) => svgs.map((s) => s.innerHTML));
  check(new Set(icons).size === icons.length, 'every sidebar link has its own icon');
  await group('access').locator('summary').click();
  check(await group('access').locator('a[href="/Admin/Teams"]').isVisible(), 'clicking People & Access opens it');
  await page.waitForFunction(() => localStorage.getItem('sf_nav_access') === '1');
  await page.goto(base + '/Approvals');
  check(await isOpen('access'), 'an opened menu stays open from page to page');
  await group('access').locator('summary').click();
  await page.goto(base + '/Admin/Rates');
  check(await isOpen('setup') && !(await isOpen('access')), 'the menu holding the current page is always open');
  await page.goto(base + '/Admin/Settings');
  check(await isOpen('system'), 'Settings opens the System menu');
  await page.goto(base + '/Account/Signature');
  check(await isOpen('me'), 'My Signature opens My Settings');
  await page.screenshot({ path: S + '/shots/64-sidebar.png' });
};
