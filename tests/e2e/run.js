const { chromium } = require('playwright');
// End-to-end browser test. Drives a real browser through the whole app in Development mode
// (dev sign-in, simulated Freshservice). Needs a FRESH database and Playwright installed.
//
//   ASPNETCORE_ENVIRONMENT=Development Freshservice__WebhookSecret=test-secret-1234567890 \
//     PdfExport__BrowserPath=/opt/pw-browsers/chromium PdfExport__SiteUrl=http://127.0.0.1:5080 \
//     Database__ConnectionString="Data Source=/tmp/e2e.db" dotnet run --project src/SchoolFlow.Web
//   node tests/e2e/run.js ./shots http://127.0.0.1:5080
//
// The checks live in tests/e2e/areas/, one file per area, run in the order listed below. Shared
// helpers (note, check, login, output folder, app address) are in helpers.js. Areas build on each
// other: the database state (requests, workflows, people) and values passed in the context object
// `c` (page, field, getJson, submitTrip, post, ...) come from earlier areas, so the whole list
// always runs; there is no option to run only some areas.
const { problems, note } = require('./helpers');

const areas = [
  '01-home', '02-purchase', '03-repair-form', '04-builder', '05-previous-request', '06-departments-chains',
  '07-locations', '08-save-later', '09-attachments', '10-permissions', '11-calendar-standin-sendback',
  '12-import-pages-fields', '13-travel', '14-students', '15-request-lists', '16-pass-approval', '17-menus',
  '18-districts-staff-fields', '19-admin-help-mobile', '20-system-check-view-as', '21-memos',
  '22-skill-examples', '23-groups-search-school-year', '24-correct-answers-print', '25-building-viewers', '26-earlier-request',
  '27-schools-version', '28-paper-labels', '29-import-into-warning', '30-print-preview', '31-dec28',
];

(async () => {
  const browser = await chromium.launch();
  const ctx = await browser.newContext({ viewport: { width: 1360, height: 900 } });
  const page = await ctx.newPage();
  page.on('console', (m) => { if (m.type() === 'error' && !/40[0134]/.test(m.text())) { problems.push('console: ' + m.text()); note('  CONSOLE ' + m.text()); } });
  page.on('pageerror', (e) => { problems.push('pageerror: ' + e.message); note('  PAGEERROR ' + e.message); });
  page.on('response', (r) => { if (r.status() >= 500) { problems.push('500: ' + r.url()); note('  HTTP ' + r.status() + ' ' + r.url()); } });

  const c = { browser, ctx, page };
  for (const area of areas) await require('./areas/' + area)(c);

  await browser.close();
  note('\n' + (problems.length ? problems.length + ' PROBLEM(S):\n' + problems.join('\n') : 'ALL CHECKS PASSED'));
})().catch((e) => { console.log('SCRIPT ERROR', e.message.split('\n').slice(0, 6).join('\n')); console.log(problems.join('\n')); process.exit(1); });
