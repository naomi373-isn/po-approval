"""Plays the whole purchase order process through the running app and checks every rule,
including trying to break them (approving with open errors, approving your own settings change, ...).

Run the app first (dotnet run), then: python test_flow.py http://localhost:5005
"""
import base64
import re, datetime
import struct
import sys
import zlib
import urllib.error
import urllib.parse
import urllib.request
import http.cookiejar

BASE = sys.argv[1] if len(sys.argv) > 1 else "http://localhost:5005"
NO_PROXY = urllib.request.ProxyHandler({})
failed = False


class Session:
    def __init__(self):
        self.jar = http.cookiejar.CookieJar()
        self.op = urllib.request.build_opener(NO_PROXY, urllib.request.HTTPCookieProcessor(self.jar))

    def get(self, path):
        try:
            with self.op.open(BASE + path) as r:
                return r.status, r.read().decode()
        except urllib.error.HTTPError as e:
            return e.code, e.read().decode()

    def post(self, path, fields, token_from=None):
        _, html = self.get(token_from or path)
        tok = re.search(r'name="__RequestVerificationToken" type="hidden" value="([^"]+)"', html).group(1)
        data = urllib.parse.urlencode(fields + [("__RequestVerificationToken", tok)]).encode()
        try:
            with self.op.open(urllib.request.Request(BASE + path, data=data)) as r:
                return r.geturl(), r.read().decode()
        except urllib.error.HTTPError as e:
            return path, e.read().decode()


ACCOUNTS = {
    "requester": ("requester@po.demo", "Requester#2026"),
    "requester2": ("requester2@po.demo", "Requester2#2026"),
    "ops": ("ops.manager@po.demo", "OpsManager#2026"),
    "it": ("it.manager@po.demo", "ItManager#2026"),
    "fin": ("finance@po.demo", "Finance#2026"),
    "director": ("director@po.demo", "Director#2026"),
}


def sign_in(email, password):
    s = Session()
    url, html = s.post("/Login", [("Email", email), ("Password", password)])
    return s, url, html


def as_user(key):
    s, url, _ = sign_in(*ACCOUNTS[key])
    assert "/Login" not in url, f"could not sign in as {key}"
    return s


def check(cond, msg):
    global failed
    print(("PASS " if cond else "FAIL ") + msg)
    failed |= not cond


def png_data_url():
    """A tiny valid PNG, standing in for a drawn signature."""
    def chunk(t, d):
        return struct.pack(">I", len(d)) + t + d + struct.pack(">I", zlib.crc32(t + d) & 0xffffffff)
    raw = b"\x00" + b"\x00\x00\x00" * 4
    png = b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", 4, 1, 8, 2, 0, 0, 0)) + chunk(b"IDAT", zlib.compress(raw)) + chunk(b"IEND", b"")
    return "data:image/png;base64," + base64.b64encode(png).decode()


SIG = png_data_url()


def U(t):
    import html as _h
    return _h.unescape(t)


def stage_of(s, po):
    _, html = s.get(f"/Orders/{po}")
    return re.search(r'class="pill pill-(?!alert|count)(\w+)">([^<]+)<', html).groups()


def can_see(s, po):
    status, html = s.get(f"/Orders/{po}")
    return status == 200 and "Not available to you" not in html


def in_inbox(s, number):
    return number in s.get("/Orders?f=all")[1]


def waiting_for(s, number):
    return f">{number}<" in s.get("/Orders?f=action")[1]


def review(s, po, action, checks=None, notes=None, comment=None, sign=True):
    fields = [("action", action)]
    fields += [(f"checks[{k}]", v) for k, v in (checks or {}).items()]
    fields += [(f"notes[{k}]", v) for k, v in (notes or {}).items()]
    if comment:
        fields.append(("comment", comment))
    if sign:
        fields.append(("signature", SIG))
    _, html = s.post(f"/Orders/{po}?handler=Review", fields, token_from=f"/Orders/{po}")
    return U(html)


def open_issue_ids(s, po):
    _, html = s.get(f"/Orders/{po}")
    return list(dict.fromkeys(int(x) for x in re.findall(r'name="checks\[(\d+)\]"', html)))   # two radios per correction


req, req2, ops, it, fin, director = (as_user(k) for k in ["requester", "requester2", "ops", "it", "fin", "director"])


def order(dept, supplier, qty, price, date="2027-01-15", currency="ZAR", name="Naomi Koyana", sign=True, lines=None):
    fields = [
        ("Input.RequesterName", name), ("Input.RequesterEmail", "naomi@example.co.za"),
        ("Input.SupplierName", supplier), ("Input.Department", dept), ("Input.NeededBy", date), ("Input.Currency", currency),
    ]
    for i, (desc, q, p) in enumerate(lines or [("Item", qty, price)]):
        fields += [(f"Input.Lines[{i}].Description", desc), (f"Input.Lines[{i}].Quantity", str(q)), (f"Input.Lines[{i}].UnitAmount", str(p))]
    if sign:
        fields.append(("Input.Signature", SIG))
    return fields


def submit(fields, path="/Requests/Edit", who=None):
    url, html = (who or req).post(path, fields)
    m = re.search(r"/Orders/(\d+)", url)
    return (int(m.group(1)) if m else None), U(html)


def correct(po, fields, note=None):
    url, html = req.post(f"/Requests/Edit/{po}", fields + ([("Input.Comment", note)] if note else []))
    return U(html)


