chrome.runtime.onMessage.addListener((message, sender, respond) => {
    if (message?.type !== 'work-system-login' || sender.id !== chrome.runtime.id ||
        sender.frameId !== 0 || !sender.tab || typeof sender.url !== 'string' ||
        !/^#wsl=[a-f0-9]{48}$/.test(new URL(sender.url).hash)) return;

    chrome.runtime.sendNativeMessage('com.worksystemlauncher.edge', {
        url: sender.url, nonce: new URL(sender.url).hash.slice(5)
    }, response => {
        if (chrome.runtime.lastError) respond(null);
        else respond(response ?? null);
    });
    return true;
});
