# First real test of each connection (go-live checklist)

Greenlight's outside connections were built and tested against **simulators**, because none of the
real systems were reachable from where it was built. This is the step-by-step for trying each one
for real, once, before staff rely on it. Work through it on the real server, in order. For each
step: what to do, what "working" looks like, and what to send back if it does not work.

**Before you start**

- Do this while the site is still in **testing mode** (Admin → Settings says *Testing mode*). Anything
  you create can then be cleared with **Admin → Settings → Go live…** at the end.
- Open **Admin → System check** and press **Run the checks**. Every connection gets a light.
  Green = working, amber = needs a look, red = not working, grey = not set up. It makes one small,
  read-only call to each; nothing is sent or changed. Keep it open in a tab and run it again after
  each fix.
- When something fails, send back: the step number, the exact message (from the System check page,
  the request's timeline, or Admin → Settings), and the time it happened. Never send passwords,
  API keys or client secrets.

---

## 1. SQL Server under the app pool's account

So far the database has only been created from a console, signed in as you. The site runs as the IIS
app pool's account, which needs its own sign-in to SQL Server.

1. Make sure the app pool's account has a SQL Server login and is a member of `db_owner` on the
   `SchoolFlow` database (or the permissions in `deploy/database.sql`). The deploy guide, section 3, has
   the exact commands for your DBA.
2. Recycle the app pool (IIS Manager → Application Pools → SchoolFlow → Recycle), then browse to
   `https://forms.bergen.org/healthz`.

**Working:** `/healthz` shows `ok`, and System check → *Database* is green ("Connected and up to date").

**If not:** the home page shows the red *"Database connection failed"* banner, and `/healthz` shows
`database down`. Open **Event Viewer → Windows Logs → Application** on the web server and look for an
error from the site around that time (event ID 2201). Send back its text.

### 1b. An upgrade of a database that already has data

The first upgrade of a database that already holds requests has not been tried yet.

1. **Back up the database** first.
2. Make one test request (any form) so there is data.
3. Install the next update package as usual (`Update-SchoolFlow.ps1`). The site applies database
   updates by itself when it starts.

**Working:** the site comes back, the test request is still there with its history, and System check →
*Database* is green. **If not:** restore the backup, and send back the event log error.

## 2. Microsoft Entra sign-in

1. In a private browser window, browse to the site. You should go to Microsoft's sign-in page and
   come back signed in, with *Build* and *Admin* in the menu.
2. Recycle the app pool and refresh: you should still be signed in.
3. Ask a colleague who is **not** an admin to sign in. They should see the forms, but no *Build* or
   *Admin* menu.
4. Register one Entra group (Admin → Settings → *Microsoft Entra groups*) and give it the Builder role.
   Have a member sign out and in again. Admin → Settings → *People and roles* should show their role
   "from Entra group …". You can check what they see with **Admin → View As**.

**Working:** all four behave as described. **If not:** note which step, the address in the browser
bar when it went wrong, and any error code Microsoft shows (it starts with `AADSTS`).

## 3. Microsoft 365 email

1. Follow *Email through Microsoft 365* in the README (the `Mail.Send` permission, admin consent,
   `Email:Mode = Graph`, `Email:From`, `Email:BaseUrl`), then recycle the app pool.
2. System check → *Email* should be green: Greenlight signed in to Microsoft 365 (nothing is sent).
3. Admin → Settings → **Send me a test email**. It should arrive within a minute or two. Check junk.
4. Submit a test request that needs your own approval (step 5 below does this), and check the
   "Approval needed" email arrives and its link opens the request.
5. If you set `Alerts:DatabaseDownEmail` (step 6), System check → *Database alert email* should be green.

**Working:** the test email and the approval email both arrive, and links open the right page.
**If not:** Admin → Settings lists emails that failed and the reason Microsoft gave. Send that reason.

## 4. Freshservice

These are the parts least certain to match your Freshservice exactly. Use throwaway tickets and
close or delete them afterwards.

1. **Connection.** System check → *Freshservice* should be green. (Admin → Settings → *Test
   connection* says the same, with more detail.)
2. **Locations.** Admin → Locations → *Sync from Freshservice*. The list should match the Location
   choices on your ticket form.
3. **Ticket with a file.** Submit the Device Repair form as yourself with a photo attached.
   *Working:* a ticket appears in Freshservice **with the photo on it**, and the request page shows the
   ticket's live status. *If the photo is missing:* the request's timeline says why; send that line.
4. **Ticket status names.** Admin → Settings → *Show ticket fields*. Your custom statuses (for example
   "Pending client info") should be listed by name.
5. **Replies.** Add a public reply to that ticket in Freshservice. Within two minutes it should show on
   the request page. Add a **private** note too: it must **not** show.
6. **Lookups.** Build a test form with lookup fields (Requester, Agent, Department, Group, Location,
   "My devices"), then use **Test** in the builder. Type part of a real person's name in the
   Requester box: real people should be suggested. Your own devices should appear under "My devices".
   These two (the name search and "my devices") are the least certain of all.
7. **Service request.** If a workflow places a service catalog request, run it once as a test with
   the real catalog item. *Working:* the request appears in Freshservice under that item.
8. **Webhook.** Admin → Settings shows the exact URL, header and body to put in Freshservice's
   Workflow Automator. Trigger it once (update a ticket). *Working:* it appears under *Recent events*
   on that page, and System check → *Ticket events* is green. Check that the ticket number in the
   event is a plain number (the `{{ticket.id_numeric}}` placeholder is unverified).

**Note:** a test request made with the builder's **Test** button never contacts Freshservice (its
tickets are pretend). For steps 3–7 use a **published** form, submitted normally, then delete it
at go-live.