print("--- Sign in ---")
anon = Session()
url = anon.op.open(BASE + "/Orders").geturl()
check("/Login" in url, "not signed in -> sent to the sign-in page")
check("/Login" in anon.op.open(BASE + "/Admin").geturl(), "not signed in -> Admin also goes to sign-in")
_, url, html = sign_in("requester@po.demo", "wrong-password")
check("/Login" in url and "email or password is not correct" in html, "wrong password is refused with a neutral message")
_, url, html = sign_in("nobody@po.demo", "Whatever#2026")
check("email or password is not correct" in html, "unknown email gets the same neutral message")
for _ in range(4):
    sign_in("requester2@po.demo", "bad")
_, url, html = sign_in("requester2@po.demo", "bad")
check("locked" in html, "5 wrong passwords lock the account")
_, url, html = sign_in(*ACCOUNTS["requester2"])
check("locked" in html and "/Login" in url, "locked account can't sign in even with the right password")
r2_id = [m for m in re.findall(r'<strong>Second Requester</strong>.*?/Admin/User/(\d+)', director.get("/Admin/Users")[1], re.S)][0]
director.post(f"/Admin/User/{r2_id}?handler=Unlock", [], token_from=f"/Admin/User/{r2_id}")
req2 = as_user("requester2")
check("Purchase orders" in req2.get("/Orders")[1], "admin unlocks it -> can sign in again")

print("--- Access by role ---")
status, _ = req.get("/Admin")
check(status == 403, "requester can't open Admin")
status, _ = ops.get("/Admin/Users")
check(status == 403, "department manager can't open Admin")
status, _ = director.get("/Admin")
check(status == 200, "director (admin) opens Admin")
_, html = req.get("/Orders")
check('href="/Admin"' not in html and 'href="/Settings"' not in html and "Settings" not in html.split("<main")[0], "requester's menu has no Settings or Admin")

print("--- Requester form ---")
_, html = req.get("/Requests/Edit")
check(html.count('class="item-row"') == 1, "new form starts with one line item")
check('data-confirm=' in html, "submitting asks 'Are you sure?'")
today = __import__("datetime").date.today().isoformat()
check(f'value="{today}"' in html and html.index(">Date<") < html.index(">Department<") < html.index(">Supplier<") < html.index("items-head") < html.index(">Sign-off<"),
      "order: date (today), department, supplier, items; sign-off at the bottom")
check('list="supplier-list"' in html and '<option value="Build It">' in html, "supplier has suggestions (still free text)")
check('value="Test Requester"' in html, "name is filled in from the account")
check('data-sigfield' in html and 'name="Input.Signature"' in html, "requester signs in the signature popup")
check('inputmode="numeric"' in html and 'inputmode="decimal"' in html, "quantity and price accept numbers only")
_, html = submit(order("IT", "Old Co", 1, 100, date="2020-01-01"))
check("be in the past" in html, "a past date is refused")
_, html = submit([x for x in order("IT", "X", 1, 100) if x[0] != "Input.RequesterName"])
check("Fill in “Name”" in html, "missing name is refused")
_, html = submit([x if x[0] != "Input.Currency" else ("Input.Currency", "XXX") for x in order("IT", "X", 1, 100)])
check("Choose a currency" in html, "unknown currency is refused")
pid, html = submit(order("IT", "X", 1, 100, sign=False))
check(pid is None and "Sign the form" in html, "no signature -> refused")
pid, html = submit([x if x[0] != "Input.Signature" else ("Input.Signature", "data:image/png;base64,bm90IGEgcG5n") for x in order("IT", "X", 1, 100)])
check(pid is None and "Sign the form" in html, "a fake signature (not a picture) is refused")
pid, html = submit(order("IT", "X", 1, "10.505"))
check(pid is None and "two decimals" in html, "a price with 3 decimals is refused")
pid, html = submit(order("IT", "X", "abc", "10"))
check(pid is None and "quantity and a unit price above zero" in html, "letters in a number box are refused")

print("--- Totals with VAT ---")
po_tot, _ = submit(order("Operations", "Build It", 0, 0, lines=[("Laptop", 3, "13000.00"), ("Charger", 3, "1430.00")]))
_, v = fin.get(f"/Orders/{po_tot}")
check("ZAR 49,783.50" in v, "the final amount (incl. 15% VAT) is worked out: 49,783.50")
check("Excl. VAT" in v and "Incl. VAT" in v, "each line and the order show excl. and incl. VAT")
check("6,493.50" not in v, "the VAT amount itself is not shown")
_, f = req.get("/Requests/Edit")
check('id="t-ex"' in f and 'id="t-in"' in f and 'class="fw-foot"' in f, "the form shows excl./incl. VAT totals and Submit at the bottom")
check(req.get("/Settings")[0] == 404, "there is no separate currency Settings page")

print("--- Up to 5,000: the department manager ---")
po, _ = submit(order("Operations", "Office National", 2, "1000"))   # 2,300
number = f"PO-{po:04d}"
check(stage_of(req, po)[0] == "ManagerReview" and waiting_for(ops, number), "2,300 -> Operations manager ('To do')")
for name, s in [("IT", it), ("Finance manager", fin)]:
    check(not can_see(s, po) and not in_inbox(s, number), f"{name} cannot see it")
