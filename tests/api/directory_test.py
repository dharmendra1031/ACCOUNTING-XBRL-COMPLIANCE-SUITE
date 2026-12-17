import os, json, time, subprocess, base64, hashlib, hmac, secrets
from urllib.request import Request, urlopen
from urllib.error import HTTPError

key = secrets.token_hex(32)
url = "http://127.0.0.1:5099"
os.environ.update(Auth__Issuer="test", Auth__SigningKey=key, ASPNETCORE_URLS=url)
cmd = ["dotnet", "src/Keifac.Api/bin/Release/net10.0/Keifac.Api.dll"]
for i in range(20):
    if subprocess.run(cmd + ["--init-directory"], capture_output=i < 19).returncode == 0:
        break
    time.sleep(2)
else:
    raise RuntimeError("Schema setup failed")

def enc(b):
    return base64.urlsafe_b64encode(b).rstrip(b"=")

def call(path="", data=None, tenant=1, status=200, role="tenant_admin", method=None, actor="qa-admin"):
    claims = dict(iss="test", aud="keifac-directory", exp=int(time.time())+180, tenant_id=str(tenant), role=role)
    if actor is not None:
        claims["sub"] = actor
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
            browser.close()
    finally:
        web.terminate()
        web.wait(timeout=10)
finally:
    server.terminate()
    server.wait(timeout=10)
