// Browser test area: 1. teacher home
// Run through tests/e2e/run.js (see its header); this file is one part of the whole run.
const { S, base, note, check, login } = require('../helpers');

module.exports = async (c) => {
  const { page } = c;
  note('1. teacher home');
  await login(page, 'teacher@example.org');
  await page.screenshot({ path: S + '/shots/01-home.png' });
  check(await page.locator('.wf-card').count() === 4, 'four live forms on home (ticket-triggered draft hidden)');
  check(await page.locator('a[href="/Builder"]').count() === 0, 'staff do not see builder nav');
  const css = (await page.request.get(base + await page.locator('link[rel=stylesheet]').getAttribute('href'))).headers();
  check(!!css['content-encoding'] && /immutable/.test(css['cache-control'] || ''), 'styles travel compressed and are kept by the browser');
  const html = (await page.request.get(base + '/')).headers();
  check(!!html['content-encoding'] && /no-store|no-cache/.test(html['cache-control'] || ''), 'pages travel compressed and are never kept (' + html['cache-control'] + ')');
  await page.goto(base + '/Builder');
  check(page.url().includes('/Account/Denied'), 'staff who neither build nor own a workflow are refused the Workflows page (' + page.url() + ')');
  const api = await page.evaluate(async () => (await fetch('/api/builder/1')).status);
  check(api === 404, 'staff cannot load a workflow in the builder API (status ' + api + ')');

  const signOutByLink = await page.evaluate(async () => (await fetch('/Account/SignOut', { redirect: 'manual' })).status);
  check(signOutByLink === 200 && await page.evaluate(async () => (await fetch('/api/forms/1/previous')).status) !== 401, 'opening the sign-out address does not sign you out (a link from elsewhere cannot)');
  const forged = await page.evaluate(async () => (await fetch('/Account/SignOut', { method: 'POST', redirect: 'manual' })).status);
  check(forged === 400, 'a sign-out posted without the anti-forgery token is refused (' + forged + ')');
  await page.goto(base + '/');
  await page.click('.signout-form button');
  await page.waitForURL(/DevLogin/);
  check(true, 'the sidebar button signs you out');
  await login(page, 'teacher@example.org');
};
