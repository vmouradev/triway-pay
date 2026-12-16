namespace Triway.Pay.App;

/// <summary>
/// CSS do app, servido inline: o CSP do app e default-src 'none' com style-src 'unsafe-inline' (sem arquivo externo, fonte, imagem ou script).
/// Tokens e componentes seguem o padrao shadcn/ui. Cores em oklch.
/// </summary>
internal static class AppStyles
{
    public const string Css = """
:root { color-scheme:dark; --radius:.625rem;
  --background:oklch(0.155 0.011 285); --foreground:oklch(0.925 0.009 285); --card:oklch(0.195 0.012 285);
  --popover:oklch(0.23 0.015 285); --primary:oklch(0.748 0.148 295); --primary-foreground:oklch(0.17 0.042 292);
  --secondary:oklch(0.245 0.018 285); --secondary-foreground:oklch(0.81 0.09 295);
  --muted:oklch(0.217 0.013 285); --muted-foreground:oklch(0.72 0.018 285);
  --accent:oklch(0.265 0.051 292); --border:oklch(0.285 0.016 285); --input:oklch(0.5 0.03 285); --ring:oklch(0.718 0.15 295);
  --sidebar:oklch(0.178 0.015 285); --sidebar-foreground:oklch(0.94 0.008 285); --sidebar-muted:oklch(0.72 0.019 285);
  --sidebar-accent:oklch(0.28 0.067 292); --sidebar-border:oklch(0.275 0.018 285);
  --success:oklch(0.775 0.125 163); --success-soft:oklch(0.252 0.037 163);
  --warning:oklch(0.815 0.123 80); --warning-soft:oklch(0.268 0.035 80);
  --destructive:oklch(0.76 0.137 24); --danger-soft:oklch(0.266 0.043 24);
  --shadow-card:0 2px 10px oklch(0.08 0.005 285 / .12); --sidebar-w:15.5rem }
* { box-sizing:border-box }
body { margin:0; background:var(--background); color:var(--foreground); font:14px/1.6 "Inter",system-ui,-apple-system,"Segoe UI",sans-serif; -webkit-font-smoothing:antialiased }
h1,h2,h3,p { margin:0 }
a { color:var(--primary); text-underline-offset:.2em }
svg { flex-shrink:0 }
button,select,input { font:inherit; color:var(--foreground) }
:focus-visible { outline:3px solid var(--ring); outline-offset:3px }
.skip { position:absolute; top:-10rem; z-index:60; background:var(--foreground); color:var(--background); padding:.75rem; border-radius:.4rem }
.skip:focus { top:.5rem; left:.5rem }
.app-shell { display:flex; min-height:100vh }
.menu-state { position:absolute; opacity:0; width:1px; height:1px; pointer-events:none }
.sidebar { position:fixed; inset:0 auto 0 0; width:var(--sidebar-w); background:var(--sidebar); color:var(--sidebar-foreground); border-right:1px solid var(--sidebar-border); display:flex; flex-direction:column; z-index:30; padding:1.25rem .9rem 0; overflow-y:auto }
.brand { display:flex; align-items:center; gap:.65rem; padding:.25rem .5rem; color:var(--sidebar-foreground); text-decoration:none; font-size:1.25rem; font-weight:650; letter-spacing:-.02em }
.brand em { font-style:normal; color:var(--primary) }
.brand-caption { font-size:.6875rem; letter-spacing:.16em; color:var(--sidebar-muted); padding:.2rem .5rem 1rem; font-weight:550; text-transform:uppercase }
.workspace { display:flex; gap:.65rem; align-items:center; background:var(--muted); border-radius:.55rem; padding:.7rem }
.workspace-symbol { display:grid; place-items:center; width:2.1rem; height:2.1rem; border-radius:.5rem; background:var(--sidebar-accent); color:var(--primary); font-weight:650 }
.workspace strong { display:block; font-size:.8125rem; font-weight:600 }
.workspace small { display:block; font-size:.75rem; color:var(--sidebar-muted); margin:0; max-width:none }
.nav-label { font-size:.6875rem; text-transform:uppercase; letter-spacing:.11em; color:var(--sidebar-muted); padding:1.4rem .8rem .6rem; font-weight:600 }
.nav-item { display:flex; gap:.7rem; align-items:center; padding:.6rem .8rem; margin:.15rem 0; border:1px solid transparent; border-radius:.5rem; font-size:.875rem; color:var(--sidebar-muted); text-decoration:none }
.nav-item:hover { background:var(--sidebar-border); color:var(--sidebar-foreground) }
.nav-item[aria-current="page"] { background:var(--sidebar-accent); color:var(--sidebar-foreground); border-color:color-mix(in oklch,var(--primary) 22%,transparent); font-weight:550 }
.nav-item[aria-current="page"] svg { color:var(--primary) }
.nav-item[aria-current="page"]::after { content:""; width:6px; height:6px; border-radius:50%; background:var(--primary); margin-left:auto }
.sidebar-bottom { margin-top:auto; padding-top:2rem }
.sandbox-card { display:flex; gap:.7rem; align-items:flex-start; background:var(--muted); border-radius:.55rem; padding:.8rem; margin-bottom:.9rem }
.sandbox-card svg { color:var(--primary); margin-top:.15rem }
.sandbox-card strong { display:block; font-size:.8125rem; font-weight:600 }
.sandbox-card p { font-size:.75rem; color:var(--sidebar-muted); line-height:1.5; margin-top:.2rem }
.sidebar-footer { border-top:1px solid var(--sidebar-border); display:flex; justify-content:space-between; align-items:center; padding:1rem .6rem; color:var(--sidebar-muted); font-size:.6875rem; letter-spacing:.18em }
.main-column { margin-left:var(--sidebar-w); flex:1; min-width:0; display:flex; flex-direction:column }
.topbar { position:sticky; top:0; z-index:20; height:4rem; display:flex; justify-content:space-between; align-items:center; gap:1rem; padding:0 2rem; background:var(--sidebar); border-bottom:1px solid var(--sidebar-border) }
.breadcrumb { display:flex; align-items:center; gap:.7rem; min-width:0; font-size:.875rem; color:var(--muted-foreground) }
.breadcrumb strong { color:var(--foreground); font-weight:550; white-space:nowrap; overflow:hidden; text-overflow:ellipsis }
.breadcrumb .sep { color:var(--input) }
.menu-button { display:none; place-items:center; width:2.25rem; height:2.25rem; border-radius:.5rem; cursor:pointer; color:var(--foreground) }
.menu-button:hover { background:var(--muted) }
.topbar-right { display:flex; align-items:center; gap:.8rem; flex-shrink:0 }
.topbar-right form { margin:0 }
.environment-label { display:inline-flex; align-items:center; gap:.45rem; font-size:.75rem; background:var(--warning-soft); color:var(--warning); border:1px solid color-mix(in oklch,var(--warning) 22%,transparent); padding:.25rem .6rem; border-radius:.4rem }
.environment-label::before { content:""; width:6px; height:6px; border-radius:50%; background:var(--warning) }
.main-content { width:100%; max-width:92rem; margin:0 auto; padding:2.25rem 2rem 1.5rem; flex:1 }
.page-heading { margin-bottom:1.5rem }
.page-heading h1 { font-size:1.75rem; font-weight:650; letter-spacing:-.03em; line-height:1.25 }
.page-heading p { color:var(--muted-foreground); margin-top:.4rem }
main > p { color:var(--muted-foreground); margin-bottom:1rem }
section, .table { background:var(--card); border:1px solid var(--border); border-radius:.7rem; box-shadow:var(--shadow-card); margin:0 0 1.5rem; overflow-wrap:anywhere }
section { padding:1.4rem 1.5rem }
section h2 { font-size:1rem; font-weight:600; letter-spacing:-.01em; margin-bottom:.4rem }
section p { color:var(--muted-foreground); margin-bottom:.8rem }
section ul { list-style:none; margin:.4rem 0 0; padding:0; display:grid; grid-template-columns:repeat(auto-fit,minmax(14rem,1fr)); gap:1rem }
section li { background:linear-gradient(130deg,oklch(0.283 0.078 292),oklch(0.23 0.045 289)); border:1px solid color-mix(in oklch,var(--primary) 30%,var(--border)); border-radius:.7rem; padding:1.1rem 1.2rem; font-size:1.75rem; font-weight:650; letter-spacing:-.03em; font-variant-numeric:tabular-nums }
.table { overflow-x:auto }
table { width:100%; border-collapse:collapse; text-align:left; min-width:42rem }
caption { text-align:left; font-weight:600; font-size:1rem; padding:1.1rem 1.4rem }
th,td { padding:.85rem 1rem; border-top:1px solid var(--border); vertical-align:middle; font-size:.875rem }
th:first-child,td:first-child { padding-left:1.4rem }
td:last-child,th:last-child { padding-right:1.4rem }
th { background:var(--muted); color:var(--muted-foreground); font-weight:550; font-size:.75rem; letter-spacing:.02em }
tbody th { background:transparent; color:var(--foreground); font-weight:550; font-size:.875rem }
tbody tr:hover > * { background:color-mix(in oklch,var(--accent) 28%,var(--card)) }
td:first-child { font:.8125rem/1.6 ui-monospace,SFMono-Regular,Consolas,monospace }
td:last-child { white-space:nowrap; font-variant-numeric:tabular-nums }
.hooks td { overflow-wrap:anywhere; white-space:normal }
small { display:block; max-width:32ch; color:var(--muted-foreground); font-size:.75rem; margin-top:.2rem }
.uncertain { color:var(--warning) }
dl { display:grid; grid-template-columns:minmax(9rem,13rem) minmax(0,1fr); margin:0 }
dt,dd { padding:.95rem 0; border-top:1px solid var(--border); margin:0 }
dt:first-of-type,dt:first-of-type + dd { border-top:0 }
dt { color:var(--muted-foreground); font-size:.8125rem; font-weight:500 }
dd { font-size:.9375rem; overflow-wrap:anywhere }
main > form { display:flex; flex-wrap:wrap; gap:.7rem; align-items:center; background:var(--card); border:1px solid var(--border); border-radius:.7rem; padding:.85rem 1rem; margin-bottom:1.5rem }
label { font-size:.875rem; font-weight:550 }
button,select { min-height:2.4rem; border:1px solid var(--input); border-radius:.45rem; padding:.4rem .85rem; background:var(--background); max-width:100%; font-size:.875rem }
button { background:var(--primary); border-color:var(--primary); color:var(--primary-foreground); font-weight:600; cursor:pointer }
button:hover { background:var(--secondary-foreground); border-color:var(--secondary-foreground) }
button.btn-outline { background:transparent; color:var(--foreground); border-color:var(--input) }
button.btn-outline:hover { background:var(--accent); border-color:var(--accent) }
.badge { display:inline-flex; align-items:center; gap:.4rem; border:1px solid color-mix(in oklch,currentColor 16%,transparent); border-radius:.4rem; padding:.15rem .6rem; font-size:.75rem; font-weight:550; line-height:1.4; white-space:nowrap }
.badge::before { content:""; width:6px; height:6px; border-radius:50%; background:currentColor }
.badge:has(> span[aria-hidden]) ::before { display:none }
.badge-success { color:var(--success); background:var(--success-soft) }
.badge-warning { color:var(--warning); background:var(--warning-soft) }
.badge-destructive { color:var(--destructive); background:var(--danger-soft) }
.badge-info { color:var(--secondary-foreground); background:var(--secondary) }
.badge-default { color:var(--primary); background:var(--accent) }
.badge-secondary { color:var(--muted-foreground); background:var(--muted) }
.badge-outline { color:var(--foreground); background:transparent; border-color:var(--input) }
.alert { display:flex; flex-direction:column; gap:.15rem; border:1px solid color-mix(in oklch,currentColor 22%,transparent); border-radius:.6rem; padding:.85rem 1.1rem; margin-bottom:1.25rem; font-size:.875rem }
.alert-warning { background:var(--warning-soft); color:var(--warning) }
.alert-info { background:var(--accent); color:var(--secondary-foreground) }
.alert-destructive { background:var(--danger-soft); color:var(--destructive) }
.main-footer { display:flex; align-items:center; gap:.5rem; padding:1.1rem 2rem; border-top:1px solid var(--border); background:var(--card); color:var(--muted-foreground); font-size:.8125rem }
.login-page { min-height:100vh; display:grid; place-items:center; padding:1.5rem; background:radial-gradient(60rem 28rem at 50% -8rem,oklch(0.283 0.078 292) 0,transparent 70%),var(--sidebar) }
.login-card { width:100%; max-width:27.5rem; background:var(--card); border:1px solid var(--border); border-radius:1rem; padding:2rem 2.2rem; box-shadow:0 20px 60px -20px #000 }
.login-card .brand { padding:0 0 1.4rem; font-size:1.4rem }
.login-card h1 { font-size:1.5rem; font-weight:650; letter-spacing:-.03em; margin-bottom:1rem }
.login-card section { background:none; border:0; box-shadow:none; padding:0; margin:0 }
.login-card section h2 { font-size:1rem; color:var(--foreground) }
.login-card form { margin-top:1.2rem }
.login-card button { width:100% }
.login-card .main-footer-note { margin-top:1.4rem; font-size:.75rem; color:var(--muted-foreground) }
@media (max-width:1150px) { :root { --sidebar-w:14rem } .main-content { padding:1.75rem 1.5rem } .topbar { padding:0 1.5rem } }
@media (max-width:850px) {
  .sidebar { transform:translateX(-100%); visibility:hidden; transition:transform .2s,visibility .2s; width:16rem }
  .menu-state:checked ~ .sidebar { transform:translateX(0); visibility:visible }
  .sidebar-backdrop { position:fixed; inset:0; z-index:29; background:oklch(0.1 0.02 290 / .6); display:none }
  .menu-state:checked ~ .sidebar-backdrop { display:block }
  .main-column { margin-left:0 }
  .menu-button { display:grid }
  .menu-state:focus-visible ~ .main-column .menu-button { outline:3px solid var(--ring); outline-offset:2px }
  .topbar { padding:0 1rem }
  .main-content { padding:1.5rem 1rem }
  .main-footer { padding:1rem }
  dl { grid-template-columns:1fr } dt { border-top:1px solid var(--border); padding-bottom:0 } dd { border-top:0; padding-top:.25rem }
  dt:first-of-type + dd { border-top:0 }
}
@media (max-width:600px) { .read-only,.breadcrumb .group,.breadcrumb .sep { display:none } .page-heading h1 { font-size:1.5rem } }
@media (prefers-reduced-motion:reduce) { * { transition:none !important } }
""";
}
