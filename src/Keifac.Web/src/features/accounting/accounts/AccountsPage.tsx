import { useMemo, useState, type FormEvent } from "react";
import { EmptyState, PageHeading, Surface } from "../../../components/ui/PreviewElements";
import { AccountFormPreview } from "./AccountFormPreview";
import type { Labels, Language } from "../../../shared/i18n/translations";

type Props = { t: Labels; language: Language };
type Company = { id: string; code: string; nameEn: string; nameAr: string };
type Account = { id: string; companyId: string; code: string; nameEn: string; nameAr: string; parentId: string | null;
  accountType: string; normalSide: string; postable: boolean; active: boolean; controlAccount: boolean;
  cashBank: boolean; currency: string; version: string };
type Translate = (en: string, ar: string) => string;

async function api<T>(token: string, path: string, method = "GET", body?: object): Promise<T> {
  if (!window.isSecureContext) throw new Error("SECURE_CONTEXT_REQUIRED");
  const response = await fetch("/api/v1/companies" + path, {
    method, redirect: "error", cache: "no-store",
    headers: { Authorization: "Bearer " + token, "Content-Type": "application/json" },
    body: body && JSON.stringify(body)
  });
  if (!response.ok) {
    const reason = await response.json().catch(() => null);
    throw new Error(typeof reason === "string" ? reason : String(response.status));
  }
  return response.json();
}

const accountTypes = ["Asset", "Liability", "Equity", "Revenue", "Expense"];
function typeLabel(t: Labels, type: string) {
  return ({ Asset: t.asset, Liability: t.liability, Equity: t.equity, Revenue: t.revenue, Expense: t.expense } as Record<string,string>)[type] ?? type;
}