check(not can_see(req2, po), "another requester cannot see it")
_, html = director.get(f"/Orders/{po}")
check("Admin view" in html and 'id="action-form"' not in html, "director (admin) can look, read only")
html = review(director, po, "Approve")
check("not assigned to you" in html, "admin cannot act on someone else's task")
html = review(ops, po, "Approve", sign=False)
check("Sign to approve" in html and stage_of(req, po)[0] == "ManagerReview", "approve without a signature is refused")
review(ops, po, "Approve")
check(stage_of(req, po)[0] == "Approved", "manager approves -> Approved")
_, v = req.get(f"/Orders/{po}")
check("Operations Manager" in v and v.count('class="sig-img"') >= 2, "sign-off shows requester and manager signatures")
_, p = req.get(f"/Requests/Print/{po}")
check("Sign-off" in p and "Operations Manager" in p, "printable copy shows who approved, and when")
check(req2.get(f"/Requests/Print/{po}")[0] == 403, "another requester can't print it")

print("--- 5,001 to 50,000: the finance manager only ---")
po3, _ = submit(order("Operations", "Makro Business", 1, "20000"))   # 23,000
check(stage_of(req, po3)[0] == "FinanceReview" and waiting_for(fin, f"PO-{po3:04d}"), "23,000 -> straight to the finance manager")
check(not can_see(ops, po3), "the department manager is not in this route")
review(fin, po3, "Approve")
check(stage_of(req, po3)[0] == "Approved", "finance approves -> Approved")

status, _ = director.get("/Admin/Emails"); check(status == 200, "Admin › Emails opens")
status, _ = director.get("/Admin/Backups"); check(status == 200, "Admin › Backups opens")
print("--- Over 50,000: finance, then the director ---")
po4, _ = submit(order("IT", "Server Co", 1, "80000"))   # 92,000
check(stage_of(req, po4)[0] == "FinanceReview" and not waiting_for(director, f"PO-{po4:04d}"), "92,000 -> finance first, not the director yet")
review(fin, po4, "Approve")
check(stage_of(req, po4)[0] == "DirectorReview" and waiting_for(director, f"PO-{po4:04d}"), "finance approves -> the director")
_, dview = director.get(f"/Orders/{po4}")
signoff = dview[dview.index('class="signoff"'):dview.index('data-panel="history"')]
check("Finance Manager" not in signoff and "Finance manager</li>" not in dview, "approval privacy: the director doesn't see the finance approval on the order")
check("Finance Manager" in dview[dview.index('data-panel="history"'):], "approval privacy: the finance approval is in the History tab")
_, rview = req.get(f"/Orders/{po4}")
check("Finance Manager" in rview[rview.index('class="signoff"'):rview.index('data-panel="history"')], "the requester still sees the finance approval")
_, pview = director.get(f"/Requests/Print/{po4}")
check("Finance Manager" not in pview[pview.index('class="signs"'):pview.index('<h2>History')], "approval privacy: not on the print copy either")
review(director, po4, "Approve")
check(stage_of(req, po4)[0] == "Approved", "director approves -> Approved")
_, dview = director.get(f"/Orders/{po4}")
check("Finance Manager" in dview[dview.index('class="signoff"'):dview.index('data-panel="history"')], "once approved, the full sign-off is shown")
_, v = req.get(f"/Orders/{po4}")
check("Finance Manager" in v and "Director" in v, "both signatures are on the order")

print("--- Reject returns to the requester ---")
po2, _ = submit(order("IT", "Incredible Connection", 3, "1000"))   # 3,450 -> IT manager
html = review(it, po2, "Reject", comment="No reason box any more", sign=False)
check("Mark at least one field" in html, "reject needs at least one marked field with a comment")
html = review(it, po2, "Reject", notes={"Supplier": " "}, comment="x", sign=False)
check("Add a note to each flagged part" in html, "a flag without a note is refused")
html = review(it, po2, "Approve", notes={"Supplier": "Wrong branch"})
check("Can’t approve with flagged parts" in html, "approve WITH a flagged part is refused")
review(it, po2, "Reject", notes={"Supplier": "Use the Sandton branch", "LineItems": "Quote says 2 units"}, comment="Match the quote", sign=False)
check(stage_of(req, po2)[0] == "ReturnedToRequester", "rejected -> back to the requester")
_, mails = req.get("/Outbox")
check("Use the Sandton branch" in mails and "returned for changes" in mails, "the requester is emailed what must change")
_, v = req.get(f"/Orders/{po2}")
check("Make changes &amp; resubmit" in v and "Withdraw order" in v, "requester can make changes & resubmit, or withdraw")
_, edit = req.get(f"/Requests/Edit/{po2}")
check(edit.count("fgroup flagged") == 2 and "Use the Sandton branch" in edit, "requester sees the 2 flagged parts")
check("/Orders/" in it.op.open(BASE + f"/Requests/Edit/{po2}").geturl(), "only the requester can edit")
html = correct(po2, order("IT", "Incredible Connection", 3, "1000"))
check("Nothing changed" in html, "resubmitting unchanged (no note) is refused")
html = correct(po2, order("IT", "Incredible Connection Sandton", 3, "1000", sign=False))
check("Sign the form" in html, "resubmitting needs a new signature")
correct(po2, order("IT", "Incredible Connection Sandton", 3, "1000"), note="Branch fixed; quote is 3")
check(stage_of(req, po2)[0] == "ManagerReview", "resubmitted -> back to the IT manager who rejected it")
_, v = it.get(f"/Orders/{po2}")
check("Changed by" in v and "Incredible Connection Sandton" in v and "quote is 3" in v, "the approver sees the changes and the note")
ids = open_issue_ids(it, po2)
check(len(ids) == 2, "the approver checks the 2 corrections")
html = review(it, po2, "Approve")
check("Check every correction first" in html, "can't approve before checking the corrections")
html = review(it, po2, "Approve", checks={ids[0]: "fixed", ids[1]: "stillwrong"})
check("Can’t approve" in html, "can't approve while a correction is 'still wrong'")
review(it, po2, "Approve", checks={ids[0]: "fixed", ids[1]: "fixed"})
check(stage_of(req, po2)[0] == "Approved", "all fixed -> approved")
_, hist = req.get(f"/Orders/{po2}")
check("Returned for changes" in hist and "Resubmitted" in hist and "Correct" in hist, "the history keeps the whole trail")

