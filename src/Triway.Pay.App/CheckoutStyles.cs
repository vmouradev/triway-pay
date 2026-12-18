namespace Triway.Pay.App;

internal static class CheckoutStyles
{
    public const string Css = """
.checkout { display: grid; place-items: center; min-height: 100svh; padding: 16px 12px; color-scheme: dark }
.checkout-wrap { width: min(100%, 28rem); min-width: 0; text-align: center; overflow-wrap: anywhere }
.checkout-card { background: var(--card); border: 1px solid var(--border-strong); border-radius: 20px; box-shadow: 0 16px 56px #0003; overflow: hidden }
.checkout header, .checkout main { padding: 22px clamp(16px, 5vw, 30px) }
.checkout header { background: var(--raised); border-bottom: 1px solid var(--border-strong) }
.checkout-store { display: flex; align-items: center; gap: 10px; text-align: left }
.checkout-store > span:first-child { display: grid; place-items: center; width: 36px; height: 36px; flex: none; border-radius: 10px; background: var(--accent-border); color: var(--link) }
.checkout-store strong { font-size: .94rem; font-weight: 600 }
.checkout-store .badge { margin-left: auto; font-size: .82rem; padding: 2px 10px }
.checkout-value { display: block; font-size: clamp(2rem, 10vw, 2.6rem); line-height: 1.25; letter-spacing: -.04em; margin: 16px 0 2px; font-weight: 650 }
.checkout p { color: var(--muted); font-size: .9rem }
.checkout h1 { display: flex; align-items: center; justify-content: center; gap: 9px; margin-bottom: 10px; font-size: 1.25rem; font-weight: 600; line-height: 1.3; letter-spacing: -.025em }
.checkout-icon { display: grid; place-items: center; color: var(--link); flex: none }
.checkout-icon.success { background: var(--success-soft); border: 1px solid var(--success-border); border-radius: 50%; width: 36px; height: 36px; color: var(--success) }
.checkout-icon.destructive { color: var(--danger) }
.checkout-icon.warning { color: var(--warning) }
.checkout-qr { display: block; width: min(100%, 178px); margin: 18px auto 10px; border-radius: var(--radius) }
.checkout .checkout-time { font-size: .825rem; color: var(--link); font-weight: 500 }
.checkout-code { text-align: left; margin-top: 18px }
.checkout-code label { font-size: .875rem; font-weight: 600 }
.checkout-code textarea { width: 100%; display: block; resize: vertical; font: 1rem/1.45 var(--mono); background: var(--bg); color: var(--fg); border: 1px solid var(--input); border-radius: 9px; padding: 10px 12px; margin: 6px 0; user-select: all; overflow-wrap: anywhere }
.checkout-code p, .checkout form p { font-size: .8125rem }
.checkout form { margin-top: 18px }
.checkout form button { width: 100%; min-height: 46px; margin-bottom: 8px; font-size: .9rem; font-weight: 600 }
.checkout-receipt { display: flex; flex-wrap: wrap; justify-content: space-between; align-items: center; gap: 8px; margin-top: 24px; background: var(--raised); border-radius: 10px; padding: 14px 16px; color: var(--muted) }
.checkout-receipt strong { font: 1rem var(--mono); color: var(--fg) }
.checkout footer { color: var(--muted); font-size: .8125rem; margin-top: 18px }
.checkout footer strong { color: var(--fg); font-weight: 600 }
@media (min-width: 480px) and (max-height: 860px) {
    .checkout header, .checkout main { padding-block: 16px }
    .checkout-value, .checkout-qr, .checkout form, .checkout-code, .checkout footer { margin-top: 12px }
    .checkout-qr { width: 164px }
}
""";
}
