namespace Triway.Pay.App;

internal static class AppStyles
{
    public const string Css = """
:root {
  color-scheme: light;
  --radius: .625rem;
  --background: oklch(0.981 0.004 285);
  --foreground: oklch(0.235 0.025 285);
  --card: oklch(1 0 0);
  --popover: oklch(1 0 0);
  --primary: oklch(0.52 0.235 293);
  --primary-foreground: oklch(1 0 0);
  --card-foreground: var(--foreground);
  --popover-foreground: var(--foreground);
  --secondary: oklch(0.964 0.012 290);
  --secondary-foreground: oklch(0.41 0.09 292);
  --muted: oklch(0.967 0.004 285);
  --muted-foreground: oklch(0.56 0.017 285);
  --accent: oklch(0.953 0.028 293);
  --accent-foreground: oklch(0.49 0.2 293);
  --border: oklch(0.926 0.008 285);
  --input: oklch(0.9 0.009 285);
  --ring: oklch(0.6 0.19 293);
  --sidebar: oklch(0.185 0.025 290);
  --sidebar-foreground: oklch(0.97 0.003 285);
  --sidebar-muted: oklch(0.64 0.02 285);
  --sidebar-accent: oklch(0.29 0.075 292);
  --sidebar-border: oklch(0.29 0.022 285);
  --success: oklch(0.48 0.115 161);
  --success-soft: oklch(0.958 0.03 162);
  --warning: oklch(0.58 0.135 75);
  --warning-soft: oklch(0.975 0.037 82);
  --destructive: oklch(0.57 0.18 25);
  --danger-soft: oklch(0.969 0.018 25);
  --shadow-card: 0 2px 3px oklch(0.2 0.03 280 / .025);
  --feature-gradient: linear-gradient(125deg, oklch(0.45 0.21 294), oklch(0.37 0.19 290));
  --sidebar-w: 15.375rem;
}
.app-shell {
  color-scheme: dark;
  --background: oklch(0.155 0.011 285);
  --foreground: oklch(0.925 0.009 285);
  --card: oklch(0.195 0.012 285);
  --card-foreground: var(--foreground);
  --popover: oklch(0.23 0.015 285);
  --popover-foreground: var(--foreground);
  --primary: oklch(0.748 0.148 295);
  --primary-foreground: oklch(0.17 0.042 292);
  --secondary: oklch(0.245 0.018 285);
  --secondary-foreground: oklch(0.81 0.09 295);
  --muted: oklch(0.217 0.013 285);
  --muted-foreground: oklch(0.72 0.018 285);
  --accent: oklch(0.265 0.051 292);
  --accent-foreground: var(--primary);
  --border: oklch(0.285 0.016 285);
  --input: oklch(0.5 0.03 285);
  --ring: oklch(0.718 0.15 295);
  --sidebar: oklch(0.178 0.015 285);
  --sidebar-foreground: oklch(0.94 0.008 285);
  --sidebar-muted: oklch(0.72 0.019 285);
  --sidebar-accent: oklch(0.28 0.067 292);
  --sidebar-border: oklch(0.275 0.018 285);
  --success: oklch(0.775 0.125 163);
  --success-soft: oklch(0.252 0.037 163);
  --warning: oklch(0.815 0.123 80);
  --warning-soft: oklch(0.268 0.035 80);
  --destructive: oklch(0.76 0.137 24);
  --danger-soft: oklch(0.266 0.043 24);
  --shadow-card: 0 2px 10px oklch(0.08 0.005 285 / .12);
  --feature-gradient: linear-gradient(125deg, oklch(0.283 0.078 292), oklch(0.23 0.045 289));
  background: var(--background);
  color: var(--foreground);
}
* { box-sizing: border-box; }
body { margin: 0; background: var(--background); color: var(--foreground); font: 14px/1.6 system-ui, -apple-system, "Segoe UI", sans-serif; -webkit-font-smoothing: antialiased; }
h1,h2,h3,p { margin: 0; }
a { color: inherit; text-underline-offset: .2em; }
svg { flex-shrink: 0; }
button,select,input { font: inherit; color: var(--foreground); }
:focus-visible { outline: 3px solid var(--ring); outline-offset: 3px; }
.skip { position: absolute; top: -10rem; z-index: 60; padding: .75rem; border-radius: .4rem; background: var(--foreground); color: var(--background); }
.skip:focus { top: .5rem; left: .5rem; }
.app-shell { display: flex; min-height: 100vh; }
.menu-state { position: absolute; opacity: 0; width: 1px; height: 1px; pointer-events: none; }
.sidebar { position: fixed; inset: 0 auto 0 0; z-index: 30; display: flex; flex-direction: column; width: var(--sidebar-w); padding: 1.375rem .875rem 0; overflow-y: auto; border-right: 1px solid var(--sidebar-border); background: var(--sidebar); color: var(--sidebar-foreground); }
.brand { display: flex; align-items: center; height: 3.45rem; padding: 0 .8rem; text-decoration: none; }
.brand img { display: block; width: 11rem; height: 2.85rem; object-fit: contain; object-position: left center; }
.brand-caption { padding: 0 .875rem 1.3rem; color: var(--sidebar-muted); font-size: .75rem; font-weight: 550; letter-spacing: .13em; text-transform: uppercase; }
.workspace { display: flex; align-items: center; gap: .625rem; margin-top: 0; padding: .75rem; border: 1px solid var(--sidebar-border); border-radius: .5rem; background: var(--muted); }
.workspace-symbol { display: grid; place-items: center; width: 2.0625rem; height: 2.0625rem; border: 1px solid var(--sidebar-border); border-radius: .45rem; background: var(--sidebar-accent); color: var(--primary); font-weight: 650; }
.workspace strong { display: block; font-size: .8125rem; font-weight: 550; }
.workspace small { display: block; max-width: none; margin-top: .25rem; color: var(--sidebar-muted); font-size: .75rem; }
.nav-label { padding: 1.55rem .8rem .7rem; color: var(--sidebar-muted); font-size: .75rem; font-weight: 550; letter-spacing: .12em; text-transform: uppercase; }
.nav-item { position: relative; display: flex; align-items: center; gap: .7rem; margin: .2rem 0; padding: .7rem .8rem; border: 1px solid transparent; border-radius: .45rem; color: var(--sidebar-muted); font-size: .8125rem; text-decoration: none; }
.nav-item:hover { background: var(--sidebar-border); color: var(--sidebar-foreground); }
.nav-item[aria-current="page"] { border-color: color-mix(in oklch,var(--primary) 19%,transparent); background: var(--sidebar-accent); color: var(--sidebar-foreground); }
.nav-item[aria-current="page"] svg { color: var(--primary); }
.nav-item[aria-current="page"]::after { width: .35rem; height: .35rem; margin-left: auto; border-radius: 50%; background: var(--primary); content: ""; }
.sidebar-bottom { margin-top: auto; padding-top: 2.25rem; }
.sandbox-card { display: flex; align-items: center; gap: .625rem; margin-bottom: .75rem; padding: .75rem; border: 1px solid var(--sidebar-border); border-radius: .5rem; background: var(--muted); }
.sandbox-card svg { color: var(--primary); }
.sandbox-card strong { display: block; font-size: .8125rem; font-weight: 550; }
.sandbox-card p { margin-top: .3rem; color: var(--sidebar-muted); font-size: .75rem; line-height: 1.6; }
.sidebar-footer { display: flex; align-items: center; justify-content: space-between; padding: 1.125rem .75rem; border-top: 1px solid var(--sidebar-border); color: var(--sidebar-muted); font-size: .75rem; letter-spacing: .14em; }
.main-column { display: flex; flex: 1; flex-direction: column; min-width: 0; margin-left: var(--sidebar-w); }
.topbar { position: sticky; top: 0; z-index: 20; display: flex; align-items: center; justify-content: space-between; gap: 1rem; height: 4.125rem; padding: 0 1.875rem; border-bottom: 1px solid var(--sidebar-border); background: var(--sidebar); }
.breadcrumb { display: flex; align-items: center; gap: .75rem; min-width: 0; color: var(--sidebar-muted); font-size: .8125rem; }
.breadcrumb strong { overflow: hidden; color: var(--sidebar-foreground); font-weight: 500; text-overflow: ellipsis; white-space: nowrap; }
.breadcrumb .sep { color: var(--sidebar-muted); }
.menu-button { display: none; place-items: center; width: 2.25rem; height: 2.25rem; border-radius: .5rem; cursor: pointer; color: var(--sidebar-foreground); }
.menu-button:hover { background: var(--sidebar-accent); }
.mobile-brand-mark { display: none; width: 1.75rem; height: 1.75rem; object-fit: contain; }
.topbar-right { display: flex; align-items: center; gap: .8rem; flex-shrink: 0; }
.topbar-right form { margin: 0; }
.environment-label { display: inline-flex; align-items: center; gap: .45rem; padding: .3rem .55rem; border: 1px solid color-mix(in oklch,var(--warning) 15%,transparent); border-radius: .35rem; background: var(--warning-soft); color: var(--warning); font-size: .75rem; }
.environment-label::before { width: .35rem; height: .35rem; border-radius: 50%; background: var(--warning); content: ""; }
.main-content { width: 100%; max-width: 107.5rem; flex: 1; margin: 0 auto; padding: 1.875rem 1.875rem 1.25rem; }
.page-heading { display: flex; align-items: center; justify-content: space-between; gap: 1.25rem; margin-bottom: 1.375rem; }
.page-heading h1 { font-size: 1.625rem; font-weight: 600; letter-spacing: -.05rem; line-height: 1.3; }
.page-heading p { margin-top: .45rem; color: var(--muted-foreground); font-size: .875rem; line-height: 1.7; }
main > p { margin-bottom: 1rem; color: var(--muted-foreground); }
section,.table,.panel { margin: 0 0 1.25rem; overflow: hidden; border: 1px solid var(--border); border-radius: .6rem; background: var(--card); box-shadow: var(--shadow-card); }
section { padding: 1.25rem; }
section.feature-panel { border-color: color-mix(in oklch,var(--primary) 28%,var(--border)); background: var(--feature-gradient); color: var(--foreground); }
section.feature-panel .panel-heading p { color: var(--muted-foreground); }
section.feature-panel ul { margin-top: .75rem; }
section.feature-panel li { border-color: color-mix(in oklch,var(--primary) 25%,var(--border)); background: color-mix(in oklch,var(--primary) 12%,var(--card)); color: var(--foreground); }
section h2,.panel-heading h2 { font-size: .9375rem; font-weight: 600; letter-spacing: -.0125rem; }
section p { margin: .35rem 0 .75rem; color: var(--muted-foreground); }
section ul { display: grid; grid-template-columns: repeat(auto-fit,minmax(14rem,1fr)); gap: .75rem; margin: .75rem 0 0; padding: 0; list-style: none; }
section li { padding: 1.1rem 1.2rem; border: 1px solid color-mix(in oklch,var(--primary) 28%,var(--border)); border-radius: .55rem; background: var(--feature-gradient); color: var(--primary-foreground); font-size: 1.75rem; font-weight: 600; font-variant-numeric: tabular-nums; letter-spacing: -.04em; }
.table { overflow-x: auto; }
.panel-heading { display: flex; align-items: center; justify-content: space-between; gap: .9rem; padding: 1.2rem 1.25rem 1.05rem; }
.panel-heading p { margin-top: .35rem; color: var(--muted-foreground); font-size: .8125rem; line-height: 1.6; }
.detail-panel { padding: 0; }
.detail-panel .panel-heading { padding: 1.2rem 1.25rem 1.05rem; }
.detail-panel dl { padding: 0 1.25rem 1rem; }
.panel > .table-in-panel { margin: 0; border: 0; border-radius: 0; box-shadow: none; }
.table-in-panel caption { position: absolute; width: 1px; height: 1px; margin: -1px; padding: 0; overflow: hidden; clip: rect(0,0,0,0); white-space: nowrap; border: 0; }
.panel > .filter-panel { margin: 0; padding: .25rem 1.25rem 1rem; border: 0; border-radius: 0; background: transparent; }
.panel > a[rel="next"] { display: inline-block; margin: .8rem 1.25rem; }
.docs-download { margin: 0 0 1.25rem; }
.docs-download a { color: var(--secondary-foreground); font-size: .8125rem; }
table { width: 100%; min-width: 40rem; border-collapse: collapse; text-align: left; }
caption { padding: 1.05rem 1.25rem; text-align: left; font-size: .9375rem; font-weight: 600; }
th,td { padding: .8rem .875rem; border-top: 1px solid var(--border); vertical-align: middle; font-size: .8125rem; }
th:first-child,td:first-child { padding-left: 1.25rem; }
td:last-child,th:last-child { padding-right: 1.25rem; }
th { background: var(--muted); color: var(--muted-foreground); font-size: .75rem; font-weight: 500; }
tbody th { background: transparent; color: var(--foreground); font-size: .8125rem; font-weight: 550; }
tbody tr:hover > * { background: color-mix(in oklch,var(--accent) 30%,var(--card)); }
td:first-child { font-variant-numeric: tabular-nums; }
td:last-child { white-space: nowrap; font-variant-numeric: tabular-nums; }
td a { color: var(--secondary-foreground); font-weight: 550; text-decoration: none; }
td a:hover { color: var(--primary); text-decoration: underline; }
.hooks td { overflow-wrap: anywhere; white-space: normal; }
small { display: block; max-width: 32ch; margin-top: .25rem; color: var(--muted-foreground); font-size: .75rem; }
.uncertain { color: var(--warning); }
dl { display: grid; grid-template-columns: minmax(11rem,13rem) minmax(0,1fr); margin: 0; }
dt,dd { margin: 0; padding: .95rem 0; border-top: 1px solid var(--border); }
dt:first-of-type,dt:first-of-type + dd { border-top: 0; }
dt { color: var(--muted-foreground); font-size: .8125rem; font-weight: 500; }
dd { overflow-wrap: anywhere; font-size: .875rem; }
main > form,.filter-panel { display: flex; flex-wrap: wrap; align-items: center; gap: .65rem; margin-bottom: 1.25rem; padding: .85rem 1rem; border: 1px solid var(--border); border-radius: .6rem; background: var(--card); }
label { font-size: .8125rem; font-weight: 550; }
button,select { max-width: 100%; min-height: 2.4rem; padding: .4rem .8rem; border: 1px solid var(--input); border-radius: .4rem; background: var(--background); font-size: .8125rem; }
button { border-color: var(--primary); background: var(--primary); color: var(--primary-foreground); font-weight: 600; cursor: pointer; }
button:hover { background: var(--secondary-foreground); border-color: var(--secondary-foreground); }
button.btn-outline { border-color: var(--input); background: transparent; color: var(--sidebar-foreground); }
button.btn-outline:hover { background: var(--sidebar-accent); border-color: var(--sidebar-accent); }
form a,main > a[rel="next"] { color: var(--secondary-foreground); font-size: .8125rem; }
.badge { display: inline-flex; align-items: center; gap: .4rem; padding: .2rem .5rem; border: 1px solid color-mix(in oklch,currentColor 13%,transparent); border-radius: .35rem; font-size: .75rem; font-weight: 550; line-height: 1.5; white-space: nowrap; }
.badge::before { width: .35rem; height: .35rem; border-radius: 50%; background: currentColor; content: ""; }
.badge:has(> span[aria-hidden])::before { display: none; }
.badge-success { background: var(--success-soft); color: var(--success); }
.badge-warning { background: var(--warning-soft); color: var(--warning); }
.badge-destructive { background: var(--danger-soft); color: var(--destructive); }
.badge-info { background: var(--secondary); color: var(--secondary-foreground); }
.badge-default { background: var(--accent); color: var(--primary); }
.badge-secondary { background: var(--muted); color: var(--muted-foreground); }
.badge-outline { border-color: var(--input); background: transparent; color: var(--foreground); }
.alert { display: flex; flex-direction: column; gap: .2rem; margin-bottom: 1.25rem; padding: .8rem .95rem; border: 1px solid color-mix(in oklch,currentColor 18%,transparent); border-radius: .45rem; font-size: .8125rem; line-height: 1.7; }
.alert-warning { background: color-mix(in oklch,var(--accent) 50%,var(--card)); color: var(--muted-foreground); }
.alert-warning strong { color: var(--secondary-foreground); }
.alert-info { background: var(--accent); color: var(--secondary-foreground); }
.alert-destructive { background: var(--danger-soft); color: var(--destructive); }
.docs-intro { display: flex; align-items: center; gap: 1rem; margin-bottom: 1.25rem; padding: 1.25rem; border: 1px solid var(--border); border-radius: .6rem; background: linear-gradient(120deg,var(--card),color-mix(in oklch,var(--accent) 35%,var(--card))); box-shadow: var(--shadow-card); }
.docs-icon { display: grid; place-items: center; width: 2.875rem; min-width: 2.875rem; height: 2.875rem; border: 1px solid color-mix(in oklch,var(--primary) 20%,var(--border)); border-radius: .5rem; color: var(--primary); }
.docs-intro h2 { font-size: 1rem; font-weight: 550; }
.docs-intro p { margin-top: .3rem; color: var(--muted-foreground); font-size: .8125rem; line-height: 1.7; }
.api-version { margin-left: auto; padding: .3rem .5rem; border: 1px solid color-mix(in oklch,var(--primary) 20%,var(--border)); border-radius: .35rem; color: var(--secondary-foreground); font-size: .75rem; white-space: nowrap; }
code { color: var(--secondary-foreground); font-size: .8125rem; }
.main-footer { display: flex; align-items: center; gap: .5rem; padding: 1.05rem 1.875rem; border-top: 1px solid var(--border); background: var(--background); color: var(--muted-foreground); font-size: .75rem; }
.main-footer svg { color: var(--muted-foreground); }
.login-page { display: grid; place-items: center; min-height: 100vh; padding: 1.5rem; background: var(--sidebar); }
.login-card { width: 100%; max-width: 27.5rem; overflow: hidden; padding: 0 2.2rem 2.25rem; border-radius: 1rem; background: var(--card); text-align: center; }
.login-brand { display: flex; justify-content: center; overflow: hidden; margin: 0 -2.2rem 1.875rem; padding: 1.0625rem; background: var(--sidebar); }
.login-brand img { display: block; width: 15rem; height: auto; object-fit: contain; }
.login-icon { display: inline-flex; justify-content: center; margin-bottom: 1.25rem; padding: .9375rem; border-radius: .8rem; background: var(--accent); color: var(--primary); }
.login-card main { text-align: center; }
.login-card h1 { margin-bottom: .8rem; font-size: 1.5rem; font-weight: 600; letter-spacing: -.04em; }
.login-card section { margin: 0; padding: 0; border: 0; background: transparent; box-shadow: none; }
.login-card section h2 { font-size: 1rem; color: var(--foreground); }
.login-card section p { margin: 1rem 0 1.5rem; color: var(--muted-foreground); font-size: .875rem; line-height: 1.8; }
.login-card form { margin-top: 1rem; }
.login-card button { display: flex; justify-content: center; width: 100%; min-height: 2.75rem; }
.login-card .main-footer-note { margin-top: 1.25rem; color: var(--muted-foreground); font-size: .75rem; text-align: center; }
.sidebar-backdrop { display: none; }
@media (max-width: 1150px) { :root { --sidebar-w: 14rem; } .main-content { padding: 1.625rem 1.5rem; } .topbar { padding: 0 1.5rem; } }
@media (max-width: 850px) {
  .sidebar { width: 15.375rem; transform: translateX(-100%); visibility: hidden; transition: transform .2s,visibility .2s; }
  .menu-state:checked ~ .sidebar { transform: translateX(0); visibility: visible; }
  .sidebar-backdrop { position: fixed; inset: 0; z-index: 29; background: oklch(0.1 0.02 290 / .6); }
  .menu-state:checked ~ .sidebar-backdrop { display: block; }
  .main-column { margin-left: 0; }
  .menu-button,.mobile-brand-mark { display: grid; }
  .topbar { padding: 0 1.25rem; }
  .main-content { padding: 1.5rem 1.25rem; }
  .main-footer { padding: 1rem 1.25rem; }
  dl { grid-template-columns: 1fr; }
  dt { padding-bottom: 0; border-top: 1px solid var(--border); }
  dd { padding-top: .25rem; border-top: 0; }
  dt:first-of-type + dd { border-top: 0; }
}
@media (max-width: 600px) {
  .topbar { height: 4rem; gap: .5rem; padding: 0 .875rem; }
  .breadcrumb { gap: .45rem; font-size: .75rem; }
  .breadcrumb .group,.breadcrumb .sep { display: none; }
  .breadcrumb strong { max-width: 10rem; font-size: .75rem; }
  .topbar-right { gap: .45rem; }
  .environment-label { padding: .25rem .4rem; font-size: .75rem; }
  .main-content { padding: 1.4rem 1rem; }
  .page-heading { align-items: flex-start; }
  .page-heading h1 { font-size: 1.5rem; }
  .docs-intro { flex-wrap: wrap; padding: 1.125rem; }
  .docs-intro > div { flex-basis: 100%; }
  .api-version { margin-left: 0; }
  .main-footer { padding: 1rem; }
}
nav .nav-label:not(:first-child) { margin-top: .6rem; border-top: 1px solid var(--sidebar-border); }
.nav-item { min-height: 2.75rem; transition: background-color 150ms ease,color 150ms ease,border-color 150ms ease; }
.menu-button { min-width: 2.75rem; min-height: 2.75rem; transition: background-color 150ms ease,color 150ms ease; }
.page-heading h1 { text-wrap: balance; }
.table { position: relative; scrollbar-color: var(--border) var(--background); scrollbar-width: thin; background: linear-gradient(to right,var(--card) 30%,transparent),linear-gradient(to left,var(--card) 30%,transparent),radial-gradient(farthest-side at 0 50%,oklch(0.05 0.01 285 / .38),transparent),radial-gradient(farthest-side at 100% 50%,oklch(0.05 0.01 285 / .38),transparent); background-color: var(--card); background-repeat: no-repeat; background-position: left center,right center,left center,right center; background-size: 2rem 100%,2rem 100%,.75rem 100%,.75rem 100%; background-attachment: local,local,scroll,scroll; }
th { position: sticky; top: 0; z-index: 1; }
tbody tr:hover > * { background: color-mix(in oklch,var(--accent) 24%,var(--card)); }
tbody tr:focus-within > * { box-shadow: inset 0 0 0 1px var(--ring); }
tbody tr:nth-child(even) > * { border-top-color: color-mix(in oklch,var(--border) 72%,transparent); }
td.numeric,th.numeric,.state-table td:last-child,.state-table th:last-child { text-align: right; font-variant-numeric: tabular-nums; }
td.table-id a,.table-id { display: inline-block; max-width: 20rem; overflow: hidden; font-family: ui-monospace,SFMono-Regular,Consolas,monospace; font-variant-numeric: tabular-nums; text-overflow: ellipsis; white-space: nowrap; vertical-align: bottom; }
main > form,.filter-panel { align-items: end; }
.filter-field { display: flex; min-width: min(100%,14rem); flex-direction: column; gap: .35rem; }
button,select,input { min-height: 2.75rem; }
button,.nav-item,.menu-button,.filter-clear { transition: background-color 150ms ease,color 150ms ease,border-color 150ms ease; }
.filter-panel .filter-clear { display: inline-flex; min-height: 2.75rem; align-items: center; justify-content: center; padding: .4rem .8rem; border: 1px solid transparent; border-radius: .4rem; color: var(--muted-foreground); text-decoration: none; }
.filter-panel .filter-clear:hover { background: var(--muted); color: var(--foreground); }
.login-card { border: 1px solid var(--border); box-shadow: 0 1.25rem 3rem oklch(0.05 0.01 285 / .32); }
::selection { background: var(--primary); color: var(--primary-foreground); }
.empty-state { display: grid; min-height: 12rem; place-items: center; padding: 2rem 1.25rem; text-align: center; }
.empty-state-icon { display: grid; margin-inline: auto; width: 2.75rem; height: 2.75rem; place-items: center; margin-bottom: .75rem; border: 1px solid var(--border); border-radius: .75rem; background: var(--muted); color: var(--muted-foreground); }
.empty-state h2 { font-size: 1rem; font-weight: 600; text-wrap: balance; }
.empty-state p { max-width: 42ch; margin: .35rem 0 0; color: var(--muted-foreground); font-size: .8125rem; }
.feature-panel li { display: flex; min-height: 5.25rem; flex-direction: column; justify-content: center; gap: .1rem; box-shadow: 0 .5rem 1.5rem oklch(0.08 0.02 290 / .18); }
.feature-currency { color: color-mix(in oklch,var(--foreground) 72%,white); font-size: .8125rem; font-weight: 600; letter-spacing: .06em; }
.feature-value { font-size: 1.75rem; line-height: 1.2; font-variant-numeric: tabular-nums; }
.overview-state { display: inline-flex; align-items: center; gap: .75rem; }
.overview-bar { display: inline-block; width: 4.5rem; height: .25rem; overflow: hidden; border-radius: 99px; background: var(--muted); vertical-align: middle; }
.overview-bar::before { display: block; width: calc(var(--row-share) * 100%); height: 100%; border-radius: inherit; background: var(--primary); content: ""; }
.table-id { display: revert; max-width: none; overflow: hidden; font-family: ui-monospace,SFMono-Regular,Consolas,monospace; font-variant-numeric: tabular-nums; text-overflow: ellipsis; white-space: nowrap; vertical-align: baseline; }
.table-id a { display: inline-block; max-width: min(20rem,100%); overflow: hidden; font-family: inherit; text-overflow: ellipsis; vertical-align: middle; }
dd { text-align: right; }
.panel > .empty-state { margin: 0; border: 0; border-radius: 0; background: transparent; box-shadow: none; }
.menu-state:focus-visible ~ .sidebar { outline: 3px solid var(--ring); outline-offset: -3px; }
.feature-panel .feature-currency { color: color-mix(in oklch,var(--foreground) 72%,white); }
@media (max-width: 600px) { .table-id a { max-width: 10rem; } }
@media (max-width: 600px) { .topbar { padding: 0 1rem; } .main-content { padding: 1rem; } dl { grid-template-columns: minmax(7.5rem,38%) minmax(0,1fr); } .filter-field { flex: 1 1 100%; } .filter-field select { width: 100%; } .filter-panel button,.filter-panel .filter-clear { flex: 1 1 auto; } .table-id a,.table-id { max-width: 10rem; } }
@media (prefers-reduced-motion: reduce) { *,*::before,*::after { transition: none !important; scroll-behavior: auto !important; } }
""";
}