print("--- Reject at the director: back to the requester, then back to the director ---")
po9, _ = submit(order("Operations", "Big Co", 1, "60000"))   # 69,000
review(fin, po9, "Approve")
review(director, po9, "Reject", notes={"Supplier": "Full company name"}, comment="Name", sign=False)
check(stage_of(req, po9)[0] == "ReturnedToRequester", "director rejects -> requester")
correct(po9, order("Operations", "Big Co (Pty) Ltd", 1, "60000"))
check(stage_of(req, po9)[0] == "DirectorReview", "name fixed -> straight back to the director (finance approval still counts)")
review(director, po9, "Approve", checks={i: "fixed" for i in open_issue_ids(director, po9)})
check(stage_of(req, po9)[0] == "Approved", "director approves -> Approved")

print("--- Amount changed: the route starts again ---")
po10, _ = submit(order("Operations", "Big Co", 1, "60000"))
review(fin, po10, "Approve")
review(director, po10, "Reject", notes={"LineItems": "Too much"}, comment="Over budget", sign=False)
correct(po10, order("Operations", "Big Co", 1, "3000"))   # 3,450
check(stage_of(req, po10)[0] == "ManagerReview", "now 3,450 -> the route restarts at the Operations manager")
_, v = ops.get(f"/Orders/{po10}")
check("approvals restarted" in v, "the approver sees that approvals restarted")

print("--- Finance department ---")
po5, _ = submit(order("Finance", "Waltons", 1, "2000"))
check(waiting_for(fin, f"PO-{po5:04d}"), "a small Finance order goes to the finance manager (its manager)")
review(fin, po5, "Approve")
check(stage_of(req, po5)[0] == "Approved", "approved")

print("--- Withdraw ---")
po6r, _ = submit(order("Operations", "Gadget Co", 1, "100"))
review(ops, po6r, "Reject", notes={"LineItems": "Not in the budget"}, sign=False)
_, html = req2.post(f"/Orders/{po6r}?handler=Withdraw", [], token_from="/Orders")
check(stage_of(req, po6r)[0] == "ReturnedToRequester", "nobody else can withdraw it")
req.post(f"/Orders/{po6r}?handler=Withdraw", [], token_from=f"/Orders/{po6r}")
check(stage_of(req, po6r)[0] == "Withdrawn", "the requester withdraws it -> closed")
check("/Orders/" in req.op.open(BASE + f"/Requests/Edit/{po6r}").geturl(), "a withdrawn order can't be edited")

print("--- Limits (incl. VAT) ---")
po7, _ = submit(order("Operations", "Edge Co", 1, "4347.82"))   # 4,999.99
check(stage_of(req, po7)[0] == "ManagerReview", "4,999.99 incl. VAT -> manager")
po8, _ = submit(order("Operations", "Edge Co", 1, "4347.84"))   # 5,000.02
check(stage_of(req, po8)[0] == "FinanceReview", "5,000.02 incl. VAT -> finance")
po11, _ = submit(order("Operations", "Edge Co", 1, "43478.26"))   # 50,000.00
review(fin, po11, "Approve")
check(stage_of(req, po11)[0] == "Approved", "50,000.00 incl. VAT -> finance only")

print("--- One screen: list, filters, detail ---")
_, html = req.get("/Orders?f=approved")
check(f">PO-{po:04d}<" in html and f">PO-{po8:04d}<" not in html, "'Approved' filter")
_, html = req.get("/Orders?f=returned")
check(f">PO-{po6r:04d}<" not in html, "'Returned' filter leaves out withdrawn orders")
_, html = req.get("/Orders?f=all&q=Server")
check(f">PO-{po4:04d}<" in html and f">PO-{po:04d}<" not in html, "search by supplier")
_, html = req.get(f"/Orders/{po8}")
check('class="o-row' in html and 'class="dh"' in html and "Same supplier" in html and 'class="stepper"' in html, "list, detail, stepper and related orders on one screen")
_, html = ops.get("/Orders?f=action")
check(f">PO-{po7:04d}<" in html and f">PO-{po:04d}<" not in html, "'To do' shows only the manager's tasks")
_, html = req.get("/Requests/Edit")
check('<option value="Big Co (Pty) Ltd">' in html, "a new supplier is suggested next time")

