// Shared pieces of the browser test: the output folder (S), the app address (base), the list of
// problems found, and the note/check/login helpers every area uses. See run.js for how to run it.
const fs = require('fs');
const S = process.argv[2] || './shots';
const base = process.argv[3] || 'http://127.0.0.1:5080';
fs.mkdirSync(S + '/shots', { recursive: true });
const problems = [];
const note = (m) => console.log(m);
function check(cond, msg) { if (cond) note('  ok   ' + msg); else { note('  FAIL ' + msg); problems.push(msg); } }

async function login(page, email) {
  // Signing out is a POST (with the anti-forgery token); opening the address shows the button.
  await page.goto(base + '/Account/SignOut');
  if (await page.locator('main form button:has-text("Sign out")').count()) {
    await page.click('main form button:has-text("Sign out")');
    await page.waitForURL(/DevLogin/);
  }
  await page.goto(base + '/Account/DevLogin');
  await page.click(`button[value="${email}"]`);
  await page.waitForURL(base + '/');
}

/** The number of the request the page shows; addresses hold a random code instead (queue #163). */
async function requestNumber(page) { return (await page.locator('h1').first().textContent()).match(/#(\d+)/)[1]; }

module.exports = { requestNumber, S, base, problems, note, check, login };
