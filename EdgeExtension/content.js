(() => {
    if (window.top !== window || !/^#wsl=[a-f0-9]{48}$/.test(location.hash)) return;
    const original = location.href;

    chrome.runtime.sendMessage({ type: 'work-system-login' }, async account => {
        const failure = chrome.runtime.lastError;
        if (location.href === original) history.replaceState(history.state, '', location.pathname + location.search);
        if (failure || !account || location.origin !== account.origin || location.pathname !== account.path) return;

        account.certificateOpened = false;
        account.certificateConfirmed = false;
        const expires = Date.now() + 120_000;
        try {
            while (Date.now() < expires && location.origin === account.origin) {
                const result = runWorkSystemLogin(account);
                if (result === 'certificate-opened') account.certificateOpened = true;
                if (['certificate-submitted', 'account-submitted', 'certificate-manual', 'account-manual', 'other'].includes(result)) break;
                await new Promise(resolve => setTimeout(resolve, 350));
            }
        } finally {
            account.password = '';
            account.certificatePassword = '';
        }
    });
})();
