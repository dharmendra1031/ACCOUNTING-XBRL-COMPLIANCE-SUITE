import { useState } from "react";
import { NavLink } from "react-router";
import { PageHeading, Surface } from "../../components/ui/PreviewElements";
import { screenCatalog } from "../catalog/screenCatalog";
import { screenGroups } from "../catalog/screenGroups";
import type { Labels, Language } from "../../shared/i18n/translations";

export function OverviewPage({ t, language }: { t: Labels; language: Language }) {
  const [query, setQuery] = useState("");
  const term = query.trim().toLowerCase();
  const searchLabel = language === "en" ? "Search screens by name or ID" : "ابحث عن شاشة بالاسم أو الرقم";
  const matches = screenCatalog.filter(({ id, title }) =>
    [id, title.en, title.ar].some(value => value.toLowerCase().includes(term))
  );
  const quick = [
    { path: "/accounts", name: t.accounts, detail: t.accountsDetail, number: "004" },
    { path: "/journals", name: t.journals, detail: t.journalsDetail, number: "005" },
    { path: "/onboarding", name: t.onboarding, detail: t.onboardingDetail, number: "021" },
    { path: "/reports", name: language === "en" ? "Report centre" : "مركز التقارير", detail: language === "en" ? "Company-scoped financial reporting workspace" : "مساحة تقارير مالية ضمن نطاق الشركة", number: "020" },
  ];

  return (
    <>
      <PageHeading title={t.workspace} subtitle={t.catalogIndexHint} preview={t.preview} />
      <Surface title={t.quickAccess}>
        <div className="quick-grid">
          {quick.map((item) => (
            <NavLink className="quick-card" key={item.path} to={item.path}>
              <span className="quick-number">{item.number}</span>
              <strong>{item.name}</strong>
              <span className="muted">{item.detail}</span>
              <span className="link-label">{t.browse} {language === "en" ? "→" : "←"}</span>
            </NavLink>
          ))}
        </div>
      </Surface>
      <Surface title={t.catalogIndex}>
        <div className="screen-search">
          <input type="search" value={query} aria-label={searchLabel} placeholder={searchLabel}
            onChange={event => setQuery(event.target.value)} />
          <span aria-live="polite">{matches.length} / {screenCatalog.length}</span>
        </div>
        {!matches.length && <p>{language === "en" ? "No matching screens" : "لا توجد شاشات مطابقة"}</p>}
        <div className="catalog-directory">
          {screenGroups.map((group) => {
            const items = matches.filter((screen) => screen.group === group.key);
            if (!items.length) return null;
            return (
              <details key={group.key + term} open={term ? true : undefined} className="directory-group">
                <summary>{group.title[language]} <span>{items.length}</span></summary>
                <div className="directory-links">
                  {items.map((screen) => (
                    <NavLink key={screen.id} to={screen.route} className="directory-link">
                      <span className="quick-number">{screen.id}</span>
                      {screen.title[language]}
                    </NavLink>
                  ))}
                </div>
              </details>
            );
          })}
        </div>
      </Surface>
      <Surface title={t.gate}><p className="muted">{t.gateDetail}</p></Surface>
    </>
  );
}
