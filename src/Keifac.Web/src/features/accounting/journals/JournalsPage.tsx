import { useState, type FormEvent } from "react";
import { EmptyState, PageHeading, Surface } from "../../../components/ui/PreviewElements";
import { RecordIdField } from "../../../components/ui/RecordIdField";
import type { Labels, Language } from "../../../shared/i18n/translations";
import { formatFils, sumLines } from "./journalMoney";

type Named = { id:string;code:string;nameEn:string;nameAr:string };
type Account=Named & {postable:boolean;active:boolean;controlAccount:boolean};
type Period={id:string;code:string;startDate:string;endDate:string;state:string};
type Summary={id:string;periodId:string;branchId:string|null;postingDate:string;voucherType:string;memo:string;
  total:string;version:string;status:string;journalNumber:string|null};
type Line={accountId:string;debit:string;credit:string;memo:string};
type Detail={header:Summary;lines:Line[]};
type Workflow={allowedActions:string[];decisions:{action:string;actor:string;reason:string;changedAt:string;toVersion:string}[];policy:string};
type Masters={branches:Named[];accounts:Account[];periods:Period[];drafts:Summary[]};
type Props={t:Labels;language:Language};
type Translate=(en:string,ar:string)=>string;
const types=["Journal","Opening","Adjustment","Accrual","Prepayment","Depreciation"];
const arabicTypes=["يومية","افتتاحي","تسوية","استحقاق","دفعة مقدمة","إهلاك"];
const emptyLine=():Line=>({accountId:"",debit:"0.000",credit:"0.000",memo:""});

