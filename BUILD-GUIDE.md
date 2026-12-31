# Purchase Order Approval – C# .NET build guide

A small web app (ASP.NET Core Razor Pages, .NET 8) that follows the same process as the Laserfiche purchase order approval (phase 2).

## The flow

The total **including VAT** picks the approver:

| Total | Approver(s) |
|---|---|
| up to 5,000 | the department's manager (Operations, IT; for Finance, the finance manager) |
| 5,001 – 50,000 | the finance manager |
| over 50,000 | the finance manager, **then** the director (two separate tasks) |

- **Approve** needs a signature. It is locked while any field is flagged.
- **Reject** needs a reason (flagging fields is optional) and **returns the order to the requester**, at any step.
- The requester then either **fixes and resubmits** (signing again) or **withdraws** it.
  - A resubmitted order goes **back to the approver who rejected it**, who sees the changes (old → new) and checks each flagged field (*Fixed* / *Still wrong*).
  - If the **amounts, currency or department** changed, earlier approvals no longer count and the route **starts again**. The new amount may pick different approvers.
- **Approved** orders are filed in `App_Data/archive/<Department>/<Year>/PO-0001.txt`, with totals and sign-offs.

The limits and VAT are set in `appsettings.json` under `Workflow`: `ManagerLimit`, `FinanceLimit`, `VatRate`, `LimitsIncludeVat`, and `CustomerName` / `ProcessName` for the email subjects.

## Who does what

- **Only requesters raise purchase orders.** Department managers, the finance manager and the director approve; they have no New order button, and the server refuses a new order from them even if the page is opened directly (`Permissions.CanCreateRequest`).
- **Requesters** see **My orders**: their own orders, with the Show filter (To do, Waiting for approval, Returned, Approved, Withdrawn, All).
- **Approvers** see **Incoming**: only the orders waiting for their approval right now. Orders they approved, returned or that are finished are in the **Repository** and each order's **History** (`Permissions.IsApprover`).
- **Admins** additionally have **Admin › All orders**.

## Business rules that keep it efficient

