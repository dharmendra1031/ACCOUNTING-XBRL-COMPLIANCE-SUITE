import os, json, time, subprocess, base64, hashlib, hmac, secrets
from urllib.request import Request, urlopen
from urllib.error import HTTPError

key = secrets.token_hex(32)
url = "http://127.0.0.1:5099"
os.environ.update(Auth__Issuer="test", Auth__SigningKey=key, ASPNETCORE_URLS=url,
                  ASPNETCORE_ENVIRONMENT="Testing", Accounting__EnableJournalExercise="true")
cmd = ["dotnet", "src/Keifac.Api/bin/Release/net10.0/Keifac.Api.dll"]
for i in range(20):
    if subprocess.run(cmd + ["--init-directory"], capture_output=i < 19).returncode == 0:
        break
    time.sleep(2)
else:
    raise RuntimeError("Schema setup failed")

def enc(b):
    return base64.urlsafe_b64encode(b).rstrip(b"=")

def call(path="", data=None, tenant=1, status=200, role="tenant_admin", method=None, actor="qa-admin", grants=(), grant_company=None, limit="9999999999999999.999"):
    claims = dict(iss="test", aud="keifac-directory", exp=int(time.time())+180, tenant_id=str(tenant), role=role)
    if actor is not None:
        claims["sub"] = actor
    if grants:
        claims.update(journal_action=list(grants),journal_company=str(grant_company),journal_limit=limit)
    msg = enc(b'{"alg":"HS256","typ":"JWT"}') + b"." + enc(json.dumps(claims).encode())
    token = msg + b"." + enc(hmac.digest(key.encode(), msg, hashlib.sha256))
    if method == "TOKEN":
        return token.decode()
    req = Request(url+"/api/v1/companies"+path, json.dumps(data).encode() if data else None,
                  {"Authorization":"Bearer "+token.decode(), "Content-Type":"application/json"}, method=method)
    try:
        with urlopen(req, timeout=10) as resp:
            if status is None:
                return resp.status
            assert resp.status == status
            return json.load(resp)
    except HTTPError as err:
        if status is None:
            return err.code
        assert err.code == status, (err.code, status, path)