print("--- Only requesters raise orders; approvers see only incoming ---")
for name, s in (("operations manager", ops), ("finance manager", fin), ("director", director)):
    _, html = s.get("/Requests/Edit")
    check("Only requesters can raise purchase orders" in html and 'id="po-form"' not in html, f"the {name} cannot open the new order form")
    check('class="sn-cta' not in html, f"the {name} has no New order button")
    pid, html = submit(order("IT", "Not allowed", 1, "100"), who=s)
    check(pid is None, f"the {name} cannot submit an order (server refuses)")
_, html = req.get("/Orders")
check('class="sn-cta' in html and "My orders" in html, "the requester has New order and 'My orders'")
_, html = director.get("/Orders?f=all")
check("Incoming" in html and f">PO-{po4:04d}<" not in html, "the director's list holds only incoming orders (not the approved one)")
check(can_see(director, po4), "...but the director can still open it (from the Repository / History)")
_, html = director.get("/Repository?folder=Approved")
check(f"PO-{po4:04d}" in html, "approved orders are in the Repository")
_, html = ops.get("/Orders?f=returned")
check(all(f">{n}<" not in html for n in re.findall(r"PO-\d{4}", req.get("/Orders?f=returned")[1])), "returned orders are not in an approver's list")

print("--- Business rules ---")
# 1. A double click / refresh does not raise the same order twice
pA, _ = submit(order("IT", "Twin Co", 1, "777"))
pB, html = submit(order("IT", "Twin Co", 1, "777"))
check(pA and pB is None and "already submitted a moment ago" in html, "a double submit is refused (no duplicate order)")

# 2. Duplicate check: same supplier and amount from another requester is flagged to the approver
pD, _ = submit(order("Operations", "Dupe Co", 1, "3000"))
pD2, _ = submit(order("Operations", "Dupe Co", 1, "3000"), who=req2)
_, v = ops.get(f"/Orders/{pD2}")
check("Possible duplicate" in v and f"PO-{pD:04d}" in v, "a possible duplicate is flagged to the approver, with a link")

# 3. Split order: two orders to one supplier that together pass a limit
pS1, _ = submit(order("Operations", "Split Co", 1, "3000"))
pS2, _ = submit(order("Operations", "Split Co", 1, "2500"))
_, v = ops.get(f"/Orders/{pS2}")
check("Possible split order" in v and f"PO-{pS1:04d}" in v, "a possible split order (3,450 + 2,875 > 5,000) is flagged")
check("this year" in v, "the approver sees what was spent with this supplier this year")
_, v = req.get(f"/Orders/{pS2}")
check("Possible split order" not in v, "the requester doesn't see the approver's checks")

# 4. Withdraw while waiting (reason required, the approver is told)
url, html = req.post(f"/Orders/{pS1}?handler=Withdraw", [("reason", "")])
check(stage_of(req, pS1)[0] != "Withdrawn", "withdrawing a waiting order needs a reason")
req.post(f"/Orders/{pS1}?handler=Withdraw", [("reason", "Bought elsewhere")])
check(stage_of(req, pS1)[0] == "Withdrawn", "the requester can withdraw an order that is still waiting")
_, mails = ops.get("/Outbox")
check("withdrawn, no action needed" in mails and "Bought elsewhere" in mails, "the approver is emailed that it was withdrawn, with the reason")

# 5. Optional note when approving, in the History and the approval email
review(ops, pS2, "Approve", comment="Deliver to the back entrance")
_, v = req.get(f"/Orders/{pS2}")
check("Deliver to the back entrance" in v, "the approval note is in the History")
_, mails = req.get("/Outbox")
check("Notes from the approvers" in mails and "Deliver to the back entrance" in mails, "...and in the approval email")

# 6. Away: approvals go to a stand-in, never to someone who already approved this version
_, acc = director.get("/Account")
ids = dict((n, i) for i, n in re.findall(r'<option value="(\d+)">([^<·]+?) ·', acc))
ops_id, fin_id = ids.get("Operations Manager"), ids.get("Finance Manager")
check(ops_id and fin_id, "My account lists the approvers to choose from")
tomorrow = (datetime.date.today() + datetime.timedelta(days=3)).isoformat()
director.post("/Account/Away", [("until", tomorrow), ("delegateId", fin_id)], token_from="/Account")
pW, _ = submit(order("IT", "Away Co", 1, "60000"))
review(fin, pW, "Approve")
check(stage_of(req, pW)[0] == "DirectorReview" and not waiting_for(fin, f"PO-{pW:04d}"), "a stand-in who already approved this order does not get the director's step (no self-approval)")
director.post("/Account/Away", [("back", "true")], token_from="/Account")
director.post("/Account/Away", [("until", tomorrow), ("delegateId", ops_id)], token_from="/Account")
check(waiting_for(ops, f"PO-{pW:04d}") and not waiting_for(director, f"PO-{pW:04d}"), "while the director is away, the waiting order moves to the stand-in")
review(ops, pW, "Approve")
_, v = req.get(f"/Orders/{pW}")
check(stage_of(req, pW)[0] == "Approved" and "on behalf of Director" in v, "the stand-in approves 'on behalf of' the director")
director.post("/Account/Away", [("back", "true")], token_from="/Account")
_, acc = director.get("/Account")
check("At work" in acc, "'I'm back now' ends the away period")
_, html = req.post("/Account/Away", [("until", tomorrow), ("delegateId", ops_id)], token_from="/Account")
check("Only approvers" in html, "requesters can't hand over approvals")

