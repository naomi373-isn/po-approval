# Login details, roles and permissions

## Demo accounts (development only)

These accounts are created automatically when you run the app with `dotnet run` (Development mode). On the sign-in page you can click a row to fill them in.

| Name | Email (sign-in) | Password | Role | Admin |
|---|---|---|---|---|
| Test Requester | requester@po.demo | `Requester#2026` | Requester | No |
| Second Requester | requester2@po.demo | `Requester2#2026` | Requester | No |
| Operations Manager | ops.manager@po.demo | `OpsManager#2026` | Department manager – Operations | No |
| IT Manager | it.manager@po.demo | `ItManager#2026` | Department manager – IT | No |
| Finance Manager | finance@po.demo | `Finance#2026` | Finance manager | No |
| Director | director@po.demo | `Director#2026` | Director | **Yes** (first admin) |

> These passwords are public. Never use them on a real system.

## On a real (live) system

When the app runs in any mode other than Development, **no demo accounts are created**. It creates one account:

- **admin@po.local**, with a random temporary password printed **once** in the server log when it first starts.
- That admin must choose their own password at first sign-in, then creates everyone else's accounts under **Admin › Users**.
- To start that way locally: `dotnet run --no-launch-profile` with the environment variable `ASPNETCORE_ENVIRONMENT=Production`.

There is no separate Finance department manager any more: the **finance manager** is the Finance department's manager, and never signs the same order twice.

## Who can do what

| What | Requester | Department manager | Finance manager | Director | Admin |
|---|---|---|---|---|---|
| Sign in, raise purchase orders, see own requests | ✓ | ✓ | ✓ | ✓ | ✓ |
| Edit a purchase order (only their own, only when it is sent back) | ✓ | ✓ | ✓ | ✓ | ✓ |
| See other people's purchase orders | – | Own department, once it reaches them | Once it reaches them | Once it reaches them | All (read only) |
| Approve or reject orders up to 5,000 | – | ✓ own department | ✓ Finance department | – | – |
| Approve or reject orders over 5,000 | – | – | ✓ | – | – |
| Approve or reject orders over 50,000, after finance | – | – | – | ✓ | – |
| Fix & resubmit, or withdraw, a rejected order | ✓ own | – | – | – | – |
| Admin section: users, all orders, audit log | – | – | – | ✓ (always) | ✓ |
| Create accounts, change roles, reset passwords | – | – | – | ✓ (always) | ✓ |
| Add people, **suspend** (e.g. on leave), **remove from the system**, restore | – | – | – | ✓ (always) | ✓ |
| **Form builder**: change the structure of the form, publish versions | – | – | – | ✓ (always) | ✓ |
| Make someone an admin, or remove admin rights | – | – | – | ✓ (always) | ✓ |

**Admin** is an extra right on top of a role. Any admin can give it to anyone else. The **Director always has admin rights**; they can't be taken away.

## Account status

| Status | Can sign in? | Shown in Users? | How to use it |
|---|---|---|---|
| **Active** | Yes | Yes | Normal |
| **Suspended** | No, the sign-in page says "suspended until …" | Yes, with an amber chip | Someone is on leave. A reason is required; a return date is optional. Nothing is lost. **Reactivate** when they are back. |
| **Removed** | No | Hidden (tick "show removed" to see them) | Someone has left. Their account is **not deleted**: their name stays on every order, history and audit entry. A reason is required. **Restore** brings them back. Their email can't be used for a new account. |

When someone is suspended or removed, they are signed out at once, they lose any admin rights (removed only), and their open tasks wait for the next person who holds that role. Nobody can suspend or remove themselves, and the last admin can't be suspended or removed.

## Sign-in rules

- **Wrong passwords:** after 5 wrong passwords in a row, the account is locked for 15 minutes. An admin can unlock it sooner.
- **Error message:** the message never says whether the email or the password was wrong.
- **Temporary passwords:** new accounts and reset passwords get a temporary password, shown to the admin **once**. The person must choose their own password at first sign-in, and can't open any other page until they do.
- **Password rules:** at least 10 characters, with a capital letter, a small letter, a number and a symbol.
- **Storage:** accounts are stored in the SQLite database (`App_Data/po.db`) by **ASP.NET Core Identity**. Passwords are stored only as Identity's salted, hashed values (PBKDF2), never as plain text.
- **Sessions:** a session lasts up to 8 hours. Identity checks the account's security stamp on every request: any change to an account (role, admin rights, password, suspension or removal) **signs that person out everywhere at once**.
- **Admin limits:** nobody can remove their own admin rights or suspend or remove themselves, and there is always at least one admin.
- **One holder per role:** each approving role has exactly one active holder. When it changes hands, open tasks move to the new holder. If nobody holds a role, the admin overview shows a warning.
- **Audit log:** sign-ins, failed sign-ins, lockouts, account changes, suspensions and removals, admin changes, form versions and purchase order actions are all recorded in **Admin › Audit log**.

> Only the two requester accounts can raise orders. The managers, finance manager and director only approve: they see their **Incoming** orders, and past orders in the **Repository**.