## 5. A full request, end to end

1. Pick a published workflow with an approval step, and make yourself (or a colleague who agreed to
   help) the approver.
2. Submit it. Approve it from the email link, or from **Approvals**.
3. *Working:* the requester gets "Completed", the timeline shows every step, and **Print** gives a
   clean record.

## 6. Database-down alert (optional, but recommended)

1. In `appsettings.Production.json` on the server (never in GitHub), set:
   ```json
   "Alerts": { "DatabaseDownEmail": "your.address@bergen.org" }
   ```
   Several addresses can be separated with `;`. Recycle the app pool.
2. Ask your DBA for a quiet moment, then have them stop the SQL Server login for the app pool
   account for one minute (or stop the database), and browse to the site.
3. *Working:* every page shows the red **"Database connection failed. Technology has been notified."**
   banner, the alert email arrives (at most one an hour), and once the database is back the pages
   return by themselves within 30 seconds and a "connection is back" email follows.

## 7. The other connections

- **GSA per diem** (if `Gsa:ApiKey` is set): System check → *GSA* green. Then fill in a test travel
  form with a real destination ZIP code: meal and hotel rates appear.
- **International per diem:** System check → *State Department per diem rates* green (it reads the State
  Department's page and says when the rates in use were last updated). On Admin → Rates, select **Update now**
  once: well over 100 countries load. (The server must reach `allowances.state.gov`.)
- **Address suggestions:** System check → *Address suggestions* green. Type a street in a form's
  address box: real addresses are suggested. (The server must reach `photon.komoot.io`.)
- **Student roster and staff list** (if set): System check shows how many rows each view returns.
  Then, as someone with Student Access, search for a student in a Student field.

## 8. Background jobs

After the site has been running for an hour, open System check. Every job under *Background jobs*
should be green ("Running normally"), apart from *Email sending* if email is off.
If they are amber ("Late") or the site "last started" a few minutes ago every time you look, the app
pool is stopping when idle: set **Start Mode = AlwaysRunning** and **Idle Time-out = 0** (deploy guide,
section 4 and *Background work*).

## 9. Going live

When everything above is green and staff are ready:

1. **Back up the database** and the uploads folder.
2. **Admin → Settings → Go live…** Tick the requests to delete (grouped by person; nothing is ticked at first),
   or choose to keep or delete all. Type `GO LIVE`, and confirm. This is done once and cannot be undone.
