import { useState, type FormEvent } from "react";
import { EmptyState, PageHeading, Surface } from "../../components/ui/PreviewElements";
import type { Labels, Language } from "../../shared/i18n/translations";

type Company = { id: string; code: string; nameEn: string; nameAr: string };
type Fiscal = { id: string; companyId: string; code: string; startDate: string; endDate: string;
  version: string; fiscalYearId?: string; state?: string; pendingAction?: string };
type Props = { t: Labels; language: Language };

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

export function FiscalPeriodsPage({ t, language }: Props) {
  const l = (en: string, ar: string) => language === "ar" ? ar : en;
  const [session, setSession] = useState<{ token: string; companies: Company[] }>();
  const [busy, setBusy] = useState(false);
  const [company, setCompany] = useState("");
  const [years, setYears] = useState<Fiscal[]>([]);
  const [periods, setPeriods] = useState<Fiscal[]>([]);
  const [yearId, setYearId] = useState("");
  const [periodId, setPeriodId] = useState("");
  const [message, setMessage] = useState("");
  const [dirty, setDirty] = useState<"" | "year" | "period">("");
  const year = years.find(x => x.id === yearId);
  const period = periods.find(x => x.id === periodId && x.fiscalYearId === yearId);
  const visiblePeriods = periods.filter(x => x.fiscalYearId === yearId);
  const confirmDiscard = () => !dirty || window.confirm(l("Discard unsaved changes?", "هل تريد تجاهل التغييرات غير المحفوظة؟"));
  const reportError = (error: unknown) => {
    const code = error instanceof Error ? error.message : "";
    const messages: Record<string, string> = {
      OVERLAPPING_DATES: l("Date ranges overlap.", "نطاقات التواريخ متداخلة."),
      OUTSIDE_FISCAL_YEAR: l("Period must be inside its fiscal year.", "يجب أن تكون الفترة ضمن السنة المالية."),
      YEAR_HAS_PROTECTED_PERIODS: l("Year contains periods outside these dates or protected periods.", "توجد فترات خارج النطاق أو فترات محمية."),
      STALE_VERSION: l("Record changed. Refresh before editing.", "تغير السجل. حدّث البيانات قبل التعديل."),
      DUPLICATE_CODE_OR_REQUEST: l("Code or request already exists.", "الرمز أو الطلب موجود بالفعل."),
      PERIOD_PROTECTED: l("This period is protected.", "هذه الفترة محمية."),
      NO_OWN_PENDING_REQUEST: l("Only the requester may withdraw their pending request.", "يمكن لمقدم الطلب فقط سحب طلبه."),
      "403": l("Permission or administrator identity missing.", "الصلاحية أو هوية المسؤول غير متاحة.")
    };
    setMessage(messages[code] ?? l("Request failed. Check the connection and refresh before retrying.", "تعذر الطلب. تحقق من الاتصال وحدّث البيانات قبل إعادة المحاولة."));
  };
  async function connect(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const token = String(new FormData(event.currentTarget).get("token") ?? "").trim();
    event.currentTarget.reset();
    setBusy(true); setMessage("");
    try { setSession({ token, companies: await api<Company[]>(token, "") }); }
    catch (error) { reportError(error); }
    finally { setBusy(false); }
  }
  async function selectCompany(id: string) {
    if (!session || !confirmDiscard()) return;
    setBusy(true); setMessage(""); setCompany(""); setYearId(""); setPeriodId("");
    setYears([]); setPeriods([]); setDirty("");
    try {
      if (id) {
        const [y, p] = await Promise.all([
          api<Fiscal[]>(session.token, "/" + id + "/fiscal-years"),
          api<Fiscal[]>(session.token, "/" + id + "/fiscal-periods")
        ]);
        setYears(y); setPeriods(p); setCompany(id);
      }
    } catch (error) { reportError(error); }
    finally { setBusy(false); }
  }
  function selectYear(id: string) {
    if (!confirmDiscard()) return;
    setYearId(id); setPeriodId(""); setDirty(""); setMessage("");
  }
  function selectPeriod(id: string) {
    if (!confirmDiscard()) return;
    setPeriodId(id); setDirty(""); setMessage("");
  }
  async function save(event: FormEvent<HTMLFormElement>, isPeriod: boolean) {
    event.preventDefault();
    if (!session || !company || busy || (isPeriod && !year)) return;
    const record = isPeriod ? period : year;
    const data = new FormData(event.currentTarget);
    const payload = { code: String(data.get("code")), startDate: String(data.get("startDate")),
      endDate: String(data.get("endDate")), version: record?.version, fiscalYearId: isPeriod ? yearId : undefined };
    const path = "/" + company + (isPeriod ? "/fiscal-periods" : "/fiscal-years");
    setBusy(true); setMessage("");
    try {
      const saved = await api<Fiscal>(session.token, path + (record ? "/" + record.id : ""), record ? "PUT" : "POST", payload);
      const update = (rows: Fiscal[]) => [...rows.filter(x => x.id !== saved.id), saved].sort((a,b) => a.startDate.localeCompare(b.startDate));
      if (isPeriod) { setPeriods(update); setPeriodId(saved.id); }
      else { setYears(update); setYearId(saved.id); setPeriodId(""); }
      setDirty(""); setMessage(l("Saved on SQL Server.", "تم الحفظ على الخادم."));
    } catch (error) { reportError(error); }
    finally { setBusy(false); }
  }
  async function submitRequest(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!session || !company || !period || dirty || busy) return;
    const reason = String(new FormData(event.currentTarget).get("reason") ?? "");
    const action = period.pendingAction ? "Withdraw" : period.state === "Closed" ? "Reopen" : "Lock";
    setBusy(true); setMessage("");
    try {
      const saved = await api<Fiscal>(session.token, "/" + company + "/fiscal-periods/" + period.id + "/requests", "POST",
        { action, reason, version: period.version });
      setPeriods(rows => rows.map(x => x.id === saved.id ? saved : x));
      setMessage(action === "Withdraw" ? l("Request withdrawn.", "تم سحب الطلب.") :
        l("Request recorded. Financial state unchanged; approval is required.", "تم تسجيل الطلب. الحالة المالية لم تتغير؛ يلزم اعتماد."));
    } catch (error) { reportError(error); }
    finally { setBusy(false); }
  }

  function editor(isPeriod: boolean) {
    const record = isPeriod ? period : year;
    const prefix = isPeriod ? "period" : "year";
    const protectedPeriod = isPeriod && !!record && (record.state !== "Open" || !!record.pendingAction);
    const disabled = busy || !company || (isPeriod && !year) || (!!dirty && dirty !== prefix);
    return (
      <Surface title={isPeriod ? t.fiscalPeriodDetails : t.fiscalYear}>
        <div className="form-field">
          <label htmlFor={prefix + "-select"}>{l("Select record", "اختر السجل")}</label>
          <select id={prefix + "-select"} disabled={disabled} value={record?.id ?? ""}
            onChange={e => isPeriod ? selectPeriod(e.target.value) : selectYear(e.target.value)}>
            <option value="">{isPeriod ? l("New period", "فترة جديدة") : l("New fiscal year", "سنة مالية جديدة")}</option>
            {(isPeriod ? visiblePeriods : years).map(row => <option key={row.id} value={row.id}>{row.code} · {row.startDate} — {row.endDate}</option>)}
          </select>
        </div>
        <form key={prefix + (record?.id ?? "") + (record?.version ?? "") + company + yearId}
          className="preview-form" onSubmit={e => save(e, isPeriod)} onChange={() => setDirty(prefix)}>
          <fieldset className="form-grid" disabled={disabled || protectedPeriod}>
            <div className="form-field"><label htmlFor={prefix + "-id"}>{t.recordId}</label>
              <input id={prefix + "-id"} readOnly value={record?.id ?? t.recordIdHint} /></div>
            <div className="form-field"><label htmlFor={prefix + "-code"}>{l("Code / name", "الرمز / الاسم")}</label>
              <input id={prefix + "-code"} name="code" required maxLength={40} defaultValue={record?.code} /></div>
            <div className="form-field"><label htmlFor={prefix + "-start"}>{t.periodStart}</label>
              <input id={prefix + "-start"} name="startDate" type="date" required defaultValue={record?.startDate}
                min={isPeriod ? year?.startDate : undefined} max={isPeriod ? year?.endDate : undefined} /></div>
            <div className="form-field"><label htmlFor={prefix + "-end"}>{t.periodEnd}</label>
              <input id={prefix + "-end"} name="endDate" type="date" required defaultValue={record?.endDate}
                min={isPeriod ? year?.startDate : undefined} max={isPeriod ? year?.endDate : undefined} /></div>
          </fieldset>
          <div className="form-footer">
            <button type="reset" className="reset-button" disabled={disabled || protectedPeriod} onClick={() => setDirty("")}>{l("Reset changes", "إعادة ضبط")}</button>
            <button type="submit" className="local-save" disabled={disabled || protectedPeriod}>{l("Save", "حفظ")}</button>
          </div>
        </form>
        {isPeriod && period && <>
          <p>{t.periodStatus} · {period.state === "Open" ? l("Open", "مفتوحة") : period.state === "Closed" ? l("Closed", "مغلقة") : period.state}</p>
          {period.pendingAction && <p className="preview-note">{l("Pending request", "طلب قيد الانتظار")} · {period.pendingAction === "Lock" ? l("Lock", "إغلاق") : l("Reopen", "إعادة فتح")}</p>}
          {(period.pendingAction || period.state === "Open" || period.state === "Closed") && (
            <form key={period.id + period.version} className="form-field" onSubmit={submitRequest}>
              <label htmlFor="period-reason">{l("Reason", "السبب")}</label>
              <textarea id="period-reason" name="reason" required maxLength={500} rows={2} />
              <button className="reset-button" disabled={busy || !!dirty} type="submit">{period.pendingAction ? l("Withdraw request", "سحب الطلب") :
                period.state === "Closed" ? l("Request reopening", "طلب إعادة فتح") : l("Request lock", "طلب إغلاق")}</button>
              <p className="preview-note">{l("Approval and posting controls are pending. A request does not change financial state.", "الاعتماد وضوابط الترحيل قيد التطوير. الطلب لا يغير الحالة المالية.")}</p>
            </form>
          )}
        </>}
      </Surface>
    );
  }
  return <div className="fiscal-workspace">
    <PageHeading title={t.periods} preview={session ? l("Development workspace", "مساحة التطوير") : t.preview}
      subtitle={l("Company fiscal calendar · functional currency KWD", "التقويم المالي للشركة · الدينار الكويتي")} />
    {!session ? <Surface title={l("Connect to SQL Server via API", "الاتصال بالخادم")}>
      <form className="form-field" onSubmit={connect}>
        <label htmlFor="fiscal-token">{l("Tenant admin access token", "رمز وصول المسؤول")}</label>
        <input type="password" id="fiscal-token" name="token" required autoComplete="off" />
        <button className="local-save" disabled={busy}>{l("Connect", "اتصال")}</button>
      </form>
    </Surface> : <Surface title={t.organization}>
      <div className="form-field">
        <label htmlFor="fiscal-company">{t.company}</label>
        <select id="fiscal-company" disabled={busy} value={company} onChange={e => selectCompany(e.target.value)}>
          <option value="">{l("Select company", "اختر الشركة")}</option>
          {session.companies.map(c => <option key={c.id} value={c.id}>{(language === "ar" ? c.nameAr || c.nameEn : c.nameEn || c.nameAr)} · {c.code}</option>)}
        </select>
      </div>
      <div className="form-footer">
        <button className="reset-button" disabled={busy || !company} onClick={() => selectCompany(company)}>{l("Refresh", "تحديث")}</button>
        <button className="reset-button" disabled={busy} onClick={() => { if (confirmDiscard()) { setSession(undefined); setCompany(""); setYears([]); setPeriods([]); setYearId(""); setPeriodId(""); setDirty(""); setMessage(""); } }}>{l("Disconnect", "قطع الاتصال")}</button>
      </div>
    </Surface>}
    <p role="status">{busy ? l("Working…", "جارٍ العمل…") : message}</p>
    <div className="split-grid">{editor(false)}{editor(true)}</div>
    {!company && <Surface title={t.fiscalPeriodList}><EmptyState title={t.empty} description={t.noFiscalPeriods} /></Surface>}
  </div>;
}