# 7. CSV export, safe for Excel
pX, _ = submit(order("IT", "=SUM(1+1)", 1, "100"))
_, csv = director.get("/Repository?handler=Export&folder=Awaiting%20response")
check(csv.lstrip("\ufeff").startswith("PO,Supplier,Department") and f"PO-{pX:04d}" in csv, "the Repository downloads as CSV")
check("\"'=SUM(1+1)\"" in csv, "a value that looks like a formula is neutralised in the CSV")

# 8. Admin figures, print stamp, tab count, search shortcut, oldest first
_, v = director.get("/Admin")
check("Days to approve" in v and "Overdue" in v and "Approved this month" in v, "Admin shows approval figures")
_, v = req.get(f"/Requests/Print/{pX}")
check("IN APPROVAL · NOT YET VALID" in U(v), "the print copy is stamped while it is still in approval")
_, v = req.get(f"/Requests/Print/{pS2}")
check("APPROVED ·" in U(v), "...and stamped APPROVED once approved")
_, v = it.get("/Orders")
check(re.search(r"<title>\(\d+\) ", v) and 'data-hotkey="/"' in v, "the tab title shows the waiting count; '/' jumps to search")
nums = [int(n) for n in re.findall(r'<span class="o-num">PO-(\d{4})</span>', v)]
check(nums == sorted(nums), "incoming orders are listed oldest first")

print("--- Admin: accounts ---")
_, html = director.post("/Admin/Users?handler=Create", [("name", "Thandi Mokoena"), ("email", "thandi@po.demo"), ("role", "Requester")], token_from="/Admin/Users")
temp = re.search(r'id="temp-code">([^<]+)<', html).group(1)
check(len(temp) == 12, "admin creates an account and sees a temporary password once")
_, html = director.get("/Admin/Users")
check(temp not in html, "the temporary password is not shown again")
thandi, url, _ = sign_in("thandi@po.demo", temp)
check("/Account/ChangePassword" in url, "new account must choose its own password first")
check("/Account/ChangePassword" in thandi.op.open(BASE + "/Orders").geturl(), "every page sends them to 'choose your password' until they do")
_, html = thandi.post("/Account/ChangePassword", [("current", temp), ("next", "weak"), ("confirm", "weak")])
check("at least 10 characters" in html, "weak password is refused")
thandi.post("/Account/ChangePassword", [("current", temp), ("next", "Thandi#Strong26"), ("confirm", "Thandi#Strong26")])
check("/Orders" in thandi.op.open(BASE + "/Orders").geturl(), "after choosing a strong password, they get in")
_, html = director.post("/Admin/Users?handler=Create", [("name", "Second Finance"), ("email", "fin2@po.demo"), ("role", "FinanceManager")], token_from="/Admin/Users")
check("already the finance manager" in html, "a second active finance manager is refused (one owner per role)")

users_html = director.get("/Admin/Users")[1]
uid = lambda name: re.search(rf'<strong>{name}</strong>.*?/Admin/User/(\d+)', users_html, re.S).group(1)
fin_id, dir_id, it_id, thandi_id = uid("Finance Manager"), uid("Director"), uid("IT Manager"), uid("Thandi Mokoena")
director.post(f"/Admin/User/{fin_id}?handler=Admin", [("makeAdmin", "true")], token_from=f"/Admin/User/{fin_id}")
check(as_user("fin").get("/Admin")[0] == 200, "director makes finance an admin -> finance opens Admin")
_, html = director.post(f"/Admin/User/{dir_id}?handler=Admin", [("makeAdmin", "false")], token_from=f"/Admin/User/{dir_id}")
check("remove your own admin rights" in html.replace("&#x2019;", "’"), "an admin can't remove their own admin rights")
_, html = director.post(f"/Admin/User/{dir_id}?handler=Status", [("status", "Suspended"), ("reason", "test")], token_from=f"/Admin/User/{dir_id}")
check("suspend or remove your own account" in html.replace("&#x2019;", "’"), "an admin can't suspend themselves")
director.post(f"/Admin/User/{fin_id}?handler=Admin", [("makeAdmin", "false")], token_from=f"/Admin/User/{fin_id}")
check(fin.get("/Admin")[0] in (302, 403) or "/Login" in fin.op.open(BASE + "/Orders").geturl(), "admin change signs the person out")
fin = as_user("fin")
check(fin.get("/Admin")[0] == 403, "admin removed -> no more Admin access")

