const runWorkSystemLogin = (data => {
    const normalize = value => String(value ?? '').replace(/\s+/g, '').trim();
    const visible = node => {
        if (!node || node.matches(':disabled,[readonly],[aria-disabled="true"]') ||
            !node.getClientRects().length) return false;
        const style = node.ownerDocument.defaultView.getComputedStyle(node);
        return style.visibility === 'visible' && style.display !== 'none';
    };
    const text = node => normalize(node.getAttribute('aria-label') || node.value || node.textContent || node.title);
    const controls = 'button, input[type="submit"], input[type="button"], a, [role="button"]';
    const unique = items => items.length === 1 ? items[0] : null;
    const shown = (root, selector) => [...root.querySelectorAll(selector)].filter(visible);
    const byText = (root, caption) => unique(shown(root, controls).filter(node => text(node) === normalize(caption)));
    const populate = (field, value) => {
        if (field.value) return field.value === value;
        const view = field.ownerDocument.defaultView;
        Object.getOwnPropertyDescriptor(view.HTMLInputElement.prototype, 'value').set.call(field, value);
        field.dispatchEvent(new view.Event('input', { bubbles: true }));
        field.dispatchEvent(new view.Event('change', { bubbles: true }));
        return field.value === value;
    };
    const hints = field => [field.id, field.name, field.placeholder, field.title, field.getAttribute('aria-label'),
        ...Array.from(field.labels ?? [], label => label.textContent)].join(' ');
    const certificateHint = /인증서|공동인증|cert(?:ificate)?[_-]?(?:pass|pwd)/i;
    const localForm = (button, form) => {
        if (!form) return true;
        if (button.form && button.form !== form) return false;
        const destination = new URL(button.getAttribute('formaction') || form.action, form.ownerDocument.URL);
        const method = button.getAttribute('formmethod') || form.method;
        const scriptButton = button.matches('button[type="button"],input[type="button"]') &&
            !button.hasAttribute('formaction');
        return destination.origin === data.origin && (scriptButton || method.toLowerCase() === 'post');
    };
    const documents = doc => [doc, ...shown(doc, 'iframe, frame').flatMap(frame => {
        try {
            const nested = frame.contentDocument;
            return nested && nested.defaultView?.origin === data.origin ? documents(nested) : [];
        } catch {
            return [];
        }
    })];

    if (location.origin !== data.origin) return 'other';
    const loginPage = location.pathname === data.path;
    if (data.certificateButton && !data.certificateConfirmed) {
        if (!data.certificateOpened && loginPage) {
            const open = data.certificateButtonId
                ? document.getElementById(data.certificateButtonId) : byText(document, data.certificateButton);
            if (!visible(open) || text(open) !== normalize(data.certificateButton)) return 'waiting';
            if (data.certificateAccountField) {
                const id = document.getElementById(data.certificateAccountField);
                if (!visible(id) || !data.id || !populate(id, data.id)) return 'account-manual';
            }
            open.click();
            return 'certificate-opened';
        }
        if (!data.certificateOpened) return 'waiting';
        const matches = [];
        for (const doc of documents(document)) {
            for (const field of shown(doc, 'input[type="password"], input[id="xwup_certselect_tek_input1"]')) {
                const dialog = field.closest('[role="dialog"],dialog,[aria-modal="true"]');
                const heading = dialog?.querySelector('h1,h2,h3,h4,[role="heading"]');
                const vendorConfirm = field.id === 'xwup_certselect_tek_input1'
                    ? doc.getElementById('xwup_OkButton') : null;
                if (vendorConfirm || certificateHint.test(hints(field)) || (heading && certificateHint.test(heading.textContent)))
                    matches.push({ field, scope: dialog || field.form || doc, vendorConfirm });
            }
        }
        const match = unique(matches);
        if (!match) return 'certificate-waiting';
        if (match.vendorConfirm) {
            // The password field is shown while XecureWeb is still enumerating certificates.
            const rows = shown(match.scope, '[role="grid"] tbody tr[role="row"]')
                .filter(row => row.cells.length >= 3);
            if (rows.length === 0) return 'certificate-loading';
            const selected = rows.filter(row => row.getAttribute('aria-selected') === 'true' &&
                row.classList.contains('xwup-tableview-selected-row'));
            if (selected.length !== 1) return 'certificate-unselected';
        }
        if (!data.certificatePassword) return 'certificate-manual';
        const confirm = match.vendorConfirm && visible(match.vendorConfirm)
            ? match.vendorConfirm : byText(match.scope, '확인');
        const certificates = shown(match.scope, 'input[type="radio"]');
        const vendorButton = confirm === match.vendorConfirm && confirm?.type === 'button' && !confirm.form;
        if (!confirm || (!vendorButton && certificates.length > 0 && !certificates.some(input => input.checked)) ||
            (!vendorButton && !localForm(confirm, match.field.form)) || !populate(match.field, data.certificatePassword))
            return 'certificate-waiting';
        confirm.click();
        return 'certificate-submitted';
    }

    if (!loginPage && !data.certificateConfirmed) return 'other';
    if (!data.id || !data.password) return 'account-manual';
    const passwords = shown(document, 'input[type="password"]').filter(field => !certificateHint.test(hints(field)));
    const password = unique(passwords);
    if (!password) return 'waiting';
    const scope = password.form || document;
    const user = unique(shown(scope, 'input').filter(field => ['text', 'email', 'tel'].includes(field.type) &&
        (field.autocomplete === 'username' || field.type === 'email' ||
            /^(?:user(?:name|_?id)?|login_?id|mail_?id|id|email|member_?id|emp_?id)$/i.test(field.id) ||
            /^(?:user(?:name|_?id)?|login_?id|mail_?id|id|email|member_?id|emp_?id)$/i.test(field.name) ||
            /아이디|사용자\s*ID/i.test(hints(field)))));
    const login = byText(scope, '로그인') || (data.knownLoginButton
        ? unique(shown(scope, controls).filter(node => node.id === data.knownLoginButton))
        : null);
    if (!user || !login || !localForm(login, password.form)) return 'waiting';
    if (!populate(user, data.id) || !populate(password, data.password)) return 'account-manual';
    login.click();
    return 'account-submitted';
});