server = subprocess.Popen(cmd)
try:
    for _ in range(60):
        try:
            urlopen(url+"/health").close()
            break
        except OSError:
            time.sleep(.25)
    call(role="reader", status=403)
    data = dict(code="CR1", nameEn="Trading", nameAr="تجارة")
    c = call(data=data)
    assert c["currency"] == "KWD" and call("?q=Trad") == [c]
    call(data=dict(data,code="cr1"), status=409)
    assert call(tenant=2) == []
    call(data=data, tenant=2)
    path = "/"+c["id"]+"/branches"
    call(path, data, tenant=2, status=404)
    branch = call(path, data)
    call(path, data, status=409)
    call(path, tenant=2, status=404)
    update = path+"/"+branch["id"]
    call(update, dict(branch,nameEn="Head office"), method="PUT")
    call(update, branch, method="PUT", status=409)
    assert call(path)[0]["nameEn"] == "Head office"
    call("/"+c["id"], c, method="PUT", tenant=2, status=409)
    call("/"+c["id"], dict(c,nameEn="Changed"), method="PUT")
    assert call()[0]["nameEn"] == "Changed"
    print("PASS SQL directory creation, search, edits, conflicts and scope")
    from concurrent.futures import ThreadPoolExecutor
    fy = "/"+c["id"]+"/fiscal-years"
    fp = "/"+c["id"]+"/fiscal-periods"
    def fiscal(code, start, end, **kw):
        return dict(code=code, startDate=start, endDate=end, **kw)
    call(fy, tenant=2, status=404)
    call(fy, role="reader", status=403)
    call("/"+branch["id"]+"/fiscal-years", status=404)
    call(fy, fiscal("bad","2027-12-31","2027-01-01"), status=400)
    year = call(fy, fiscal("2027","2027-01-01","2027-12-31"))
    assert year["companyId"] == c["id"] and call(fy) == [year]
    call(fy, fiscal("2027B","2027-12-31","2028-12-31"), status=409)
    call(fy, fiscal("2027","2028-01-01","2028-12-31"), status=409)
    second = call(fy, fiscal("2028","2028-01-01","2028-12-31"))
    other = call(data=dict(data,code="CR2"))
    other_year = call("/"+other["id"]+"/fiscal-years", fiscal("2027","2027-01-01","2027-12-31"))
    call(fp, fiscal("wrong","2027-01-01","2027-01-31",fiscalYearId=other_year["id"]),status=400)
    call(fp, fiscal("outside","2026-12-31","2027-01-31",fiscalYearId=year["id"]),status=400)
    def create_period(i):
        return call(fp, fiscal("Race"+str(i),"2027-01-01","2027-01-31",fiscalYearId=year["id"]), status=None)
    with ThreadPoolExecutor(max_workers=2) as pool:
        results=list(pool.map(create_period,[1,2]))
    assert sorted(results)==[200,409], results
    p = call(fp)[0]
    feb = call(fp, fiscal("Feb","2027-02-01","2027-02-28",fiscalYearId=year["id"]))
    call(fy+"/"+year["id"], dict(year,startDate="2027-02-01"),method="PUT",status=409)
    pathp=fp+"/"+p["id"]
    updated = call(pathp,dict(p,code="Jan"),method="PUT")
    call(pathp,p,method="PUT",status=409)
    call(pathp,dict(updated,endDate="2027-02-01"),method="PUT",status=409)
    call(pathp,dict(updated,fiscalYearId=second["id"],startDate="2028-01-01",endDate="2028-01-31"),method="PUT",status=409)
    call(pathp,updated,method="PUT",tenant=2,status=404)
    req=pathp+"/requests"
    reason=dict(action="Lock",reason="Review month end",version=updated["version"])
    call(req,reason,actor=None,status=403)
    call(req,dict(reason,reason=" "),status=400)
    call(req,dict(reason,action="Reopen"),status=409)
    pending=call(req,reason)
    assert pending["state"]=="Open" and pending["pendingAction"]=="Lock"
    call(req,reason,status=409)
    call(pathp,pending,method="PUT",status=409)
    call(req,dict(action="Withdraw",reason="Correction",version=pending["version"]),actor="different-admin",status=409)
    withdrawn=call(req,dict(action="Withdraw",reason="Correction",version=pending["version"]))
    assert withdrawn["state"]=="Open" and withdrawn["pendingAction"] is None
    assert call(fp)[0]==withdrawn
    print("PASS fiscal range, scope, concurrency, stale update and request safeguards")
    coa="/"+c["id"]+"/accounts"
    def account(code, **kw):
        return dict(dict(code=code,nameEn=code,nameAr="حساب",accountType="Asset",normalSide="Debit",
                         postable=False,active=True,controlAccount=False,cashBank=False), **kw)
    call(coa,tenant=2,status=404)
    call(coa,role="reader",status=403)
    call("/"+branch["id"]+"/accounts",status=404)
    call(coa,account("NO-ID"),actor=None,status=403)
    call(coa,account("bad",nameEn=" "),status=400)
    call(coa,account("bad",accountType="Bogus"),status=400)
    call(coa,account("bad",cashBank=True),status=400)
    root=call(coa,account("1000",nameEn="Assets"))
    group=call(coa,account("1100",parentId=root["id"],nameEn="Current assets"))
    ledger=call(coa,account("1110",parentId=group["id"],postable=True,cashBank=True,nameEn="Cash"))
    assert ledger["currency"]=="KWD" and ledger["cashBank"] and ledger["postable"]
    assert call(coa+"?q=cash")==[ledger]
    assert call(coa+"?q="+ "1110")==[ledger]
    call(coa,account("1000"),status=409)
    call(coa,account("x",parentId=ledger["id"]),status=400)
    call(coa,account("x",parentId=group["id"],accountType="Expense"),status=400)
    foreign=call("/"+other["id"]+"/accounts",account("1000"))
    call(coa,account("x",parentId=foreign["id"]),status=400)
    call(coa+"/"+root["id"],dict(root,parentId=group["id"]),method="PUT",status=409)
    call(coa+"/"+group["id"],dict(group,postable=True),method="PUT",status=409)
    call(coa+"/"+group["id"],dict(group,active=False),method="PUT",status=409)
    call(coa+"/"+root["id"],dict(root,accountType="Expense"),method="PUT",status=409)
    updated=call(coa+"/"+ledger["id"],dict(ledger,nameEn="Cash revised"),method="PUT")
    call(coa+"/"+ledger["id"],ledger,method="PUT",status=409)
    call(coa+"/"+ledger["id"],updated,method="PUT",tenant=2,status=404)
    inactive=call(coa+"/"+ledger["id"],dict(updated,active=False),method="PUT")
    assert not inactive["active"]
    offgroup=call(coa+"/"+group["id"],dict(group,active=False),method="PUT")
    call(coa,account("new",parentId=offgroup["id"],postable=True),status=400)
    call(coa+"/"+ledger["id"],dict(inactive,active=True),method="PUT",status=400)
    history=call(coa+"/"+ledger["id"]+"/audit")
    assert len(history)==3 and history[0]["before"] is None and history[1]["before"]==ledger
    assert history[-1]["after"]==inactive and all(h["actor"]=="qa-admin" for h in history)
    call(coa+"/"+ledger["id"]+"/audit",tenant=2,status=404)
    call(coa+"/"+ledger["id"],status=405,method="DELETE")
    def duplicate_race(i):
        return call(coa,account("Race" if i==1 else "race"),status=None)
    with ThreadPoolExecutor(max_workers=2) as pool:
        assert sorted(pool.map(duplicate_race,[1,2]))==[200,409]
    left=call(coa,account("Left"))
    right=call(coa,account("Right"))
    def move_race(pair):
        x,y=pair
        return call(coa+"/"+x["id"],dict(x,parentId=y["id"]),method="PUT",status=None)
    with ThreadPoolExecutor(max_workers=2) as pool:
        assert sorted(pool.map(move_race,[(left,right),(right,left)]))==[200,409]
    print("PASS account hierarchy, scope, concurrent duplicates and cycles, inactivation and audit")
    import uuid
    journal="/"+c["id"]+"/journals"
    dr_account=call(coa,account("1120",parentId=root["id"],postable=True,nameEn="Draft debit"))
    cr_account=call(coa,account("4000",accountType="Revenue",normalSide="Credit",postable=True,nameEn="Draft credit"))
    def jline(a,dr="0",cr="0"):
        return dict(accountId=a["id"],debit=dr,credit=cr,memo="")
    def voucher(**kw):
        return dict(dict(periodId=withdrawn["id"],branchId=branch["id"],postingDate="2027-01-15",voucherType="Journal",
            memo="Exact fils",requestId=str(uuid.uuid4()),lines=[jline(dr_account,"0.1"),jline(dr_account,"0.2"),jline(cr_account,cr="0.3")]),**kw)
    call(journal,tenant=2,status=404)
    call(journal,role="reader",status=403)
    call(journal,voucher(),actor=None,status=403)
    call(journal,voucher(requestId=None),status=400)
    call(journal,voucher(voucherType="Closing"),status=400)
    call(journal,voucher(postingDate="2027-02-01"),status=400)
    call(journal,voucher(branchId=other["id"]),status=400)
    foreign_period=call("/"+other["id"]+"/fiscal-periods",fiscal("Jan","2027-01-01","2027-01-31",fiscalYearId=other_year["id"]))
    call(journal,voucher(periodId=foreign_period["id"]),status=400)
    call(journal,voucher(lines=[jline(dr_account,"1.0001"),jline(cr_account,cr="1")]),status=400)
    call(journal,voucher(lines=[jline(dr_account,"1"),jline(cr_account,cr="1.001")]),status=400)
    call(journal,voucher(lines=[jline(dr_account,"1","1"),jline(cr_account)]),status=400)
    call(journal,voucher(lines=[jline(root,"1"),jline(cr_account,cr="1")]),status=400)
    call(journal,voucher(lines=[jline(inactive,"1"),jline(cr_account,cr="1")]),status=400)
    foreign_ledger=call("/"+other["id"]+"/accounts",account("2000",postable=True))
    call(journal,voucher(lines=[jline(foreign_ledger,"1"),jline(cr_account,cr="1")]),status=400)
    assert call(journal)==[]
    payload=voucher()
    with ThreadPoolExecutor(max_workers=2) as pool:
        first,replay=list(pool.map(lambda _:call(journal,payload),[1,2]))
    assert first==replay and first["header"]["total"]=="0.300" and first["header"]["status"]=="Draft"
    assert first["header"]["journalNumber"] is None and len(call(journal))==1
    jid=first["header"]["id"]
    detail_path=journal+"/"+jid
    call(journal,dict(payload,memo="Different"),status=409)
    assert call(detail_path)==first
    call(detail_path,tenant=2,status=404)
    call(detail_path,dict(payload,version=first["header"]["version"],lines=[jline(dr_account,"1"),jline(cr_account,cr="2")]),method="PUT",status=400)
    assert call(detail_path)==first
    revised=call(detail_path,dict(payload,version=first["header"]["version"],memo="Revised",lines=[jline(dr_account,"100.001"),jline(cr_account,cr="100.001")]),method="PUT")
    assert revised["header"]["total"]=="100.001" and len(revised["lines"])==2
    call(detail_path,dict(payload,version=first["header"]["version"]),method="PUT",status=409)
    assert call(journal,payload)==revised
    history=call(detail_path+"/audit")
    assert len(history)==2 and history[0]["after"]==first and history[1]["before"]==first and history[1]["after"]==revised
    call(detail_path+"/audit",tenant=2,status=404)
    call(detail_path,method="DELETE",status=405)
    call(detail_path+"/post",dict(version=revised["header"]["version"],reason="test"),status=403)
    call(detail_path+"/submit",dict(version=revised["header"]["version"],reason="test"),status=403)
    huge="9999999999999999.999"
    big=voucher(lines=[jline(dr_account,huge)]*250+[jline(cr_account,cr=huge)]*250)
    stress=call(journal,big)
    assert stress["header"]["total"]=="2499999999999999999.750" and len(stress["lines"])==500
    call(journal,voucher(lines=big["lines"]+[jline(dr_account,"1")]),status=400)
    print("PASS exact double-entry draft, 500-line precision, scope, atomic rejection, replay, version and audit")
    def exercise_draft():
        return call(journal,voucher(branchId=None),actor="maker")
    def action(d,act,actor,granted=None,status=200,company_id=None,limit="9999999999999999.999",version=None):
        return call(journal+"/"+d["header"]["id"]+"/"+act,
                    dict(version=version or d["header"]["version"],reason="Exercise "+act),
                    actor=actor,grants=granted if granted is not None else [act],
                    grant_company=company_id or c["id"],limit=limit,status=status)
    draft=exercise_draft()
    wpath=journal+"/"+draft["header"]["id"]
    action(draft,"post","poster",status=409)
    action(draft,"submit","maker",granted=[],status=403)
    action(draft,"submit","maker",company_id=other["id"],status=403)
    action(draft,"submit","maker",limit="0.299",status=403)
    submitted=action(draft,"submit","maker")
    assert submitted["header"]["status"]=="PendingApproval"
    call(wpath,dict(payload,branchId=None,version=submitted["header"]["version"]),method="PUT",status=409)
    action(submitted,"approve","maker",status=403)
    action(submitted,"approve","checker",version=draft["header"]["version"],status=409)
    approved=action(submitted,"approve","checker")
    assert approved["header"]["status"]=="Approved"
    action(approved,"post","checker",status=403)
    action(approved,"post","maker",status=403)
    action(approved,"post","poster",granted=[],status=403)
    # A master revision changes the content binding even when amounts remain balanced.
    changed=call(coa+"/"+dr_account["id"],dict(dr_account,nameEn="Revised draft debit"),method="PUT")
    action(approved,"post","poster",status=409)
    returned=action(approved,"reject","checker")
    assert returned["header"]["status"]=="ChangesRequested"
    corrected=call(wpath,dict(voucher(branchId=None),version=returned["header"]["version"]),actor="maker",method="PUT")
    assert corrected["header"]["status"]=="Draft"
    submitted=action(corrected,"submit","maker")
    approved=action(submitted,"approve","checker")
    with ThreadPoolExecutor(max_workers=8) as pool:
        posted=list(pool.map(lambda _:action(approved,"post","poster"),range(16)))
    assert all(x==posted[0] for x in posted)
    result=posted[0]
    assert result["header"]["status"]=="Posted" and result["header"]["journalNumber"]=="1"
    proof=call(wpath+"/exercise-posted",actor="poster",grants=["post"],grant_company=c["id"])
    assert proof["number"]=="1" and proof["lines"]==result["lines"] and proof["total"]=="0.300"
    call(wpath,dict(voucher(branchId=None),version=result["header"]["version"]),method="PUT",status=409)
    call(wpath+"/exercise-posted",actor="poster",grants=["post"],grant_company=other["id"],status=403)
    call(wpath+"/exercise-posted",tenant=2,status=404)
    decisions=call(wpath+"/workflow")["decisions"]
    assert [d["action"] for d in decisions]==["submit","approve","reject","submit","approve","post"]
    # Two independent journals use the same series without allocating twice.
    def ready():
        d=exercise_draft()
        return action(action(d,"submit","maker"),"approve","checker")
    a,b=ready(),ready()
    with ThreadPoolExecutor(max_workers=2) as pool:
        more=list(pool.map(lambda d:action(d,"post","poster"),[a,b]))
    assert {d["header"]["journalNumber"] for d in more}=={"2","3"}
    print("PASS isolated maker-checker, master hash binding, atomic posting, 16 retries and contiguous exercise numbers")
    from playwright.sync_api import sync_playwright, expect
    web = subprocess.Popen(["node", "node_modules/vite/bin/vite.js", "preview", "--host", "127.0.0.1", "--port", "4179", "--strictPort"], cwd="src/Keifac.Web")
    try:
        with sync_playwright() as pw:
            browser = pw.chromium.launch()
            page = browser.new_page()
            page.set_default_timeout(8000)
            def connect():
                page.goto("http://127.0.0.1:4179/organization")
                page.locator(".server-connect summary").click()
                page.fill("#directory-token", call(method="TOKEN"))
                page.locator(".server-connect button").click()
                expect(page.get_by_text("Disconnect server")).to_be_visible()
            connect()
            page.fill("#company-name-en", "Browser Trading")
            page.fill("#registration-number", "UI-001")
            page.select_option("#jurisdiction", "KW")
            page.locator(".local-save").first.click()
            expect(page.locator("#branch-code")).to_be_enabled()
            cid = page.input_value("#company-picker")
            page.fill("#branch-code", "WEST")
            page.fill("#branch-name-ar", "الغرب")
            page.locator(".local-save").last.click()
            expect(page.locator(".local-directory [role=status]")).to_contain_text("WEST")
            assert page.evaluate("localStorage.getItem('keifac.local.organizations.v1')") is None
            page.get_by_text("Disconnect server").click()
            connect()
            page.locator(".local-directory input[type=search]").first.fill("UI-001")
            expect(page.locator("#company-picker option")).to_have_count(2)
            page.select_option("#company-picker", cid)
            expect(page.locator("#branch-picker option")).to_have_count(2)
            page.select_option("#branch-picker", index=1)
            expect(page.locator("#branch-name-ar")).to_have_value("الغرب")
            page.goto("http://127.0.0.1:4179/periods")
            page.fill("#fiscal-token",call(method="TOKEN"))
            page.get_by_role("button",name="Connect",exact=True).click()
            page.select_option("#fiscal-company",cid)
            expect(page.locator("#year-code")).to_be_enabled()
            page.fill("#year-code","2027")
            page.fill("#year-start","2027-01-01")
            page.fill("#year-end","2027-12-31")
            page.locator(".fiscal-workspace .local-save").first.click()
            expect(page.locator("#period-code")).to_be_enabled()
            year_id=page.input_value("#year-select")
            page.fill("#period-code","January")
            page.fill("#period-start","2027-01-01")
            page.fill("#period-end","2027-01-31")
            page.locator(".fiscal-workspace .local-save").last.click()
            expect(page.get_by_role("button",name="Request lock")).to_be_visible()
            period_id=page.input_value("#period-select")
            page.fill("#period-reason","Review month")
            page.get_by_role("button",name="Request lock").click()
            expect(page.get_by_role("button",name="Withdraw request")).to_be_visible()
            expect(page.locator("#period-code")).to_be_disabled()
            page.get_by_role("button",name="Refresh",exact=True).click()
            page.select_option("#year-select",year_id)
            page.select_option("#period-select",period_id)
            expect(page.locator("#period-code")).to_have_value("January")
            expect(page.get_by_role("button",name="Withdraw request")).to_be_visible()
            page.fill("#period-reason","Correct request")
            page.get_by_role("button",name="Withdraw request").click()
            expect(page.locator("#period-code")).to_be_enabled()
            page.fill("#period-code","Jan revised")
            page.locator(".fiscal-workspace .local-save").last.click()
            expect(page.locator("#period-code")).to_have_value("Jan revised")
            expect(page.locator(".fiscal-workspace [role=status]")).to_have_text("Saved on SQL Server.")
            print("PASS fiscal-year and period browser workflow")
            page.goto("http://127.0.0.1:4179/accounts")
            page.fill("#coa-token",call(method="TOKEN"))
            page.get_by_role("button",name="Connect",exact=True).click()
            page.select_option("#coa-company",cid)
            expect(page.locator("#coa-code")).to_be_enabled()
            page.fill("#coa-code","1000")
            page.fill("#coa-en","Assets")
            page.select_option("#coa-side","Debit")
            page.get_by_role("button",name="Save account").click()
            expect(page.locator(".coa-message")).to_have_text("Account saved on SQL Server.")
            parent_id=page.input_value("#coa-id")
            page.get_by_role("button",name="New account").click()
            page.fill("#coa-code","1100")
            page.fill("#coa-en","Cash")
            page.fill("#coa-ar","النقد")
            page.select_option("#coa-kind","ledger")
            page.select_option("#coa-parent",parent_id)
            page.select_option("#coa-side","Debit")
            page.check("#coa-cash")
            page.get_by_role("button",name="Save account").click()
            expect(page.locator(".coa-message")).to_have_text("Account saved on SQL Server.")
            page.get_by_role("button",name="Refresh",exact=True).click()
            page.fill("#coa-search","النقد")
            expect(page.locator(".coa-tree button")).to_have_count(2)
            page.locator(".coa-tree button").filter(has_text="1100").click()
            expect(page.locator("#coa-ar")).to_have_value("النقد")
            expect(page.locator("#coa-parent")).to_have_value(parent_id)
            expect(page.locator("#coa-cash")).to_be_checked()
            page.uncheck("#coa-active")
            page.get_by_role("button",name="Save account").click()
            expect(page.locator(".coa-tree button").filter(has_text="1100")).to_contain_text("Inactive")
            print("PASS account group and ledger browser workflow")
            page.goto("http://127.0.0.1:4179/accounts")
            page.fill("#coa-token",call(method="TOKEN"))
            page.get_by_role("button",name="Connect",exact=True).click()
            page.select_option("#coa-company",cid)
            expect(page.locator("#coa-code")).to_be_enabled()
            page.fill("#coa-code","1200")
            page.fill("#coa-en","Cash ledger")
            page.select_option("#coa-kind","ledger")
            page.select_option("#coa-side","Debit")
            page.get_by_role("button",name="Save account").click()
            expect(page.locator(".coa-message")).to_have_text("Account saved on SQL Server.")
            ui_debit=page.input_value("#coa-id")
            page.get_by_role("button",name="New account").click()
            page.fill("#coa-code","4000")
            page.fill("#coa-en","Revenue ledger")
            page.select_option("#coa-kind","ledger")
            page.select_option("#coa-type","Revenue")
            page.select_option("#coa-side","Credit")
            page.get_by_role("button",name="Save account").click()
            expect(page.locator(".coa-message")).to_have_text("Account saved on SQL Server.")
            ui_credit=page.input_value("#coa-id")
            page.goto("http://127.0.0.1:4179/journals")
            page.fill("#journal-token",call(method="TOKEN"))
            page.get_by_role("button",name="Connect",exact=True).click()
            page.select_option("#journal-company",cid)
            page.select_option("#journal-period",period_id)
            page.fill("#journal-date","2027-01-15")
            page.get_by_label("Account 1",exact=True).select_option(ui_debit)
            page.get_by_label("Account 2",exact=True).select_option(ui_credit)
            page.get_by_label("Debit 1",exact=True).fill("12.345")
            page.get_by_label("Credit 2",exact=True).fill("12.344")
            expect(page.locator("#total-difference")).to_have_text("0.001")
            expect(page.get_by_role("button",name="Save draft")).to_be_disabled()
            page.get_by_label("Credit 2",exact=True).fill("12.345")
            expect(page.locator("#total-difference")).to_have_text("0.000")
            page.get_by_role("button",name="Save draft").click()
            expect(page.locator(".journal-message")).to_have_text("Balanced journal draft saved on SQL Server.")
            ui_id=page.input_value("#journal-id")
            page.get_by_role("button",name="Refresh",exact=True).click()
            page.select_option("#journal-select",ui_id)
            expect(page.get_by_label("Debit 1",exact=True)).to_have_value("12.345")
            expect(page.locator("#total-credit")).to_have_text("12.345")
            page.fill("#journal-memo","Reopened draft")
            page.get_by_role("button",name="Save draft").click()
            expect(page.locator(".journal-message")).to_have_text("Balanced journal draft saved on SQL Server.")
            assert page.input_value("#journal-id")==ui_id
            print("PASS balanced journal browser draft create, reload and edit")
            def reopen_workflow(actor,grants):
                page.goto("http://127.0.0.1:4179/journals")
                page.fill("#journal-token",call(method="TOKEN",actor=actor,grants=grants,grant_company=cid))
                page.get_by_role("button",name="Connect",exact=True).click()
                page.select_option("#journal-company",cid)
                page.select_option("#journal-select",ui_id)
            reopen_workflow("browser-maker",["submit"])
            page.fill("#journal-decision-reason","Review the journal")
            page.get_by_role("button",name="Submit for test approval").click()
            expect(page.locator(".journal-message")).to_have_text("Exercise decision recorded.")
            expect(page.get_by_role("button",name="Save draft")).to_be_disabled()
            reopen_workflow("browser-checker",["approve"])
            page.fill("#journal-decision-reason","Independent approval")
            page.get_by_role("button",name="Approve test journal").click()
            expect(page.locator(".journal-message")).to_have_text("Exercise decision recorded.")
            reopen_workflow("browser-poster",["post"])
            page.fill("#journal-decision-reason","Test post")
            page.get_by_role("button",name="Post to test ledger").click()
            expect(page.get_by_text("Status · Posted in exercise")).to_be_visible()
            expect(page.locator("#journal-number")).to_have_value("1")
            expect(page.get_by_role("button",name="Save draft")).to_be_disabled()
            print("PASS approval and exercise posting through browser with distinct actors")
            browser.close()
    finally:
        web.terminate()
        web.wait(timeout=10)
    # Even with the enable flag set and tempdb configured, Production exposes no exercise routes.
    prod_url="http://127.0.0.1:5100"
    prod=subprocess.Popen(cmd,env=dict(os.environ,ASPNETCORE_ENVIRONMENT="Production",ASPNETCORE_URLS=prod_url))
    try:
        for _ in range(60):
            try:
                urlopen(prod_url+"/health").close()
                break
            except OSError:
                time.sleep(.25)
        token=call(method="TOKEN",actor="poster",grants=["post"],grant_company=c["id"])
        req=Request(prod_url+"/api/v1/companies"+wpath+"/post",
                    json.dumps(dict(version=result["header"]["version"],reason="Production probe")).encode(),
                    {"Authorization":"Bearer "+token,"Content-Type":"application/json"},method="POST")
        try:
            urlopen(req,timeout=10).close()
            raise AssertionError("Production posting route must not exist")
        except HTTPError as err:
            assert err.code==404,err.code
        print("PASS production posting route disabled even with enable flag")
    finally:
        prod.terminate()
        prod.wait(timeout=10)
finally:
    server.terminate()
    server.wait(timeout=10)
