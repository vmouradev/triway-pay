namespace Triway.Pay.App;

internal static class AppStyles
{
    public const string Css = """
:root { color-scheme: dark;
  --bg: #0B0B10; --sidebar: #0E0E14; --card: #12121A; --head: #101017; --raised: #17171F;
  --border: #1E1E28; --border-strong: #2A2A36; --input: #64647C;
  --fg: #EDEDF3; --muted: #9A9AAE; --subtle: #8A8AA0;
  --primary: #7C3AED; --primary-hover: #6D28D9; --primary-fg: #FFFFFF;
  --link: #C4B5FD; --link-hover: #DDD6FE; --accent-soft: #1C1730; --accent-border: #2E2450; --ring: #A78BFA;
  --success: #4ADE80; --success-soft: #0F2418; --success-border: #16391F;
  --warning: #FBBF24; --warning-soft: #241D0B; --warning-border: #3A2E10;
  --danger: #F87171; --danger-soft: #2A1214; --danger-border: #44191C;
  --info: #93C5FD; --info-soft: #0F1B2D; --info-border: #1C2F4A;
  --mono: ui-monospace, "JetBrains Mono", SFMono-Regular, Consolas, monospace;
  --radius: 12px; --sidebar-w: 248px }
* { box-sizing: border-box }
html { background: var(--bg) }
body { margin: 0; background: var(--bg); color: var(--fg); font: 14px/1.5 Inter, system-ui, -apple-system, "Segoe UI", sans-serif; -webkit-font-smoothing: antialiased }
h1, h2, h3, p { margin: 0 }
h1, h2 { text-wrap: balance }
a { color: var(--link); text-decoration: none }
a:hover { color: var(--link-hover); text-decoration: underline; text-underline-offset: .2em }
::selection { background: #4C1D95; color: #fff }
:focus-visible { outline: 2px solid var(--ring); outline-offset: 2px; border-radius: 6px }
svg { flex-shrink: 0 }
button, select, input { font: inherit; color: var(--fg) }
.skip { position: absolute; top: -10rem; left: .5rem; z-index: 60; background: var(--fg); color: var(--bg); padding: .6rem .9rem; border-radius: 8px }
.skip:focus { top: .5rem }

/* Shell */
.app-shell { display: flex; min-height: 100vh }
.menu-state { position: absolute; opacity: 0; width: 1px; height: 1px; pointer-events: none }
.sidebar { position: fixed; inset: 0 auto 0 0; width: var(--sidebar-w); z-index: 30; display: flex; flex-direction: column; gap: 2px; padding: 20px 14px 16px; background: var(--sidebar); border-right: 1px solid var(--border); overflow-y: auto }
.brand { display: block; padding: 2px 8px 18px }
.brand img { display: block; width: 168px; height: auto }
.brand:hover { text-decoration: none }
nav { display: flex; flex-direction: column; gap: 2px }
.nav-label { padding: 14px 10px 6px; font-size: 11px; font-weight: 600; letter-spacing: .08em; text-transform: uppercase; color: var(--subtle) }
.nav-label:first-child { padding-top: 4px }
.nav-item { display: flex; align-items: center; gap: 10px; min-height: 36px; padding: 0 10px; border-radius: 8px; color: #A1A1B5; font-size: 14px; transition: background .15s, color .15s }
.nav-item:hover { background: var(--raised); color: var(--fg); text-decoration: none }
.nav-item svg { width: 16px; height: 16px }
.nav-item[aria-current="page"] { background: var(--accent-soft); color: #F5F3FF; font-weight: 500 }
.nav-item[aria-current="page"] svg { color: var(--ring) }
.sidebar-bottom { margin-top: auto; padding-top: 24px }
.sandbox-card { display: flex; gap: 10px; padding: 12px; border: 1px solid var(--border); border-radius: 10px; background: var(--card) }
.sandbox-card svg { width: 16px; height: 16px; color: var(--warning); margin-top: 2px }
.sandbox-card strong { display: block; font-size: 13px; font-weight: 600 }
.sandbox-card p { margin-top: 2px; font-size: 12px; color: var(--muted) }
.main-column { flex: 1; min-width: 0; margin-left: var(--sidebar-w); display: flex; flex-direction: column }
.topbar { position: sticky; top: 0; z-index: 20; height: 56px; display: flex; align-items: center; justify-content: space-between; gap: 16px; padding: 0 32px; background: rgba(11, 11, 16, .86); backdrop-filter: blur(8px); border-bottom: 1px solid var(--border) }
.breadcrumb { display: flex; align-items: center; gap: 8px; min-width: 0; font-size: 13px; color: var(--subtle) }
.breadcrumb strong { color: var(--fg); font-weight: 500; white-space: nowrap; overflow: hidden; text-overflow: ellipsis }
.breadcrumb .sep { color: #4A4A5C }
.menu-button, .mobile-brand-mark { display: none }
.topbar-right { display: flex; align-items: center; gap: 12px; flex-shrink: 0 }
.topbar-right form { margin: 0 }
.session-label { font-size: 13px; color: #A1A1B5 }
.environment-label { font-size: 12px; font-weight: 500; color: var(--warning); background: var(--warning-soft); border: 1px solid var(--warning-border); padding: 2px 9px; border-radius: 999px }
.main-content { width: 100%; max-width: 1180px; padding: 32px; flex: 1; display: flex; flex-direction: column; gap: 20px }
.page-heading { display: flex; flex-direction: column; gap: 4px }
.page-heading h1 { font-size: 24px; font-weight: 600; letter-spacing: -.02em; line-height: 1.25 }
.page-heading p, .main-content > p { font-size: 13px; color: var(--muted) }
.main-footer { padding: 16px 32px; border-top: 1px solid var(--border); font-size: 12px; color: var(--subtle); display: flex; align-items: center; gap: 8px }
.main-footer svg { width: 14px; height: 14px }

/* Botões e formulários */
button, .button { display: inline-flex; align-items: center; justify-content: center; gap: 6px; min-height: 36px; padding: 0 14px; border-radius: 8px; border: 1px solid var(--primary); background: var(--primary); color: var(--primary-fg); font-size: 13px; font-weight: 500; cursor: pointer; transition: background .15s, border-color .15s }
button:hover { background: var(--primary-hover); border-color: var(--primary-hover) }
button.btn-outline, .pager { background: transparent; border: 1px solid var(--border-strong); color: var(--fg); min-height: 32px; padding: 0 12px; border-radius: 8px; font-size: 13px; display: inline-flex; align-items: center; gap: 6px }
button.btn-outline:hover, .pager:hover { background: var(--raised); color: var(--fg); text-decoration: none }
select { min-height: 36px; min-width: 200px; max-width: 100%; padding: 0 12px; border-radius: 8px; border: 1px solid var(--input); background: var(--sidebar); font-size: 13px }
label { font-size: 13px; color: #B4B4C6 }
.filter-panel { display: flex; flex-wrap: wrap; align-items: center; gap: 10px; padding: 14px 20px; border-bottom: 1px solid var(--border) }
.filter-field { display: flex; align-items: center; gap: 10px; flex-wrap: wrap }
.filter-clear { display: inline-flex; align-items: center; min-height: 36px; padding: 0 10px; border-radius: 8px; color: #A1A1B5; font-size: 13px }
.filter-clear:hover { background: var(--raised); color: var(--fg); text-decoration: none }

/* Painéis */
section, .panel { background: var(--card); border: 1px solid var(--border); border-radius: var(--radius); overflow-wrap: anywhere }
section { padding: 18px 20px }
section > h2, section h2 { font-size: 15px; font-weight: 600 }
section p { color: var(--muted); font-size: 13px; margin-top: 4px }
.panel { overflow: hidden }
.panel > section, .panel > .table, .panel > .empty-state { border: 0; border-radius: 0; background: transparent; margin: 0 }
.panel-heading { display: flex; justify-content: space-between; align-items: center; gap: 12px; padding: 16px 20px; border-bottom: 1px solid var(--border) }
section > .panel-heading { margin: -18px -20px 0; }
.panel-heading h2 { font-size: 15px; font-weight: 600 }
.panel-heading p { margin-top: 2px; font-size: 12px; color: var(--muted) }
section[role="alert"] { border-color: var(--danger-border); background: var(--danger-soft); color: var(--fg) }
.panel > section[role="alert"] { margin: 16px 20px; border: 1px solid var(--danger-border); border-radius: 10px; background: var(--danger-soft) }

/* Indicadores (visão geral) */
.kpis { display: grid; grid-template-columns: repeat(4, minmax(0, 1fr)); gap: 16px }
.kpi { padding: 18px 20px; border-radius: var(--radius); border: 1px solid var(--border); background: var(--card); display: flex; flex-direction: column; gap: 4px; min-width: 0 }
.kpi-label { font-size: 12px; font-weight: 500; color: var(--muted) }
.kpi-value { font-size: 32px; font-weight: 600; letter-spacing: -.03em; line-height: 1.2; font-variant-numeric: tabular-nums; overflow-wrap: anywhere }
.kpi-note { font-size: 12px; color: var(--muted) }
.kpi-featured { grid-column: span 2; border-color: var(--accent-border); background: #151225 }
.kpi-featured .kpi-label { color: var(--link) }
.kpi-featured ul { list-style: none; margin: 0; padding: 0; display: flex; flex-wrap: wrap; gap: 4px 24px }
.kpi-featured li { font-size: 32px; font-weight: 600; letter-spacing: -.03em; line-height: 1.2; font-variant-numeric: tabular-nums }
.kpi-warning .kpi-value { color: var(--warning) }

/* Tabelas */
.table { overflow-x: auto; background: var(--card); border: 1px solid var(--border); border-radius: var(--radius) }
table { width: 100%; min-width: 640px; border-collapse: separate; border-spacing: 0; font-size: 13px }
caption { text-align: left; padding: 16px 20px; font-size: 15px; font-weight: 600; border-bottom: 1px solid var(--border) }
.table-in-panel caption { position: absolute; width: 1px; height: 1px; overflow: hidden; clip-path: inset(50%); white-space: nowrap; padding: 0; border: 0 }
th, td { padding: 12px 20px; text-align: left; vertical-align: middle; border-bottom: 1px solid var(--border) }
thead th { position: sticky; top: 0; z-index: 1; padding-top: 10px; padding-bottom: 10px; background: var(--head); color: var(--subtle); font-size: 12px; font-weight: 500; white-space: nowrap }
tbody th { font-weight: 400 }
tbody tr:last-child > * { border-bottom: 0 }
tbody tr { transition: background .15s }
tbody tr:hover > * { background: #15151D }
tbody tr:focus-within > * { background: #17172A }
td.numeric, th.numeric, .state-table td:last-child, .state-table th:last-child { text-align: right; font-variant-numeric: tabular-nums; white-space: nowrap }
td.numeric { font-weight: 500 }
.table-id, td.table-id a, dd.table-id { font-family: var(--mono); font-size: 12.5px; white-space: nowrap }
td.table-id { max-width: 0; width: 34% }
td.table-id a { display: block; overflow: hidden; text-overflow: ellipsis }
.table th, .table td { overflow-wrap: normal }
.hooks td { white-space: normal; overflow-wrap: anywhere }
small { display: block; margin-top: 2px; color: var(--muted); font-size: 12px }
.uncertain { color: var(--warning) }
.pager { align-self: flex-end }
.panel > .pager, .panel > a[rel="next"] { margin: 12px 20px 12px auto; display: flex; width: max-content }
.state-table tr.is-zero > * { color: var(--subtle) }
.state-table tr.is-zero .badge { opacity: .6 }
.overview-state { display: grid; grid-template-columns: 170px minmax(0, 360px); align-items: center; gap: 16px; min-width: 0 }
.overview-state > a, .overview-state > .badge { justify-self: start }
.overview-state > a { line-height: 0 }
.overview-bar { height: 6px; border-radius: 3px; background: #1C1C26; position: relative; overflow: hidden }
.overview-bar::after { content: ""; position: absolute; inset: 0 auto 0 0; width: calc(var(--row-share, 0) * 100%); border-radius: 3px; background: var(--ring) }

/* Detalhes */
.detail-summary { display: flex; flex-wrap: wrap; align-items: flex-end; justify-content: space-between; gap: 16px }
.detail-summary .detail-id { font-family: var(--mono); font-size: 12.5px; color: var(--muted); overflow-wrap: anywhere }
.detail-summary .detail-state { display: flex; align-items: center; gap: 10px; margin-bottom: 6px }
.detail-amount { text-align: right }
.detail-amount span { display: block; font-size: 12px; color: var(--subtle) }
.detail-amount strong { font-size: 30px; font-weight: 600; letter-spacing: -.03em; font-variant-numeric: tabular-nums }
.detail-panel { padding: 0; overflow: hidden }
.detail-panel > .panel-heading { margin: 0 }
dl { display: grid; grid-template-columns: minmax(160px, 220px) minmax(0, 1fr); margin: 0; padding: 0 20px }
dt, dd { margin: 0; padding: 13px 0; border-top: 1px solid var(--border); font-size: 13px }
dt:first-of-type, dt:first-of-type + dd { border-top: 0 }
dt { color: var(--subtle) }
dd { overflow-wrap: anywhere }
.main-content > a { align-self: flex-start; font-size: 13px; color: #A1A1B5 }
.main-content > a:hover { color: var(--fg) }

/* Componentes */
.badge { display: inline-flex; align-items: center; gap: 6px; padding: 1px 8px; border-radius: 6px; border: 1px solid; font-size: 12px; font-weight: 500; line-height: 1.6; white-space: nowrap }
.badge::before { content: ""; width: 6px; height: 6px; border-radius: 50%; background: currentColor }
.badge-success { color: var(--success); background: var(--success-soft); border-color: var(--success-border) }
.badge-warning { color: var(--warning); background: var(--warning-soft); border-color: var(--warning-border) }
.badge-destructive { color: var(--danger); background: var(--danger-soft); border-color: var(--danger-border) }
.badge-info { color: var(--info); background: var(--info-soft); border-color: var(--info-border) }
.badge-default { color: var(--link); background: var(--accent-soft); border-color: var(--accent-border) }
.badge-secondary { color: #B4B4C6; background: #1A1A23; border-color: var(--border-strong) }
.badge-outline { color: #B4B4C6; background: transparent; border-color: #3A3A4A }
.alert { display: flex; flex-direction: column; gap: 2px; padding: 12px 16px; border-radius: 10px; border: 1px solid; font-size: 13px }
.alert strong { font-weight: 600 }
.alert span { color: var(--fg) }
.alert-warning { color: var(--warning); background: var(--warning-soft); border-color: var(--warning-border) }
.alert-info { color: var(--link); background: var(--accent-soft); border-color: var(--accent-border) }
.alert-destructive { color: var(--danger); background: var(--danger-soft); border-color: var(--danger-border) }
.empty-state { display: grid; place-items: center; min-height: 220px; padding: 32px 20px; text-align: center }
.empty-state-icon { display: grid; place-items: center; width: 44px; height: 44px; margin: 0 auto 12px; border: 1px solid var(--border-strong); border-radius: 12px; background: var(--raised); color: var(--muted) }
.empty-state h2 { font-size: 15px; font-weight: 600 }
.empty-state p { max-width: 42ch; margin: 4px auto 0; color: var(--muted); font-size: 13px }
.docs-intro { display: flex; align-items: center; gap: 14px }
.docs-icon { display: grid; place-items: center; width: 44px; height: 44px; border-radius: 10px; background: var(--accent-soft); border: 1px solid var(--accent-border); color: var(--ring) }
.docs-intro > div { flex: 1; min-width: 0 }
.api-version { font-size: 12px; font-weight: 500; color: var(--link); background: var(--accent-soft); border: 1px solid var(--accent-border); padding: 2px 9px; border-radius: 999px; white-space: nowrap }
.docs-download { font-size: 13px }

/* Login */
.login-page { min-height: 100vh; display: grid; place-items: center; padding: 24px; background: radial-gradient(900px 420px at 50% -120px, #1E1638 0%, var(--bg) 70%) }
.login-card { width: 100%; max-width: 400px; display: flex; flex-direction: column; align-items: center; gap: 24px }
.login-brand img { display: block; width: 220px; height: auto }
.login-card main { width: 100%; padding: 28px; border-radius: 16px; border: 1px solid #22222E; background: var(--card); display: flex; flex-direction: column; gap: 14px }
.login-card h1 { font-size: 20px; font-weight: 600; letter-spacing: -.02em }
.login-card section { padding: 0; border: 0; background: none }
.login-card section h2 { font-size: 14px; color: #B4B4C6; font-weight: 500 }
.login-card section p { margin-top: 6px }
.login-card form { margin-top: 18px }
.login-card button { width: 100%; min-height: 44px; border-radius: 10px; font-size: 14px }
.main-footer-note { font-size: 12px; color: var(--subtle) }

/* Responsivo */
@media (max-width: 1100px) { .kpis { grid-template-columns: repeat(2, minmax(0, 1fr)) } .main-content { padding: 24px } .topbar { padding: 0 24px } }
@media (max-width: 850px) {
  .sidebar { transform: translateX(-100%); visibility: hidden; transition: transform .2s, visibility .2s }
  .menu-state:checked ~ .sidebar { transform: none; visibility: visible }
  .sidebar-backdrop { position: fixed; inset: 0; z-index: 29; background: rgba(0, 0, 0, .6); display: none }
  .menu-state:checked ~ .sidebar-backdrop { display: block }
  .menu-state:focus-visible ~ .main-column .menu-button { outline: 2px solid var(--ring); outline-offset: 2px }
  .main-column { margin-left: 0 }
  .menu-button { display: grid; place-items: center; width: 44px; height: 44px; margin-left: -10px; border-radius: 8px; cursor: pointer; color: var(--fg) }
  .mobile-brand-mark { display: block; width: 28px; height: 28px }
  .nav-item { min-height: 44px }
  .topbar { padding: 0 16px }
  .main-content { padding: 20px 16px }
  .main-footer { padding: 14px 16px }
  .session-label, .breadcrumb .group, .breadcrumb .sep { display: none }
  .table { background: linear-gradient(90deg, var(--card) 30%, transparent), linear-gradient(-90deg, var(--card) 30%, transparent) right, linear-gradient(90deg, rgba(0,0,0,.5), transparent 16px), linear-gradient(-90deg, rgba(0,0,0,.5), transparent 16px) right; background-repeat: no-repeat; background-size: 40px 100%, 40px 100%, 16px 100%, 16px 100%; background-attachment: local, local, scroll, scroll; background-color: var(--card) }
  dl { grid-template-columns: 1fr } dt { padding-bottom: 0 } dd { border-top: 0; padding-top: 2px }
  button, select, .filter-clear { min-height: 44px }
}
@media (max-width: 560px) { .kpis { grid-template-columns: 1fr } .kpi-featured { grid-column: auto } .environment-label { display: none } }
@media (prefers-reduced-motion: reduce) { * { transition: none !important } }
""";
}