# deactivating the IT manager: open IT task loses its owner, then moves to the new IT manager
po6, _ = submit(order("IT", "Cable Co", 2, "100"))
_, html = director.post(f"/Admin/User/{it_id}?handler=Status", [("status", "Suspended"), ("reason", "")], token_from=f"/Admin/User/{it_id}")
check("Give a reason" in html, "suspending needs a reason")
_, html = director.post(f"/Admin/User/{it_id}?handler=Status", [("status", "Suspended"), ("reason", "On leave"), ("until", "2020-01-01")], token_from=f"/Admin/User/{it_id}")
check("must be in the future" in html, "the return date must be in the future")
director.post(f"/Admin/User/{it_id}?handler=Status", [("status", "Suspended"), ("reason", "On leave"), ("until", "2099-02-01")], token_from=f"/Admin/User/{it_id}")
check("/Login" in it.op.open(BASE + "/Orders").geturl(), "suspended user is signed out at once")
_, _, html = sign_in(*ACCOUNTS["it"])
check("suspended until 1 Feb 2099" in html, "suspended user can't sign in and is told until when")
check("Suspended" in director.get("/Admin/Users")[1], "people list shows 'Suspended'")
check("Needs attention" in director.get("/Admin")[1], "admin dashboard warns that the IT task has no owner")
director.post(f"/Admin/User/{thandi_id}?handler=Role", [("role", "DepartmentManager"), ("department", "IT")], token_from=f"/Admin/User/{thandi_id}")
thandi, _, _ = sign_in("thandi@po.demo", "Thandi#Strong26")
check(in_inbox(thandi, f"PO-{po6:04d}"), "new IT manager gets the waiting IT task")
# reactivating while someone else holds the role is refused (one owner per role)
_, html = director.post(f"/Admin/User/{it_id}?handler=Status", [("status", "Active")], token_from=f"/Admin/User/{it_id}")
check("already the" in html, "can't reactivate into a role someone else now holds")
# remove (not delete) someone: hidden from the list, history kept, email can't be reused, can be restored
_, html = director.post(f"/Admin/User/{r2_id}?handler=Status", [("status", "Removed"), ("reason", "Left the company")], token_from=f"/Admin/User/{r2_id}")
check("Removed from the system" in html, "director removes a person from the system")
check("requester2@po.demo" not in director.get("/Admin/Users")[1], "removed people are hidden from the list")
check("requester2@po.demo" in director.get("/Admin/Users?removed=true")[1], "...but shown with 'show removed'")
_, _, html = sign_in(*ACCOUNTS["requester2"])
check("no longer part of the system" in html, "removed person can't sign in")
_, html = director.post("/Admin/Users?handler=Create", [("name", "Again"), ("email", "requester2@po.demo"), ("role", "Requester")], token_from="/Admin/Users")
check("Restore that account" in html, "a removed person's email can't be reused for a new account")
director.post(f"/Admin/User/{r2_id}?handler=Status", [("status", "Active")], token_from=f"/Admin/User/{r2_id}")
_, url, _ = sign_in(*ACCOUNTS["requester2"])
check("/Login" not in url, "a restored person can sign in again")
check(fin.get(f"/Admin/User/{dir_id}")[0] == 403, "a non-admin can't open the page to suspend or remove anyone")

print("--- Form builder ---")
import json, copy, html as _h
U = lambda t: _h.unescape(t)
check(req.get("/Admin/Form")[0] == 403 and ops.get("/Admin/Form")[0] == 403, "requesters and managers can't open the form builder")
_, html = director.get("/Admin/Form")
check(all(x in html for x in ['"Order"', '"Date"', '"Supplier"', '"Items"', '"Sign-off"', '"Signature"']), "builder starts from the exact current form")
F = lambda key, label, typ, **kw: {"key": key, "label": label, "type": typ, "required": kw.get("required", True), "options": kw.get("options", []), "help": kw.get("help")}
base = {"sections": [
    {"key": "request", "title": "Order", "fields": [F("Date", "Date", "DateNeeded"), F("Department", "Department", "Department"), F("Supplier", "Supplier", "Supplier")]},
    {"key": "items", "title": "Items", "fields": [F("Currency", "Currency", "Currency", options=["ZAR", "USD", "EUR", "GBP", "BWP", "NAD"]), F("LineItems", "Items", "LineItems")]},
    {"key": "signoff", "title": "Sign-off", "fields": [F("RequesterName", "Name", "RequesterName"), F("RequesterEmail", "Email", "RequesterEmail"), F("Signature", "Signature", "RequesterSignature")]}]}
def save(schema, handler="Save", note=None):
    fields = [("schema", json.dumps(schema))] + ([("note", note)] if note is not None else [])
    _, h = director.post(f"/Admin/Form?handler={handler}", fields, token_from="/Admin/Form")
    return U(h)

bad = copy.deepcopy(base); bad["sections"][0]["fields"] = [f for f in bad["sections"][0]["fields"] if f["key"] != "Department"]
check("“Department” can’t be removed" in save(bad), "removing Department is refused (the routing needs it)")
bad = copy.deepcopy(base); bad["sections"][1]["fields"] = []
check("can’t be removed" in save(bad), "removing Currency / Line items is refused")
bad = copy.deepcopy(base); bad["sections"][2]["fields"] = bad["sections"][2]["fields"][:2]
check("“Signature” can’t be removed" in save(bad), "removing the requester's signature is refused")
bad = copy.deepcopy(base); bad["sections"].append({"key": "x", "title": "Extra", "fields": [F("urgency", "Urgency", "Radio", options=["Only one"])]})
check("needs at least 2 options" in save(bad), "a choice field with 1 option is refused")
bad = copy.deepcopy(base); bad["sections"].append({"key": "x", "title": "Extra", "fields": [F("Supplier", "Sneaky", "Text")]})
check("id" in save(bad) and "Draft saved" not in save(bad), "a custom field can't take a built-in field's id")

