// Browser test area: 13z. passing an approval to someone else, with staff email suggestions
// Run through tests/e2e/run.js (see its header); this file is one part of the whole run.
const { S, note, check, login } = require('../helpers');

module.exports = async (c) => {
  const { page, submitTrip } = c;
  note('13z. passing an approval to someone else, with staff email suggestions');
  const passUrl = await submitTrip('Botanical garden');
  await login(page, 'principal@example.org');
  await page.goto(passUrl);
  await page.click('.approve-box summary:has-text("Pass to someone else")');
  const passTo = page.locator('.approve-box details[open] input[type=email]');
  await passTo.pressSequentially('avery', { delay: 30 });
  await page.waitForSelector('.people-pop:not([hidden]) li', { timeout: 5000 });
  check((await page.locator('.people-pop').textContent()).includes('admin@example.org'), 'typing a name suggests staff email addresses');
  const popBox = await page.locator('.people-pop').boundingBox();
  const inputBox = await passTo.boundingBox();
  check(popBox.y >= inputBox.y + inputBox.height - 1 && popBox.y < inputBox.y + inputBox.height + 12 && popBox.x <= inputBox.x + 1 && popBox.x + popBox.width >= inputBox.x + inputBox.width - 1, 'the suggestions open right under the box being typed in (' + JSON.stringify([popBox, inputBox]) + ')');
  await passTo.press('ArrowDown');
  await passTo.press('Enter');
  check(await passTo.inputValue() === 'admin@example.org' && await page.locator('.people-pop').isHidden(), 'a suggestion can be picked with the keyboard');
  await passTo.fill('');
  await passTo.pressSequentially('avery', { delay: 30 });
  await page.waitForSelector('.people-pop:not([hidden]) li');
  await page.screenshot({ path: S + '/shots/58-pass-on.png', fullPage: true });
  await passTo.fill('teacher@example.org');
  await page.click('.approve-box details[open] button:has-text("Pass it on")');
  await page.waitForSelector('.flash.bad');
  check((await page.locator('.flash.bad').textContent()).includes('person who asked'), 'an approval cannot be passed to the requester');
  await page.click('.approve-box summary:has-text("Pass to someone else")');
  await page.locator('.approve-box details[open] input[type=email]').fill('admin@example.org');
  await page.fill('.approve-box details[open] input[name=note]', 'You know this programme better.');
  await page.click('.approve-box details[open] button:has-text("Pass it on")');
  await page.waitForSelector('.flash.ok');
  check((await page.locator('.timeline').textContent()).includes('passed from principal@example.org to admin@example.org'), 'passing an approval on is on the request\'s history');
  check(await page.locator('.approve-box').count() === 0, 'the person who passed it on no longer has it to decide');
  const people = await page.evaluate(async () => (await fetch('/api/people?q=a')).json());
  check(Array.isArray(people) && people.length === 0, 'email suggestions need at least two characters');
};
