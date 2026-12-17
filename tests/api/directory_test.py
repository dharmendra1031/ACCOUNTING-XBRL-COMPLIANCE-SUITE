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

def call(path="", data=None, tenant=1, status=200, role="tenant_admin", method=None):
    claims = dict(iss="test", aud="keifac-directory", exp=int(time.time())+180, tenant_id=str(tenant), role=role)
    msg = enc(b'{"alg":"HS256","typ":"JWT"}') + b"." + enc(json.dumps(claims).encode())
    token = msg + b"." + enc(hmac.digest(key.encode(), msg, hashlib.sha256))
    req = Request(url+"/api/v1/companies"+path, json.dumps(data).encode() if data else None,
                  {"Authorization":"Bearer "+token.decode(), "Content-Type":"application/json"}, method=method)
    try:
        with urlopen(req, timeout=10) as resp:
            assert resp.status == status
            return json.load(resp)
    except HTTPError as err:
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
finally:
    server.terminate()
    server.wait(timeout=10)