export function AccountsPage({ t, language }: Props) {
  const l: Translate = (en,ar) => language === "ar" ? ar : en;
  const [session,setSession] = useState<{ token: string; companies: Company[] }>();
  const [company,setCompany] = useState("");
  const [rows,setRows] = useState<Account[]>([]);
  const [selected,setSelected] = useState("");
  const [search,setSearch] = useState("");
  const [busy,setBusy] = useState(false);
  const [dirty,setDirty] = useState(false);
  const [message,setMessage] = useState("");
  const [editorKey,setEditorKey] = useState(0);
  const record = rows.find(row => row.id === selected);
  const label = (row: Company | Account) => (language === "ar" ? row.nameAr || row.nameEn : row.nameEn || row.nameAr);
  const discard = () => !dirty || window.confirm(l("Discard unsaved changes?", "هل تريد تجاهل التغييرات غير المحفوظة؟"));
  function errorMessage(error: unknown) {
    const code = error instanceof Error ? error.message : "";
    const errors: Record<string,string> = {
      DUPLICATE_CODE:l("Account code already exists.", "رمز الحساب موجود بالفعل."),
      INVALID_PARENT:l("Select a valid group of the same account type.", "اختر مجموعة صالحة من نفس نوع الحساب."),
      PARENT_CYCLE:l("A group cannot contain itself through another group.", "لا يمكن أن تحتوي المجموعة على نفسها."),
      DEPENDENT_ACCOUNTS:l("Dependent accounts prevent this change.", "الحسابات التابعة تمنع هذا التغيير."),
      STALE_VERSION:l("Account changed. Refresh before editing.", "تغير الحساب. حدّث البيانات قبل التعديل."),
      GROUP_FLAGS:l("Only ledger accounts can have these flags.", "هذه الخيارات لحسابات الأستاذ فقط."),
      INVALID_ACCOUNT:l("Check the required account fields.", "تحقق من حقول الحساب المطلوبة."),
      "403":l("Permission or administrator identity missing.", "الصلاحية أو هوية المسؤول غير متاحة.")
    };
    setMessage(errors[code] ?? l("Request failed. Check connection and refresh before retrying.", "تعذر الطلب. تحقق من الاتصال وحدّث البيانات قبل المحاولة."));
  }
  async function connect(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const token = String(new FormData(event.currentTarget).get("token") ?? "").trim();
    event.currentTarget.reset(); setBusy(true); setMessage("");
    try { setSession({ token, companies: await api<Company[]>(token,"") }); }
    catch(error) { errorMessage(error); } finally { setBusy(false); }
  }
  async function openCompany(id: string) {
    if (!session || !discard()) return;
    setBusy(true); setCompany(""); setRows([]); setSelected(""); setSearch(""); setDirty(false); setMessage("");
    try {
      if(id) { setRows(await api<Account[]>(session.token,"/"+id+"/accounts")); setCompany(id); }
    } catch(error) { errorMessage(error); } finally { setBusy(false); }
  }
  function choose(id: string) {
    if(!discard()) return;
    setSelected(id); setDirty(false); setMessage(""); setEditorKey(key => key+1);
  }
  async function save(data: object) {
    if (!session || !company || busy) return;
    setBusy(true); setMessage("");
    try {
      const path = "/"+company+"/accounts"+(record ? "/"+record.id : "");
      const saved = await api<Account>(session.token,path,record ? "PUT" : "POST",{...data, version:record?.version});
      setRows(old => [...old.filter(x => x.id !== saved.id),saved]); setSelected(saved.id);
      setDirty(false); setEditorKey(key => key+1);
      setMessage(l("Account saved on SQL Server.", "تم حفظ الحساب على الخادم."));
    } catch(error) { errorMessage(error); } finally { setBusy(false); }
  }

  const tree = useMemo(() => {
    const children = new Map<string,Account[]>();
    const lookup = new Map(rows.map(row => [row.id,row]));
    for (const row of rows) {
      const parent = row.parentId ?? "";
      if(!children.has(parent)) children.set(parent,[]);
      children.get(parent)!.push(row);
    }
    for(const list of children.values()) list.sort((a,b) => a.code.localeCompare(b.code,undefined,{numeric:true}));
    const term = search.trim().toLocaleLowerCase();
    const visible = new Set<string>();
    if(term) for(const row of rows) {
      if([row.code,row.nameEn,row.nameAr].some(value => value.toLocaleLowerCase().includes(term))) {
        let item: Account | undefined = row;
        while(item && !visible.has(item.id)) { visible.add(item.id); item=lookup.get(item.parentId ?? ""); }
      }
    }
    const stack = (children.get("") ?? []).slice().reverse().map(row => ({row,depth:0}));
    const ordered: {row:Account;depth:number}[] = [];
    const visited = new Set<string>();
    while(stack.length) {
      const node=stack.pop()!;
      if(visited.has(node.row.id)) continue;
      visited.add(node.row.id);
      if(!term || visible.has(node.row.id)) ordered.push(node);
      const nested=children.get(node.row.id) ?? [];
      for(let i=nested.length-1;i>=0;i--) stack.push({row:nested[i],depth:node.depth+1});
    }
    return ordered;
  },[rows,search]);

  return <div className="coa-workspace">
    <PageHeading title={t.accounts} subtitle={l("Company account groups and ledger masters · KWD", "مجموعات الحسابات وحسابات الأستاذ للشركة · د.ك")}
      preview={session ? l("Development workspace","مساحة التطوير") : t.preview} />
    {!session ? <Surface title={l("Connect to SQL Server via API","الاتصال بالخادم")}>
      <form className="form-field" onSubmit={connect}>
        <label htmlFor="coa-token">{l("Tenant admin access token","رمز وصول المسؤول")}</label>
        <input id="coa-token" required type="password" name="token" autoComplete="off" />
        <button className="local-save" disabled={busy}>{l("Connect","اتصال")}</button>
      </form>
    </Surface> : <Surface title={t.organization}>
      <div className="form-field">
        <label htmlFor="coa-company">{t.company}</label>
        <select id="coa-company" value={company} disabled={busy} onChange={e => openCompany(e.target.value)}>
          <option value="">{l("Select company","اختر الشركة")}</option>
          {session.companies.map(c => <option key={c.id} value={c.id}>{label(c)} · {c.code}</option>)}
        </select>
      </div>
      <div className="form-footer">
        <button className="reset-button" disabled={busy || !company} onClick={() => openCompany(company)}>{l("Refresh","تحديث")}</button>
        <button className="reset-button" disabled={busy} onClick={() => {
          if(discard()) { setSession(undefined); setRows([]); setSelected(""); setCompany(""); setSearch(""); setDirty(false); setMessage(""); }
        }}>{l("Disconnect","قطع الاتصال")}</button>
      </div>
    </Surface>}
    {message && <p role="status" className="coa-message">{message}</p>}
    <div className="split-grid">
      <Surface title={t.accountList}>
        {company ? <>
          <div className="form-field">
            <label htmlFor="coa-search">{l("Search by code or name","بحث بالرمز أو الاسم")}</label>
            <input id="coa-search" type="search" value={search} onChange={e => setSearch(e.target.value)} />
          </div>
          <button className="local-save" disabled={busy} onClick={() => choose("")}>{l("New account","حساب جديد")}</button>
          <p className="muted">{l("Accounts","الحسابات")} · {tree.length} / {rows.length}</p>
          <div className="coa-tree">
            {tree.map(({row,depth}) => <button key={row.id} disabled={busy} type="button" aria-pressed={selected===row.id}
              onClick={() => choose(row.id)} style={{paddingInlineStart:8+Math.min(depth,8)*12}}>
              <span className="coa-kind">{row.postable ? l("Ledger","أستاذ") : l("Group","مجموعة")}</span>
              <span><b>{row.code}</b> · {label(row)} <small>{typeLabel(t,row.accountType)} · {row.active ? l("Active","نشط") : l("Inactive","غير نشط")}</small></span>
            </button>)}
          </div>
          {!tree.length && <EmptyState title={t.empty} description={l("No matching accounts.","لا توجد حسابات مطابقة.")} />}
        </> : <EmptyState title={t.empty} description={t.accountEmpty} />}
      </Surface>
      <Surface title={session ? record ? l("Edit account","تعديل الحساب") : l("New account","حساب جديد") : t.formPreview}>
        {!session ? <AccountFormPreview t={t} /> : <AccountEditor key={company+":"+editorKey} t={t} l={l}
          record={record} rows={rows} disabled={busy || !company} onChange={() => setDirty(true)}
          onReset={() => {setDirty(false);setEditorKey(key => key+1);}} onSave={save} />}
      </Surface>
    </div>
  </div>;
}
function AccountEditor({ t,l,record,rows,disabled,onChange,onReset,onSave }: {
  t: Labels; l: Translate; record?: Account; rows: Account[]; disabled: boolean;
  onChange: () => void; onReset: () => void; onSave: (data: object) => Promise<void>;
}) {
  const [kind,setKind] = useState(record?.postable ? "ledger" : "group");
  const [type,setType] = useState(record?.accountType ?? "Asset");
  const [parent,setParent] = useState(record?.parentId ?? "");
  const [control,setControl] = useState(record?.controlAccount ?? false);
  const [cash,setCash] = useState(record?.cashBank ?? false);
  const ledger = kind === "ledger";
  const availableParents = useMemo(() => {
    const excluded=new Set<string>(record ? [record.id] : []);
    const children=new Map<string,string[]>();
    for(const row of rows) if(row.parentId) {
      if(!children.has(row.parentId)) children.set(row.parentId,[]);
      children.get(row.parentId)!.push(row.id);
    }
    const stack=[...excluded];
    while(stack.length) for(const id of children.get(stack.pop()!) ?? []) {
      if(!excluded.has(id)) { excluded.add(id); stack.push(id); }
    }
    return rows.filter(row => !row.postable && row.accountType===type && !excluded.has(row.id));
  },[rows,record,type]);
  function submit(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    const values=new FormData(e.currentTarget);
    void onSave({code:String(values.get("code")),nameEn:String(values.get("nameEn")),nameAr:String(values.get("nameAr")),
      parentId:parent || null,accountType:type,normalSide:String(values.get("normalSide")),postable:ledger,
      active:values.get("active")==="on",controlAccount:ledger && control,cashBank:ledger && cash});
  }
  return <form className="preview-form" onSubmit={submit} onChange={onChange}>
    <fieldset className="form-grid" disabled={disabled}>
      <div className="form-field"><label htmlFor="coa-id">{t.recordId}</label><input id="coa-id" readOnly value={record?.id ?? t.recordIdHint} /></div>
      <div className="form-field"><label htmlFor="coa-code">{t.accountCode}</label><input id="coa-code" required name="code" maxLength={40} dir="ltr" defaultValue={record?.code} /></div>
      <div className="form-field"><label htmlFor="coa-en">{t.accountName}</label><input id="coa-en" required name="nameEn" maxLength={160} defaultValue={record?.nameEn} /></div>
      <div className="form-field"><label htmlFor="coa-ar">{t.accountArabic}</label><input id="coa-ar" dir="rtl" lang="ar" name="nameAr" maxLength={160} defaultValue={record?.nameAr} /></div>
      <div className="form-field"><label htmlFor="coa-kind">{l("Account kind","صنف الحساب")}</label>
        <select id="coa-kind" value={kind} onChange={e => {setKind(e.target.value); if(e.target.value==="group"){setControl(false);setCash(false);}}}>
          <option value="group">{l("Account group","مجموعة حسابات")}</option><option value="ledger">{l("Ledger account","حساب أستاذ")}</option>
        </select></div>
      <div className="form-field"><label htmlFor="coa-type">{t.accountType}</label>
        <select id="coa-type" value={type} onChange={e => {setType(e.target.value);setParent("");}}>
          {accountTypes.map(value => <option key={value} value={value}>{typeLabel(t,value)}</option>)}
        </select></div>
      <div className="form-field"><label htmlFor="coa-parent">{l("Parent group","المجموعة الرئيسية")}</label>
        <select id="coa-parent" value={parent} onChange={e => setParent(e.target.value)}>
          <option value="">{l("Root account","حساب رئيسي")}</option>
          {availableParents.map(p => <option key={p.id} value={p.id}>{p.code} · {l(p.nameEn,p.nameAr || p.nameEn)}</option>)}
        </select></div>
      <div className="form-field"><label htmlFor="coa-side">{t.normalBalance}</label>
        <select id="coa-side" name="normalSide" required defaultValue={record?.normalSide ?? ""}>
          <option value="" disabled>{t.chooseBalance}</option><option value="Debit">{t.debitSide}</option><option value="Credit">{t.creditSide}</option>
        </select></div>
      <div className="form-field"><label htmlFor="coa-currency">{t.baseCurrency}</label><input id="coa-currency" readOnly value="KWD" /></div>
      <div className="form-field"><label htmlFor="coa-tax">{l("Tax treatment","المعاملة الضريبية")}</label><input id="coa-tax" readOnly value={t.notConfigured} /></div>
      <label className="coa-check"><input id="coa-active" name="active" type="checkbox" defaultChecked={record?.active ?? true} />{l("Active","نشط")}</label>
      <label className="coa-check"><input id="coa-control" type="checkbox" disabled={!ledger} checked={control} onChange={e => setControl(e.target.checked)} />{l("Control account","حساب مراقبة")}</label>
      <label className="coa-check"><input id="coa-cash" type="checkbox" disabled={!ledger} checked={cash} onChange={e => setCash(e.target.checked)} />{l("Cash / bank","نقد / بنك")}</label>
    </fieldset>
    <p className="preview-note">{l("Configuration only. Ledger posting, opening balances and mapping are pending.","إعداد فقط. الترحيل والأرصدة الافتتاحية والربط قيد التطوير.")}</p>
    <div className="form-footer">
      <button className="reset-button" type="button" disabled={disabled} onClick={onReset}>{l("Reset changes","إعادة ضبط")}</button>
      <button className="local-save" type="submit" disabled={disabled}>{l("Save account","حفظ الحساب")}</button>
    </div>
  </form>;
}
