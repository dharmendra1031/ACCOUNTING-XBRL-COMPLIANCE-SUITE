import { useState, type FormEvent } from "react";
import { PageHeading, Surface } from "../../components/ui/PreviewElements";
import type { Labels, Language } from "../../shared/i18n/translations";

type Entry = { id: string; parent: string; values: Record<string, string> };
const key = "keifac.local.organizations.v1";

function loadDirectory(): Entry[] | null {
  try {
    const data = JSON.parse(localStorage.getItem(key) ?? "[]");
    if (Array.isArray(data) && data.every(row => typeof row?.id === "string" &&
      typeof row.parent === "string" && typeof row.values === "object" && row.values &&
      Object.values(row.values).every(value => typeof value === "string"))) return data;
  } catch { /* Keep unavailable or damaged storage untouched. */ }
  return null;
}

export function CompanyAndBranchPage({ t, language }: { t: Labels; language: Language }) {
  const ar = language === "ar";
  const [rows, setRows] = useState(loadDirectory);
  const [company, setCompany] = useState("");
  const [branch, setBranch] = useState("");
  const [message, setMessage] = useState("");
  const unavailable = ar ? "تعذر الوصول إلى التخزين المحلي" : "Local storage unavailable";
  const current = rows?.find(row => row.id === company);
  const label = (row: Entry) => {
    const v = row.values;
    const en = row.parent ? v.branchNameEn : v.legalName;
    const arabic = row.parent ? v.branchNameAr : v.legalNameAr;
    return (ar ? arabic || en : en || arabic) + " · " + (row.parent ? v.branchCode : v.registrationNo);
  };

  function select(parent: string, id: string) {
    if (!parent) setCompany(id);
    setBranch(parent ? id : "");
    setMessage("");
  }

  function editor(parent: string, id: string, isBranch: boolean) {
    const items = rows?.filter(row => row.parent === parent && Boolean(parent) === isBranch) ?? [];
    const record = items.find(row => row.id === id);
    const disabled = !rows || (isBranch && !current);
    const title = isBranch ? t.branchDetails : t.companyDetails;
    const code = isBranch ? "branchCode" : "registrationNo";
    const create = isBranch ? (ar ? "فرع جديد" : "New branch") : (ar ? "شركة جديدة" : "New company");

    function save(event: FormEvent<HTMLFormElement>) {
      event.preventDefault();
      if (disabled || !rows) return;
      const values: Record<string, string> = {};
      new FormData(event.currentTarget).forEach((value, name) => { values[name] = String(value).trim(); });
      const name = isBranch ? values.branchNameEn || values.branchNameAr : values.legalName || values.legalNameAr;
      if (!name || !values[code] || (!isBranch && values.jurisdiction !== "KW")) {
        setMessage(ar ? "أدخل الاسم والرقم واختر الدولة للشركة" : "Enter a name and code or registration number. Choose Kuwait for a company.");
        return;
      }
      if (items.some(item => item.id !== id && item.values[code]?.toUpperCase() === values[code].toUpperCase())) {
        setMessage(ar ? "الرقم مستخدم بالفعل" : "Registration number or branch code already in use.");
        return;
      }
      try {
        if (JSON.stringify(loadDirectory()) !== JSON.stringify(rows)) {
          setMessage(ar ? "تغيرت البيانات. أعد تحميل الصفحة" : "Records changed. Reload before saving.");
          return;
        }
        const entry = { id: id || crypto.randomUUID(), parent, values };
        const next = record ? rows.map(row => row.id === id ? entry : row) : [...rows, entry];
        localStorage.setItem(key, JSON.stringify(next));
        setRows(next);
        if (isBranch) setBranch(entry.id);
        else setCompany(entry.id);
        setMessage((ar ? "تم الحفظ محلياً " : "Saved locally · ") + label(entry));
      } catch { setMessage(unavailable); }
    }

    return (
      <Surface title={title}>
        <div className="form-field">
          <label htmlFor={isBranch ? "branch-picker" : "company-picker"}>{title} ({items.length})</label>
          <select id={isBranch ? "branch-picker" : "company-picker"} value={id} disabled={disabled}
            onChange={event => select(parent, event.target.value)}>
            <option value="">{create}</option>
            {items.map(item => <option key={item.id} value={item.id}>{label(item)}</option>)}
          </select>
        </div>
        {isBranch && <p className="preview-note section-note">{current ? label(current) :
          ar ? "احفظ أو اختر شركة أولاً" : "Save or select a company first."}</p>}
        <form className="preview-form" key={JSON.stringify([parent, record])} onSubmit={save}>
          <fieldset disabled={disabled} className="form-grid">
            {isBranch ? <>
              <div className="form-field">
                <label htmlFor="branch-code">{t.branchCode}</label>
                <input id="branch-code" name="branchCode" defaultValue={record?.values.branchCode ?? ""} dir="ltr" maxLength={40} />
              </div>
              <div className="form-field">
                <label htmlFor="branch-name-en">{t.branchNameEn}</label>
                <input id="branch-name-en" name="branchNameEn" defaultValue={record?.values.branchNameEn ?? ""} maxLength={160} />
              </div>
              <div className="form-field">
                <label htmlFor="branch-name-ar">{t.branchNameAr}</label>
                <input id="branch-name-ar" name="branchNameAr" defaultValue={record?.values.branchNameAr ?? ""} lang="ar" dir="rtl" maxLength={160} />
              </div>
              <div className="form-field full-span">
                <label htmlFor="branch-address">{t.branchAddress}</label>
                <textarea id="branch-address" name="branchAddress" defaultValue={record?.values.branchAddress ?? ""} rows={2} maxLength={500} />
              </div>
            </> : <>
              <div className="form-field">
                <label htmlFor="company-name-en">{t.legalNameEn}</label>
                <input id="company-name-en" name="legalName" defaultValue={record?.values.legalName ?? ""} maxLength={200} autoComplete="organization" />
              </div>
              <div className="form-field">
                <label htmlFor="company-name-ar">{t.legalNameAr}</label>
                <input id="company-name-ar" name="legalNameAr" defaultValue={record?.values.legalNameAr ?? ""} lang="ar" dir="rtl" maxLength={200} />
              </div>
              <div className="form-field">
                <label htmlFor="registration-number">{t.registrationNo}</label>
                <input id="registration-number" name="registrationNo" defaultValue={record?.values.registrationNo ?? ""} dir="ltr" maxLength={60} />
              </div>
              <div className="form-field">
                <label htmlFor="jurisdiction">{t.jurisdiction}</label>
                <select id="jurisdiction" name="jurisdiction" defaultValue={record?.values.jurisdiction ?? ""}>
                  <option value="">{t.notConfigured}</option>
                  <option value="KW">{t.kuwait}</option>
                </select>
              </div>
              <div className="form-field">
                <label htmlFor="company-currency">{t.baseCurrency}</label>
                <input id="company-currency" readOnly value={"KWD"} />
              </div>
              <div className="form-field full-span">
                <label htmlFor="company-address">{t.legalAddress}</label>
                <textarea id="company-address" name="address" defaultValue={record?.values.address ?? ""} rows={2} maxLength={500} />
              </div>
            </>}
          </fieldset>
          <div className="form-footer">
            <button className="reset-button" type="reset" disabled={disabled} onClick={() => setMessage("")}>{t.clearPreview}</button>
            <button className="local-save" type="submit" disabled={disabled}>
              {record ? (ar ? "حفظ التعديلات" : "Save changes") : (ar ? "حفظ" : "Save")}
            </button>
          </div>
        </form>
      </Surface>
    );
  }

  return (
    <div className="local-directory">
      <PageHeading title={t.organization} preview={t.preview}
        subtitle={ar ? "بيانات تجريبية فقط. تحفظ على هذا المتصفح دون تسجيل دخول أو مزامنة." :
          "Use test data only. Saved in this browser without sign-in or cloud sync."} />
      <p role="status">{rows ? message : unavailable}</p>
      <div className="split-grid">
        {editor("", company, false)}
        {editor(company, branch, true)}
      </div>
    </div>
  );
}
