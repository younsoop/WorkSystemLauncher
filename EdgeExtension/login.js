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
    if (location.origin !== data.origin) return 'other';
    const loginPage = location.pathname === data.path;
    if (!loginPage) return 'other';
    if (data.certificateButton) {
        const open = data.certificateButtonId
            ? document.getElementById(data.certificateButtonId) : byText(document, data.certificateButton);
        if (!visible(open) || text(open) !== normalize(data.certificateButton)) return 'waiting';
        if (data.certificateAccountField) {
            const id = document.getElementById(data.certificateAccountField);
            if (!visible(id) || !data.id || !populate(id, data.id)) return 'account-manual';
        }
        open.click();
        return 'certificate-manual';
    }

    if (!data.id || !data.password) return 'account-manual';
    if (data.learningLogin) {
        const user = unique(shown(document, 'input[type="text"][placeholder="ID : 사원 ID"], input:not([type])[placeholder="ID : 사원 ID"]'));
        const password = unique(shown(document, 'input[type="password"][placeholder="PW : 사원 ID"]'));
        if (!user || !password || user.form !== password.form) return 'waiting';
        const login = unique([...((password.form || document).querySelectorAll(controls))]
            .filter(node => node.getClientRects().length && text(node) === '로그인'));
        if (!login || !localForm(login, password.form)) return 'waiting';
        if (!populate(user, data.id) || !populate(password, data.password)) return 'account-manual';
        if (!visible(login)) return 'waiting';
        login.click();
        return 'account-submitted';
    }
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
