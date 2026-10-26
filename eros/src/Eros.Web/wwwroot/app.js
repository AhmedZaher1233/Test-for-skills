// EROS client helpers (Blazor interop + static sign-in page behaviour)
(function () {
    const focusable = 'a[href], button:not([disabled]), input:not([disabled]):not([type="hidden"]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])';
    let trap = null;

    function onTrapKey(e) {
        if (!trap || e.key !== 'Tab') return;
        const items = Array.from(trap.el.querySelectorAll(focusable)).filter(x => x.offsetParent !== null);
        if (items.length === 0) { e.preventDefault(); return; }
        const first = items[0], last = items[items.length - 1];
        if (e.shiftKey && document.activeElement === first) { e.preventDefault(); last.focus(); }
        else if (!e.shiftKey && document.activeElement === last) { e.preventDefault(); first.focus(); }
    }

    window.eros = {
        // Called once the interactive circuit is attached; automation waits for body[data-ready="true"].
        ready() { document.body.setAttribute('data-ready', 'true'); },
        setLang(lang) {
            document.documentElement.lang = lang;
            document.documentElement.dir = lang === 'ar' ? 'rtl' : 'ltr';
            document.cookie = 'eros_lang=' + lang + '; path=/; max-age=31536000; samesite=lax';
        },
        confirm(message) { return window.confirm(message); },
        focusFirstInvalid() {
            const el = document.querySelector('[aria-invalid="true"]');
            if (el) { el.focus({ preventScroll: true }); el.scrollIntoView({ block: 'center', behavior: 'smooth' }); }
        },
        download(name, type, base64) {
            const bytes = Uint8Array.from(atob(base64), c => c.charCodeAt(0));
            const url = URL.createObjectURL(new Blob([bytes], { type }));
            const a = document.createElement('a');
            a.href = url; a.download = name; document.body.appendChild(a); a.click();
            setTimeout(() => { URL.revokeObjectURL(url); a.remove(); }, 1000);
        },
        trapFocus(el) {
            if (!el) return;
            trap = { el, previous: document.activeElement };
            document.addEventListener('keydown', onTrapKey, true);
            const target = el.querySelector('textarea, input:not([type="hidden"]), select') || el.querySelector(focusable);
            if (target) target.focus();
        },
        releaseFocus() {
            if (!trap) return;
            document.removeEventListener('keydown', onTrapKey, true);
            const prev = trap.previous;
            trap = null;
            if (prev && document.contains(prev)) prev.focus();
        }
    };

    // Static sign-in page: show/hide password and a busy submit button.
    document.addEventListener('click', e => {
        const btn = e.target.closest('.js-toggle-password');
        if (!btn) return;
        const input = document.getElementById(btn.dataset.target);
        const show = input.type === 'password';
        input.type = show ? 'text' : 'password';
        btn.setAttribute('aria-pressed', show ? 'true' : 'false');
        btn.setAttribute('aria-label', show ? btn.dataset.hide : btn.dataset.show);
    });
    document.addEventListener('submit', e => {
        const form = e.target.closest('.js-busy-form');
        if (!form) return;
        const submit = form.querySelector('button[type="submit"]');
        if (submit) {
            setTimeout(() => { submit.disabled = true; }, 0);
            const spinner = submit.querySelector('.js-spinner');
            if (spinner) spinner.hidden = false;
        }
    });
})();