async function api<T>(token:string,path:string,method="GET",body?:object):Promise<T> {
  if(!window.isSecureContext) throw new Error("SECURE_CONTEXT_REQUIRED");
  const response=await fetch("/api/v1/companies"+path,{method,redirect:"error",cache:"no-store",
    headers:{Authorization:"Bearer "+token,"Content-Type":"application/json"},body:body&&JSON.stringify(body)});
  if(!response.ok) {
    const reason=await response.json().catch(()=>null);
    throw new Error(typeof reason==="string"?reason:String(response.status));
  }
  return response.json();
}
export function JournalsPage({t,language}:Props) {
  const l:Translate=(en,ar)=>language==="ar"?ar:en;
  const [session,setSession]=useState<{token:string;companies:Named[]}>();
  const [company,setCompany]=useState("");
  const [masters,setMasters]=useState<Masters>();
  const [detail,setDetail]=useState<Detail>();
  const [workflow,setWorkflow]=useState<Workflow>();
  const [busy,setBusy]=useState(false);
  const [dirty,setDirty]=useState(false);
  const [message,setMessage]=useState("");
  const [editorKey,setEditorKey]=useState(0);
  const label=(row:Named)=>l(row.nameEn,row.nameAr||row.nameEn);
  const discard=()=>!dirty||window.confirm(l("Discard unsaved changes? If a save response was lost, refresh and check drafts first.","هل تريد تجاهل التغييرات؟ تحقق من المسودات أولاً إذا فقدت نتيجة الحفظ."));
  function report(error:unknown) {
    const code=error instanceof Error?error.message:"";
    const descriptions:Record<string,string>={
      INVALID_HEADER:l("Check voucher header and line count.","تحقق من بيانات القيد وعدد السطور."),
      INVALID_LINE:l("Each line must have one positive debit or credit, with at most three decimal places.","لكل سطر مبلغ مدين أو دائن موجب حتى ثلاث منازل عشرية."),
      UNBALANCED:l("Debit and credit totals must match exactly.","يجب أن يتساوى مجموع المدين والدائن."),
      INVALID_LEDGER:l("One or more ledger accounts are inactive or invalid. Refresh the master data.","حساب أستاذ غير صالح أو غير نشط. حدّث البيانات."),
      PERIOD_NOT_OPEN_OR_DATE:l("Choose an open period containing the posting date.","اختر فترة مفتوحة تشمل تاريخ القيد."),
      INVALID_BRANCH:l("Branch is invalid for this company.","الفرع غير صالح لهذه الشركة."),
      STALE_VERSION:l("Draft changed. Refresh and reopen before editing.","تغيرت المسودة. حدّثها وأعد فتحها."),
      REQUEST_PAYLOAD_CONFLICT:l("This save key was already used with different data. Refresh and inspect drafts.","استُخدم مفتاح الحفظ لبيانات مختلفة. حدّث المسودات."),
      "403":l("Administrator identity or permission missing.","هوية المسؤول أو الصلاحية غير متاحة.")
    };
    setMessage(descriptions[code]??l("Request failed. Retry with unchanged values or refresh to check saved drafts.","تعذر الطلب. أعد المحاولة بالقيم نفسها أو حدّث المسودات للتحقق."));
  }
  async function connect(event:FormEvent<HTMLFormElement>) {
    event.preventDefault();const token=String(new FormData(event.currentTarget).get("token")??"").trim();
    event.currentTarget.reset();setBusy(true);setMessage("");
    try{setSession({token,companies:await api<Named[]>(token,"")});}catch(error){report(error);}finally{setBusy(false);}
  }
  async function loadWorkflow(token:string,id:string,journalId:string) {
    setWorkflow(undefined);
    try {setWorkflow(await api<Workflow>(token,"/"+id+"/journals/"+journalId+"/workflow"));}
    catch(error){if(!(error instanceof Error)||error.message!=="404") report(error);}
  }
  async function openCompany(id:string) {
    if(!session||!discard())return;
    setBusy(true);setCompany("");setMasters(undefined);setDetail(undefined);setWorkflow(undefined);setDirty(false);setMessage("");
    try{if(id){
      const root="/"+id;
      const [branches,accounts,periods,drafts]=await Promise.all([
        api<Named[]>(session.token,root+"/branches"),api<Account[]>(session.token,root+"/accounts"),
        api<Period[]>(session.token,root+"/fiscal-periods"),api<Summary[]>(session.token,root+"/journals")]);
      setMasters({branches,accounts,periods,drafts});setCompany(id);setEditorKey(key=>key+1);
    }}catch(error){report(error);}finally{setBusy(false);}
  }
  async function selectDraft(id:string) {
    if(!session||!company||!discard())return;
    setBusy(true);setMessage("");
    try{setDetail(id?await api<Detail>(session.token,"/"+company+"/journals/"+id):undefined);
      setWorkflow(undefined);if(id)await loadWorkflow(session.token,company,id);
      setDirty(false);setEditorKey(key=>key+1);}catch(error){report(error);}finally{setBusy(false);}
  }
  async function save(payload:object) {
    if(!session||!company||!masters||busy)return;
    setBusy(true);setMessage("");
    try {
      const path="/"+company+"/journals"+(detail?"/"+detail.header.id:"");
      const saved=await api<Detail>(session.token,path,detail?"PUT":"POST",{...payload,version:detail?.header.version});
      setDetail(saved);setMasters({...masters,drafts:[saved.header,...masters.drafts.filter(d=>d.id!==saved.header.id)]});
      setDirty(false);setEditorKey(key=>key+1);setMessage(l("Balanced journal draft saved on SQL Server.","تم حفظ مسودة القيد المتوازن على الخادم."));
      await loadWorkflow(session.token,company,saved.header.id);
    }catch(error){report(error);}finally{setBusy(false);}
  }
  async function decide(event:FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if(!session||!company||!masters||!detail||busy||dirty)return;
    const action=((event.nativeEvent as SubmitEvent).submitter as HTMLButtonElement | null)?.value;
    if(!action||!workflow?.allowedActions.includes(action))return;
    const reason=String(new FormData(event.currentTarget).get("reason")??"");
    setBusy(true);setMessage("");
    try{
      const saved=await api<Detail>(session.token,"/"+company+"/journals/"+detail.header.id+"/"+action,"POST",{version:detail.header.version,reason});
      setDetail(saved);setMasters({...masters,drafts:[saved.header,...masters.drafts.filter(d=>d.id!==saved.header.id)]});
      setEditorKey(key=>key+1);setMessage(l("Exercise decision recorded.","تم تسجيل قرار الاختبار."));
      await loadWorkflow(session.token,company,saved.header.id);
    }catch(error){report(error);}finally{setBusy(false);}
  }
  const actionLabel=(value:string)=>({submit:l("Submit for test approval","إرسال لاعتماد الاختبار"),approve:l("Approve test journal","اعتماد قيد الاختبار"),reject:l("Request changes","طلب تعديلات"),post:l("Post to test ledger","ترحيل إلى دفتر الاختبار")} as Record<string,string>)[value]??value;
  const stateLabel=(value:string)=>({Draft:l("Draft","مسودة"),PendingApproval:l("Pending approval","بانتظار الاعتماد"),ChangesRequested:l("Changes requested","تعديلات مطلوبة"),Approved:l("Approved","معتمد"),Posted:l("Posted in exercise","مرحل للاختبار")} as Record<string,string>)[value]??value;
  return <div className="journal-workspace">
    <PageHeading title={t.journals} subtitle={l("Balanced KWD voucher drafts · three decimal places","مسودات قيود متوازنة بالدينار الكويتي · ثلاث منازل عشرية")}
      preview={session?l("Development workspace","مساحة التطوير"):t.preview}/>
    {!session?<Surface title={l("Connect to SQL Server via API","الاتصال بالخادم")}>
      <form className="form-field" onSubmit={connect}>
        <label htmlFor="journal-token">{l("Tenant admin access token","رمز وصول المسؤول")}</label>
        <input id="journal-token" name="token" type="password" autoComplete="off" required/>
        <button className="local-save" disabled={busy}>{l("Connect","اتصال")}</button>
      </form>
    </Surface>:<Surface title={t.organization}>
      <div className="form-grid">
        <div className="form-field"><label htmlFor="journal-company">{t.company}</label>
          <select id="journal-company" value={company} disabled={busy} onChange={e=>openCompany(e.target.value)}>
            <option value="">{l("Select company","اختر الشركة")}</option>
            {session.companies.map(c=><option value={c.id} key={c.id}>{label(c)} · {c.code}</option>)}
          </select></div>
        <div className="form-field"><label htmlFor="journal-select">{l("Saved drafts","المسودات المحفوظة")}</label>
          <select id="journal-select" disabled={!company||busy} value={detail?.header.id??""} onChange={e=>selectDraft(e.target.value)}>
            <option value="">{l("New voucher draft","مسودة قيد جديدة")}</option>
            {masters?.drafts.map(d=><option key={d.id} value={d.id}>#{d.id} · {d.postingDate} · {d.total} KWD · {stateLabel(d.status)}</option>)}
          </select></div>
      </div>
      <div className="form-footer">
        <button className="reset-button" disabled={busy||!company} onClick={()=>selectDraft("")}>{l("New draft","مسودة جديدة")}</button>
        <button className="reset-button" disabled={busy||!company} onClick={()=>openCompany(company)}>{l("Refresh","تحديث")}</button>
        <button className="reset-button" disabled={busy} onClick={()=>{if(discard()){
          setSession(undefined);setCompany("");setMasters(undefined);setDetail(undefined);setDirty(false);setMessage("");
        }}}>{l("Disconnect","قطع الاتصال")}</button>
      </div>
    </Surface>}
    {message&&<p role="status" className="journal-message">{message}</p>}
    {session&&masters&&company?<Editor key={company+":"+editorKey} t={t} l={l} masters={masters} detail={detail} busy={busy || !!detail && !["Draft","ChangesRequested"].includes(detail.header.status)} onDirty={()=>setDirty(true)} onSave={save}/>:<>
      <Surface title={t.journalHeader}><div className="detail-grid"><RecordIdField t={t}/><div className="readonly-field">
        <span className="field-label">{t.voucherNo}</span><span className="readonly-value">{t.assignedOnIssue}</span></div></div></Surface>
      <Surface title={t.journalLines}><div className="table-scroll" role="region" aria-label={t.journalLines} tabIndex={0}>
        <table><thead><tr><th>{t.account}</th><th className="amount">{t.debit}</th><th className="amount">{t.credit}</th></tr></thead><tbody/></table></div>
        <EmptyState title={t.empty} description={t.journalEmpty}/><div className="ledger-footer"><span>{t.difference}</span><strong>{t.noAmount}</strong></div>
      </Surface>
    </>}
    {detail&&workflow&&<Surface title={l("Isolated approval and posting exercise","اختبار الاعتماد والترحيل المعزول")}>
      <p className="preview-note">{l("Test database only. No production posting.","قاعدة اختبار فقط. لا ترحيل إنتاجي.")}</p>
      <p>{l("Status","الحالة")} · {stateLabel(detail.header.status)}</p>
      {detail.header.journalNumber&&<p>{l("Test voucher number","رقم قيد الاختبار")} · {detail.header.journalNumber}</p>}
      {!!workflow.allowedActions.length&&<form key={detail.header.id+":"+detail.header.version} className="form-field" onSubmit={decide}>
        <label htmlFor="journal-decision-reason">{l("Decision reason","سبب القرار")}</label>
        <textarea id="journal-decision-reason" name="reason" required maxLength={500} rows={2}/>
        <div className="form-footer">{workflow.allowedActions.map(action=><button key={action} type="submit" value={action} className="local-save" disabled={busy||dirty}>{actionLabel(action)}</button>)}</div>
      </form>}
      {workflow.decisions.map(d=><p key={d.toVersion} className="preview-note">{actionLabel(d.action)} · {d.actor} · {d.reason} · {d.changedAt}</p>)}
    </Surface>}
  </div>;
}
type EditLine=Line&{key:string};
function Editor({t,l,masters,detail,busy,onDirty,onSave}:{t:Labels;l:Translate;masters:Masters;detail?:Detail;busy:boolean;onDirty:()=>void;onSave:(body:object)=>Promise<void>}) {
  const [requestId]=useState(()=>crypto.randomUUID());
  const [period,setPeriod]=useState(detail?.header.periodId??"");
  const [date,setDate]=useState(detail?.header.postingDate??"");
  const [lines,setLines]=useState<EditLine[]>(()=>(detail?.lines??[emptyLine(),emptyLine()]).map(line=>({...line,key:crypto.randomUUID()})));
  const totals=sumLines(lines);
  const activePeriod=masters.periods.find(p=>p.id===period&&p.state==="Open");
  const eligible=new Set(masters.accounts.filter(a=>a.active&&a.postable).map(a=>a.id));
  const valid=totals.valid&&lines.every(line=>eligible.has(line.accountId))&&!!activePeriod&&date>=activePeriod.startDate&&date<=activePeriod.endDate;
  const change=(index:number,field:keyof Line,value:string)=>{setLines(old=>old.map((line,i)=>i===index?{...line,[field]:value}:line));onDirty();};
  function submit(event:FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if(!valid||busy)return;
    const values=new FormData(event.currentTarget);
    void onSave({requestId,periodId:period,postingDate:date,branchId:String(values.get("branch")??"")||null,
      voucherType:String(values.get("type")),memo:String(values.get("memo")),lines:lines.map(({accountId,debit,credit,memo})=>({accountId,debit,credit,memo}))});
  }
  return <form onSubmit={submit} onChange={onDirty}>
    <Surface title={t.journalHeader}>
      <fieldset className="form-grid" disabled={busy}>
        <div className="form-field"><label htmlFor="journal-id">{t.recordId}</label><input id="journal-id" readOnly value={detail?.header.id??t.recordIdHint}/></div>
        <div className="form-field"><label htmlFor="journal-number">{t.voucherNo}</label><input id="journal-number" readOnly value={detail?.header.journalNumber??t.assignedOnIssue}/></div>
        <div className="form-field"><label htmlFor="journal-type">{l("Voucher type","نوع القيد")}</label>
          <select id="journal-type" name="type" defaultValue={detail?.header.voucherType??"Journal"}>{types.map((type,i)=><option key={type} value={type}>{l(type,arabicTypes[i])}</option>)}</select></div>
        <div className="form-field"><label htmlFor="journal-branch">{l("Branch (optional)","الفرع (اختياري)")}</label>
          <select name="branch" id="journal-branch" defaultValue={detail?.header.branchId??""}><option value="">{l("Company-wide","على مستوى الشركة")}</option>
            {masters.branches.map(b=><option key={b.id} value={b.id}>{b.code} · {l(b.nameEn,b.nameAr||b.nameEn)}</option>)}</select></div>
        <div className="form-field"><label htmlFor="journal-period">{l("Accounting period","الفترة المحاسبية")}</label>
          <select id="journal-period" value={period} onChange={e=>setPeriod(e.target.value)} required>
            <option value="">{l("Select open period","اختر فترة مفتوحة")}</option>
            {masters.periods.filter(p=>p.state==="Open"||p.id===period).map(p=><option key={p.id} value={p.id} disabled={p.state!=="Open"}>{p.code} · {p.startDate} — {p.endDate}</option>)}</select></div>
        <div className="form-field"><label htmlFor="journal-date">{l("Accounting date","تاريخ القيد")}</label>
          <input id="journal-date" type="date" required value={date} min={activePeriod?.startDate} max={activePeriod?.endDate} onChange={e=>setDate(e.target.value)}/></div>
        <div className="form-field full-span"><label htmlFor="journal-memo">{l("Narration","البيان")}</label><textarea id="journal-memo" name="memo" maxLength={500} rows={2} defaultValue={detail?.header.memo??""}/></div>
      </fieldset>
    </Surface>
    <Surface title={t.journalLines}>
      <fieldset disabled={busy}>
        <div className="table-scroll" role="region" aria-label={t.journalLines} tabIndex={0}>
          <table className="journal-edit-table"><thead><tr><th>{t.account}</th><th>{t.debit}</th><th>{t.credit}</th><th>{l("Memo","البيان")}</th><th>{l("Action","الإجراء")}</th></tr></thead>
            <tbody>{lines.map((line,i)=><tr key={line.key}>
              <td><select aria-label={t.account+" "+(i+1)} value={line.accountId} required onChange={e=>change(i,"accountId",e.target.value)}>
                <option value="">{l("Select ledger","اختر حساب أستاذ")}</option>
                {masters.accounts.filter(a=>eligible.has(a.id)||a.id===line.accountId).map(a=><option key={a.id} value={a.id} disabled={!eligible.has(a.id)}>
                  {a.code} · {l(a.nameEn,a.nameAr||a.nameEn)}{a.controlAccount?l(" (control)"," (مراقبة)"):""}
                </option>)}</select></td>
              <td><input aria-label={t.debit+" "+(i+1)} inputMode="decimal" dir="ltr" maxLength={20} value={line.debit} onChange={e=>change(i,"debit",e.target.value)}/></td>
              <td><input aria-label={t.credit+" "+(i+1)} inputMode="decimal" dir="ltr" maxLength={20} value={line.credit} onChange={e=>change(i,"credit",e.target.value)}/></td>
              <td><input aria-label={l("Memo","البيان")+" "+(i+1)} maxLength={500} value={line.memo} onChange={e=>change(i,"memo",e.target.value)}/></td>
              <td><button className="reset-button" type="button" disabled={lines.length<=2} onClick={()=>{setLines(old=>old.filter((_,n)=>i!==n));onDirty();}}>{l("Remove","حذف")}</button></td>
            </tr>)}</tbody>
          </table>
        </div>
        <button className="reset-button" type="button" disabled={lines.length>=500} onClick={()=>{setLines(old=>[...old,{...emptyLine(),key:crypto.randomUUID()}]);onDirty();}}>{l("Add line","إضافة سطر")}</button>
      </fieldset>
      <div className="journal-totals" aria-live="polite">
        <span>{t.debit}<strong id="total-debit" dir="ltr">{formatFils(totals.debit)}</strong></span>
        <span>{t.credit}<strong id="total-credit" dir="ltr">{formatFils(totals.credit)}</strong></span>
        <span>{t.difference}<strong id="total-difference" dir="ltr">{formatFils(totals.debit-totals.credit)}</strong></span>
      </div>
      <p className="preview-note">{valid?l("Balanced and ready to save as a draft.","متوازن وجاهز لحفظ المسودة."):l("Select valid accounts and an open period. Each line must have one positive side and totals must match.","اختر حسابات صالحة وفترة مفتوحة. يجب أن يتساوى المدين والدائن.")}</p>
      <div className="form-footer"><p>{l("Draft only · no issued number or GL posting.","مسودة فقط · لا رقم إصدار أو ترحيل.")}</p>
        <button className="local-save" disabled={busy||!valid} type="submit">{l("Save draft","حفظ المسودة")}</button></div>
    </Surface>
  </form>;
}