new = copy.deepcopy(base)
new["sections"][0]["fields"][2]["label"] = "Vendor name"                    # rename
new["sections"][2]["title"] = "About you"
new["sections"].insert(2, {"key": "why", "title": "Why we need it", "description": "Added by the director", "fields": [
    F("urgency", "Urgency", "Radio", options=["Normal", "Urgent"]),
    F("docs", "Documents attached", "Checkboxes", options=["Quote", "Spec sheet", "Contract"]),
    F("reason", "Reason for purchase", "MultiLine"),
    F("project", "Project code", "Text", required=False)]})
bad = copy.deepcopy(base); bad["sections"][1]["fields"][0]["options"] = ["rand"]
check("3-letter codes" in save(bad), "currency options must be 3-letter codes")
new["sections"][1]["fields"][0]["options"] = ["ZAR", "USD", "KES"]                 # currencies are edited in the form
check("Draft saved" in save(new), "valid draft is saved")
check("Vendor name" not in req.get("/Requests/Edit")[1], "a draft is not live: requesters still see the old form")
check("short note" in save(new, "Publish", note=""), "publishing needs a note")
check("Version 2 is now live" in save(new, "Publish", note="Renamed supplier, added Why section"), "director publishes version 2")
form_html = U(req.get("/Requests/Edit")[1])
check(all(x in form_html for x in ["Vendor name", "About you", "Why we need it", "Urgency", "Documents attached", 'name="answers[reason]"', "Project code · optional"]), "requester sees the new form (renamed + new fields)")
check(">Supplier<" not in form_html, "old name is gone from new requests")
check('value="KES"' in form_html and 'value="GBP"' not in form_html, "currencies come from the form (KES added, GBP removed)")

base_order = order("Operations", "Paper Co", 2, "50")
pid, h = submit(base_order)
check(pid is None and "Fill in “Urgency”" in U(h) and "Fill in “Reason for purchase”" in U(h), "new required fields must be answered")
pid, h = submit(base_order + [("answers[urgency]", "Panic")])
check(pid is None and "Choose one option for “Urgency”" in U(h), "an answer that isn't an option is refused")
pid, h = submit(base_order + [("answers[urgency]", "Urgent"), ("answers[docs]", "Quote"), ("answers[docs]", "Contract"), ("answers[reason]", "Printer is out of paper")])
check(pid is not None, "order with the new fields is submitted")
_, v = ops.get(f"/Orders/{pid}")
check(all(x in v for x in ["Vendor name", "Urgent", "Contract", "Printer is out of paper"]), "reviewer sees the answers under the new labels")
html = review(ops, pid, "Reject", notes={"urgency": "This is not urgent"}, comment="Urgency", sign=False)
check(stage_of(req, pid)[0] == "ReturnedToRequester", "a reviewer can mark an error on a new field")
_, edit = req.get(f"/Requests/Edit/{pid}")
check("This is not urgent" in edit and edit.count("fgroup flagged") == 1, "requester sees the error next to the new field")
_, old = director.get(f"/Orders/{po6}")
check(">Supplier<" in old and "Vendor name" not in old, "an older order still shows its own form version")

check("Version 1 loaded" in U(director.post("/Admin/Form?handler=Restore", [("version", "1")], token_from="/Admin/Form")[1]), "an old version can be loaded into the draft")
check("Vendor name" in req.get("/Requests/Edit")[1], "...which doesn't change the live form until published")
_, h = director.post("/Admin/Form?handler=Discard", [], token_from="/Admin/Form")
check("Draft discarded" in U(h), "a draft can be discarded")
removed_supplier = copy.deepcopy(new); removed_supplier["sections"][0]["fields"] = [f for f in removed_supplier["sections"][0]["fields"] if f["key"] != "Supplier"]
check("Version 3 is now live" in save(removed_supplier, "Publish", note="Supplier not needed"), "optional built-in field (supplier) can be removed")
check("Vendor name" not in req.get("/Requests/Edit")[1], "supplier field is gone from the form")
pid3, _ = submit([x for x in base_order if x[0] != "Input.SupplierName"] + [("answers[urgency]", "Normal"), ("answers[docs]", "Quote"), ("answers[reason]", "x")])
check(pid3 is not None, "order without a supplier field is accepted")
check("Version 4 is now live" in save(new, "Publish", note="Supplier back"), "a removed built-in field can be put back")
_, h = director.get("/Admin/Audit")
check("Form published" in h, "audit log records: Form published")

print("--- Audit log ---")
_, html = director.get("/Admin/Audit")
for what in ["Sign-in failed", "Account locked", "Account created", "Admin rights given", "Admin rights removed", "Account suspended", "Removed from the system", "Account reactivated", "Role changed", "Password changed"]:
    check(what in html, f"audit log records: {what}")

print("--- Sign out ---")
req.post("/Logout", [], token_from="/Orders")
check("/Login" in req.op.open(BASE + "/Orders").geturl(), "after signing out, pages need sign-in again")
req = as_user("requester")

print("--- Emails ---")
_, mails = req.get("/Outbox")
check("returned for changes" in mails and "needs your approval" not in mails, "requester sees only their own emails")
check(re.search(r"ISN - PO Approval - PO-\d{4} received - \d{4}-\d{2}-\d{2} \d{2}:\d{2}", mails) is not None, "email subject: Customer - Process - what it is - timestamp")
_, mails = ops.get("/Outbox")
check(f"PO-{po5:04d}" not in mails, "Operations manager gets no emails for a Finance order")

print("ALL PASSED" if not failed else "SOME FAILED")