| Rule | What happens |
|---|---|
| **Overdue** | An order waiting `Workflow:OverdueDays` working days (default 2, Mon–Fri) shows **Overdue** in red in the approver's list, on the order and on Admin. |
| **Daily reminders** | Once a day (working days, from 08:00) the approver of each overdue order is emailed a reminder. Never twice a day. |
| **Oldest first** | Approvers' **Incoming** list is sorted by how long each order has waited, with the waiting time shown ("today", "3 d"). |
| **Away / stand-in** | On **My account**, an approver sets *Away until* and *Who approves for you*. Waiting orders move to the stand-in at once and come back automatically after the date (or with *I'm back now*). The stand-in approves "on behalf of" the absent person. A stand-in never gets a step for an order they already approved, so nobody can approve twice. |
| **Duplicate check** | The approver sees *Possible duplicate* when another order has the same supplier and amount within `DuplicateDays` (30), with links. |
| **Split-order check** | The approver sees *Possible split order* when one requester's orders to one supplier within `SplitDays` (14) together pass an approval limit that each stays under. |
| **Supplier spend** | The approver sees what was approved with this supplier this year. |
| **Withdraw while waiting** | A requester can withdraw an order before it is decided (reason required); the approver is emailed that no action is needed. |
| **Approval note** | An approver can add an optional note when approving; it is in the History and in the final approval email. |
| **No double orders** | Submitting the same order twice within 30 seconds (double click, refresh) is refused. |
| **CSV export** | Every Repository folder downloads as a CSV for Excel (values that look like formulas are neutralised). |
| **Admin figures** | Waiting, overdue, average working days to approve (last 90 days), approved this month by currency, who is away. |
| **Print stamp** | The print copy says APPROVED (with the date), IN APPROVAL · NOT YET VALID, RETURNED or WITHDRAWN. |

## Approval privacy

While an order is **in progress**, an approver never sees what the approvers before them decided. The next approver judges the order on its own merits.

- **Hidden from the next approver** (and from anyone else except the requester): earlier approvers' names, signatures and times in the **Sign-off** block; their steps in the **progress bar** (the director sees *Submitted → Director → Approved*); the reason line (it says only why it is with *them*); earlier sign-offs on the **print copy**; and who changed it last in the **Repository**.
- **Still visible:** everything in the **History** tab (and in the Audit log for admins).
- **The requester** always sees the full progress.
- **Once the order is approved or withdrawn**, everyone who can open it sees the full sign-off.

The rule lives in one place: `PurchaseOrder.HidesApprovalsFrom(viewer)` in `Models/Models.cs`.

## Money

- Each line is quantity × unit price. The subtotal of the lines gets **15% VAT**, giving the **total incl. VAT**. Every amount is rounded to **two decimals**.
- The sums are worked out **in the background**. Nobody sees the calculation: the form shows only item, quantity and unit price, and every screen shows just the **final amount** (incl. VAT).
- Quantity and price boxes accept **numbers only**. A quantity is a whole number; a price has at most two decimals. The server checks this too.

## Corrections: what the approver sees

When a fixed order comes back, the approver sees first:
- a yellow **Changes** box with every change as **old → new**, and the requester's note;
- in the decision panel, each flagged field with what changed, and **Check…** (*Fixed* / *Still wrong*). Approve stays locked until every answer is *Fixed*.

Later approvers don't have to check corrections that were already resolved. Everything (the marks, the changes, the checks) stays in the **History** tab.

## Look and layout

- **Crisp and narrow:** centred, straight edges, 12.5px text, few words. The request form is one narrow card with the approver, total and Submit in its footer; the order screen has a stepper that shows where the order is and what comes next.
- **Side menu:** the menu is on the left. The **‹** button collapses it to icons (and **›** opens it again); the browser remembers your choice.
- **Request form:** one narrow column (720px). Each item line shows **Excl. VAT** and **Incl. VAT**; under the items, the order's Excl. VAT and Incl. VAT totals (no VAT sum is shown). The approver and **Submit** sit at the bottom of the form.
- **Signatures:** a small box; clicking it opens a popup to **Draw** (mouse, finger, pen) or **Type** your name (e.g. John Doe, drawn in a handwriting font), then **OK** or **Cancel**. Tick **Use as my default signature** and it is filled in automatically on every later form and approval (**Change** to sign differently; **Remove saved** in the popup forgets it). Approvers use the same popup.

## Layout at a glance

- **Menu (left):** a yellow **New order** button, then *Work* (Orders with your to-do count, Repository), *Personal* (My emails, My account) and *Manage* (Admin). The ‹ button collapses it to icons.
- **Orders:** the list on the left (Show filter, department, search); on the right the selected order, or an **overview** with counts (To do, Waiting for approval, Returned for changes, Approved) that open the matching list, plus who approves what.
- **Order:** number, stage, supplier and total at the top, with **Print** (and **Edit** for admins) under the total; the progress bar and why it is waiting; *Order* and *History* tabs; the review panel at the bottom.
- **Every page** uses the same width, heading style, compact tables and teal buttons.

## One screen

**Purchase orders** shows the list on the left and the selected order on the right:
- **Filters (one "Show" list, grouped):** *Mine:* To do · *By status:* Waiting for approval, Rejected (returned), Approved, Withdrawn · All orders, each with a count. The list rows are two short lines: supplier and amount, then PO number and status.
- **Why it is waiting:** under the stepper, one line says who has it and why, e.g. "Waiting for Finance Manager. Over ZAR 50,000 incl. VAT, so the finance manager approves, then the director."
- **The review panel** sits below the order, in numbered steps:
  1. *Check the requested changes* (only after a resubmission): each field the requester was asked to change, what changed, and **Correct / Still wrong**.
  2. *Is the order correct and complete?* **Yes — approve it** or **No — it needs changes**.
  3. **Yes:** *Sign and approve* (signature popup, then Approve). **No:** *Mark what needs changing*: click each incorrect field on the order and write what must change. A comment on every marked field is required; there is no separate reason box. **Send back for changes** returns it to the requester, and the email lists each field and comment.
- **History tab:** a timeline, newest first, by version. Each entry shows what happened, who and when; changes show the old value crossed out → the new value; fields to change and checks are listed under each entry.
- **Orders list:** every order shows the same plain status ("Waiting: finance"); orders waiting for you have a small dot and appear under **To do**. **Search** by number, supplier or requester, and filter by department.
- **The selected order:** a progress line, the order in a compact layout, the **sign-off** cards (requester and every approver, with signatures and times), the approval route, and **other orders from the same supplier**.
- **What each person sees:** the approver whose turn it is gets the decision panel; the requester gets "what to correct" when it is sent back; everyone else sees where it is and who signed.
- **Print / save as PDF** opens a clean copy that shows who approved what, and when, with signatures.

## Repository (menu › Repository)

Every form is stored in a folder by where it is: **Awaiting response**, **Rejected**, **Approved**, **Withdrawn**, with counts, a department filter and search. Everyone sees the forms they may open; admins see all of them.

- **Only admins can edit a stored form**, in any folder (the **Edit** button in the repository or on the order). They must give a **reason**. Signatures are kept as they are.
- Every admin change is logged in the order's **History** as "Edited by admin" with before → after, written to the audit log, and emailed to the requester. Forms changed by an admin show an *edited* tag.
- If an admin changes the amounts or department of an order that is still waiting for approval, its approvals restart and the amount picks the approver again. On an approved order the change is recorded and the archived copy is updated; it is not sent for approval again.

## The form

- **Supplier** suggests known suppliers as you type (from earlier orders and a starter list), but any name can be typed.
- **Full name and email** are filled in from the account; the requester can change them.
- **Currencies** are the options of the form's Currency field: admins add or remove codes (e.g. KES) in **Admin › Form builder**. There is no separate settings page.
- The form's sections and fields can still be changed by admins in **Admin › Form builder**. The signature, email, department, currency and line items can be renamed but not removed.

## Emails

With email sending **off** (the default), emails are kept in the app: each person sees their own on **My emails**. With it **on**, they are really sent (see *Going live*), every email ends with a link to the order, and failed emails are tried again after 1, 5, 15 and 60 minutes. **Admin › Emails** shows every email with its status (*Waiting, Sent, Retrying, Failed, In app only*) and the error; a failed one can be sent again. Every email has its own subject in the form **Customer – Process – what it is – timestamp**, for example `ISN - PO Approval - PO-0003 needs your approval - 2026-12-23 14:05`.

**Who can see what:** each person only sees a purchase order once it has been sent to them. A department manager only sees their own department's orders. The finance manager and the director only see an order when it reaches their step, and after that, the ones they worked on. Admins can look at every order, read only.

**Data:** everything is stored in a **SQLite** database, `App_Data/po.db`, created automatically on first run. An old `data.json` from earlier versions is not used.

---

## Sign in, roles and admin

Everyone signs in with their **email and password**. What they can see and do depends on their role. **LOGINS.md** has all the demo logins and the full "who can do what" table.

- **Requester:** limited. Can raise and follow **their own** requests, and fix them when they're sent back. Has no Admin.
- **Department manager, finance manager, director:** review and approve at their own step, as described above.
- **Admin** (the Director to start with): oversees everything under **Admin**:
  - an overview with warnings;
  - **Users**: add people, change roles, give or remove admin rights, reset passwords, unlock, **suspend** (for example while on leave, with a reason and an optional return date), **remove from the system** (not deleted: history is kept and they can be restored);
  - **Form builder**: change the structure of the purchase order form (see below);
  - **All orders**: read only;
  - **Audit log** and **Roles & permissions**.
- Every page is locked by role on the server. Typing a page's address directly gives "You don't have access to this page".

## Form builder (Admin › Form builder)

The starting point is the exact form that was already there (version 1). An admin can:

- **Rename** any section or field, for example "Supplier name" to "Vendor name".
- **Move** sections and fields up or down. A field moves into the next section when it reaches the edge.
- **Add sections**, and add fields of these types: single line, multiple lines, number, date, radio buttons (choose one), checklist (choose any) and drop-down. Each field has required or optional, help text, and options for choice fields.
- **Remove** sections and fields.
- Watch the **preview** on the right while editing.

Changes are a **draft** until they are **published**. Publishing needs a short note and a confirmation, and creates a new **version**. Every version is kept: **Load** puts an old version back into the draft.

Some rules keep the process working:

- Four built-in fields can be **renamed and moved, but not removed**: Email address (needed for the emails), Department (decides who reviews), Currency and Line items (they give the total, and the total decides who approves).
- Full name, Supplier and Date needed can be removed, and put back later.
- Orders that were already filled in keep the version they were made on. Reviewers and the requester always see an order with its own labels.
- Reviewers can highlight and comment on new fields exactly like the old ones. Each field gets its own colour.
- The server checks every answer against the form: required fields, valid options, numbers and dates.

## Run it (5 minutes)

1. Install the **.NET 8 SDK**: <https://dotnet.microsoft.com/download/dotnet/8.0>
2. Open a terminal in the `PoApproval` folder and run (the first time needs internet, to download the SQLite and Identity packages from NuGet):
   ```
   dotnet restore
   dotnet run
   ```
3. Open the address it prints, for example `http://localhost:5005`.
4. Sign in with one of the demo accounts from **LOGINS.md**. They're also listed on the sign-in page while you are developing; click a row to fill it in. Use **Sign out** (under your name, top right) to switch person.

To start again with no data, stop the app and delete `App_Data/po.db` (or the whole `App_Data` folder).

**To look inside the database:** open `App_Data/po.db` with *DB Browser for SQLite* (free) or the *SQLite* extension in VS Code.

---

## Build it yourself, step by step

### Step 1: Create the project
```
dotnet new webapp -n PoApproval
cd PoApproval
```
This makes an empty Razor Pages website. Delete `Pages/Privacy.cshtml` and `Pages/Privacy.cshtml.cs`.

### Step 2: The data shapes (`Models/Models.cs`)
These describe what we store:
- `User`: built on ASP.NET Core Identity's `IdentityUser<int>` (email, password hash, security stamp, lockout), plus name, role (`Requester`, `DepartmentManager`, `FinanceManager`, `Director`), department, admin right and account status.
- `PurchaseOrder`: supplier, department, date, line items, VAT rate, the requester's signature, **stage** (where it is now), **assignee** (who must act), **revision**, `SentBackFrom` (where a correction returns to) and `LastChanges` (the latest correction). `Subtotal`, `Vat` and `Total` are worked out to two decimals.
- `HistoryEntry`: one action: who, their role, what, a comment, the parts marked as wrong, the corrections checked, the changes made (before → after) and the signature. Entries are never changed or deleted.
- `PurchaseOrder.CanBeSeenBy(user)`: the visibility rule. True only for the requester, the person it is with now, and anyone who already worked on it.
- `Notification`: a simulated email.
- `Models/Form.cs`: the **form structure** as data. A `FormSchema` (one version) has `SectionDef`s, and those have `FieldDef`s (key, label, type, required, options). `FormRules` checks a new version before it is saved. Each `PurchaseOrder` stores its `FormVersion` and the `Answers` to admin-added fields.
- `User.Status`: `Active`, `Suspended` (with reason and return date) or `Removed`.
- `Stage`: `ManagerReview` (up to 5,000) or `FinanceReview` (over 5,000) → `DirectorReview` (over 50,000) → `Approved`; `ReturnedToRequester` after a rejection; `Withdrawn`.

### Step 3: The database (`Data/`)
Packages (in `PoApproval.csproj`): `Microsoft.EntityFrameworkCore.Sqlite` and `Microsoft.AspNetCore.Identity.EntityFrameworkCore`.

- `Data/AppDbContext.cs`: the SQLite database with Entity Framework Core. Identity's tables (`AspNetUsers`, …) plus `PurchaseOrders`, `LineItems`, `HistoryEntries`, `Issues`, `Notifications`, `AuditLog`, `FormVersions`, `Suppliers` and `AppMeta` (the running PO, email and audit numbers). Small lists inside a row (answers to admin-added fields, the notes of one step) are stored as JSON text; the form's structure is stored as one JSON document per version.
- `Data/DataStore.cs`: how the rest of the app reads and saves. `Write` loads the data, applies the change and saves it in **one transaction**: if a rule fails half-way, nothing is saved. `Read` uses a copy kept in memory and refreshed after every change.
- `Data/Seeder.cs`: on first run, creates the database and tables (`EnsureCreated`), the accounts (six demo accounts in Development; one admin with a one-time password anywhere else), version 1 of the form and a starter list of suppliers.

For a production system you would switch from `EnsureCreated` to EF Core **migrations**, so the database can be upgraded without losing data.

### Step 4: The rules (`Services/WorkflowService.cs`)
This is the most important file. Every rule of the process is here:
- `Submit`: checks the form (including the signature), works out the totals and sends it to the department's manager.
- `Review`: one method for every approver: **Approve** (signed, nothing marked), **SendBack** (at least one part marked, each with a comment) or **Reject** (reason and signature). Corrected parts must each be answered "resolved" or "still wrong" first.
- `Resubmit`: only the requester, only when it was sent back. Works out the changes (before → after), and decides where it goes: back to whoever sent it back, or to the manager if the money or department changed.
- `Advance` / `NextAfter`: the next decision by amount, skipping a step whose person already approved this version.
- `FindAssignee`: who must act. Finance's department manager is the finance manager.
- `Validate`: strict checks: date, department, supplier, currency, numbers (whole quantities, prices with at most two decimals), name, email, signature and admin-added fields.
- `Signatures.IsValid`: a signature must be a real PNG picture from the signature pad.
- `CleanNotes`: every marked part **must** have a comment.
- `DataStore.Write` runs in one database transaction, so a rule that fails half-way saves nothing.
- Every step checks that **the person acting is the one assigned**. Nobody can act on someone else's task.

### Step 5: Sign-in and access (`Security/`, `Services/AccountService.cs`, `Services/CurrentUser.cs`)
- **ASP.NET Core Identity** does the sign-in: it hashes and checks passwords, counts wrong passwords and locks the account, and issues the sign-in cookie.
- `Security/AuthSetup.cs`: Identity's settings (password rules, lockout after 5 tries for 15 minutes, unique emails); the cookie (8 hours, HttpOnly, SameSite=Strict); the **security stamp check on every request**, so a changed or suspended account is signed out at once; the access policy (`Admin`); the forced password change; and `PoClaimsFactory`, which adds the role and "Admin" to the cookie.
- `Security/PasswordRules.cs`: friendly password-rule messages and temporary passwords.
- `Services/AccountService.cs`: sign in and out (Identity's `SignInManager`), change password, and the admin actions (create, role, admin rights, reset, unlock, suspend, remove and restore) through Identity's `UserManager`, all written to the audit log.
- `Services/FormService.cs`: the form builder: save a draft, publish a new version, discard, load an old version. Only admins can use it.
- `Models/Models.cs` → `Permissions`: every "who can do what" rule in one place.
- `Program.cs`: every page needs sign-in, except the sign-in page. `/Admin` is for admins only.

### Step 6: Connect everything (`Program.cs`)
Registers the store, the rules and the current user, and turns on Razor Pages.

### Step 7: The screens (`Pages/`)
| Page | What it does |
|---|---|
| `Orders` | The main screen: the list with filters on the left, the selected order on the right, and the decision panel for the approver whose turn it is |
| `Requests/Edit` | New request, or correct a sent-back request (requester only). Parts to correct are highlighted |
| `Requests/Print` | A clean copy to print or save as PDF, with the sign-offs and signatures |
| `Outbox` | Your own simulated emails |
| `Admin/Form` | The form builder: a draft, a live preview, publish with a note, and the version history |
| `Admin/User` | One person: role, admin rights, password reset, suspend, remove or restore |
| `Shared/_OrderDetail` | The selected order: header, progress, correction box, order, sign-off, decision panel, route and related orders |
| `Shared/_PoSections` | The order in a compact read-only layout. Approvers click a part to mark it as wrong |
| `Shared/_SignOff` | Requester and approver signatures, with times; steps still to come show as "Waiting" |
| `Shared/_SignaturePad` + `wwwroot/js/sigpad.js` | The signature pad (mouse, finger or pen) |
| `Shared/_ReviewScript` | The rules of the decision panel on screen (the server checks them again) |
| `Shared/_History` | Every action, mark, correction and check, grouped by version |

### Step 8: Test the whole flow
1. **Test Requester:** new order for **IT**, 2 monitors at 1,899. Total 4,367.70 → approver **IT manager**. Sign and submit.
2. **IT Manager:** open it from **To do**. Click *Items*, write what is wrong, give a reason, and **Reject**.
3. **Test Requester:** open it → **Fix & resubmit**. Change the quantity, sign again, resubmit.
4. **IT Manager:** it is back with a **Changes** box. Set the flag to **Fixed**, sign, **Approve** → Approved.
5. Try 3 laptops at 13,000 (49,783.50 incl. VAT) → **finance manager** only.
6. Try one item at 80,000 → **finance manager**, then **director**.
7. Check **Emails** as each person, and **Print** an approved order.

Or run the automatic test (checks: the flow, rejections and resubmits, VAT, signatures, filters, the form builder and accounts, including attempts to break the rules) while the app is running in Development on a fresh `App_Data`: `python test_flow.py http://localhost:5005`

---

## Going live (production)

### What is already built in
| Area | What it does |
|---|---|
| Sign-in | ASP.NET Core Identity: hashed passwords, 10+ characters with mixed types, lockout after 5 wrong tries, sessions end when an admin changes someone's role or password |
| Password guessing | at most 10 sign-in attempts a minute from one address (on top of the lockout) |
| Browser protection | Content-Security-Policy, no framing, nosniff, strict referrer, HSTS + https redirect outside Development, cookies https-only |
| Sign-in keys | kept in `App_Data/keys`, so people stay signed in across restarts and updates |
| Errors | friendly 404 / 403 / 429 / error pages; details go to the log with a reference number, never to the screen |
| Database | SQLite in WAL mode (several people at once), automatic upgrades of older databases (`Data/SchemaUpgrader.cs`) |
| Backups | a copy every night at 01:00, last 14 kept, **Admin › Backups** to back up now or download |
| Email | real SMTP sending with retries, status per email (**Admin › Emails**) |
| Monitoring | `GET /healthz` returns *Healthy* when the database answers |
| Big lists | the orders list shows the newest 100 with **Show more** |

### Settings (appsettings.Production.json)
`appsettings.Production.json` is a template. Change the example values:
- `AllowedHosts`: your site's host name, e.g. `po.isn.co.za`.
- `ReverseProxy`: `true` when IIS, nginx, Azure App Service or a load balancer sits in front.
- `Email`: your SMTP server, `From` address and `PublicUrl` (the site's address, used for links in emails).
- **Never put the email password in a file.** Set it as an environment variable: `Email__Password=...` (two underscores).
- `Backup`: `Hour`, `Keep`, or `Enabled: false` if your server already backs up `App_Data`.

On the first run in Production **no demo accounts are made**. One admin is created, `admin@po.local`, and its one-time password is printed in the console/log. Sign in, change it, then create the real users in **Admin › Users**.

### Option A: Docker
```
docker build -t po-approval .
docker run -d -p 8080:8080 -v po-data:/app/App_Data -e Email__Password=... --name po-approval po-approval
```
Put https in front (nginx, Caddy, Azure, IIS). All data lives in the `po-data` volume.

### Option B: a Windows server with IIS
1. Install the **.NET 8 Hosting Bundle** on the server.
2. `dotnet publish -c Release -o C:\inetpub\po-approval`
3. In IIS, add a site pointing to that folder (app pool: *No Managed Code*), with an https binding.
4. Give the app pool user **modify** rights on the `App_Data` folder.
5. Set `ASPNETCORE_ENVIRONMENT=Production` and `Email__Password` in the site's environment variables.

### Before go-live checklist
- [ ] `ASPNETCORE_ENVIRONMENT=Production` (no demo accounts, real error pages, https only)
- [ ] https certificate on the site
- [ ] `AllowedHosts`, `PublicUrl`, SMTP settings filled in; password as an environment variable
- [ ] first admin signed in and password changed; real users created; demo database **not** copied over
- [ ] a test order sent through all three routes (≤5,000; ≤50,000; >50,000), emails received
- [ ] **Admin › Backups → Back up now** works, and backups are copied off the server
- [ ] an uptime monitor on `/healthz`

## Later improvements
- **Database server:** for many users, move from SQLite to SQL Server: swap `UseSqlite` for `UseSqlServer` in `Program.cs` and change the connection string. The rules stay the same.
- **Company sign-in:** use your Microsoft 365 accounts (Microsoft Entra ID) instead of app passwords. The `Permissions` rules stay the same.
- **PDF copy:** save the printable copy as a PDF on approval, next to the text file.
- **Teams:** let several people share a role (e.g. two finance managers).
