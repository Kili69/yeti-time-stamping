(() => {
    const panel = document.getElementById('offset-panel');
    if (!panel)
        return;
    const language = document.documentElement.lang || undefined;
    const number = new Intl.NumberFormat(language, { minimumFractionDigits: 1, maximumFractionDigits: 1, signDisplay: 'always' });
    const plain = new Intl.NumberFormat(language, { maximumFractionDigits: 0 });
    const value = document.getElementById('offset-value');
    const state = document.getElementById('offset-state');
    const list = document.getElementById('offset-sources');
    const fill = (template, age, limit) => template.replace('#AGE#', age).replace('#LIMIT#', limit);

    const show = (text, status) => {
        value.textContent = text;
        panel.dataset.status = status;
        panel.hidden = false;
    };

    const render = (status, serverNow) => {
        const age = Math.max(0, Math.round((serverNow - Date.parse(status.checkedAtUtc)) / 1000));
        const stale = age > status.maximumAgeSeconds;
        show(number.format(status.offsetMilliseconds) + ' ms', stale ? 'stale' : 'ok');
        state.textContent = stale
            ? fill(panel.dataset.stale, plain.format(age))
            : fill(panel.dataset.checked, plain.format(age), plain.format(status.maximumOffsetMilliseconds));
        list.replaceChildren(...(status.sources || []).map(source => {
            const item = document.createElement('li');
            const name = document.createElement('span');
            name.className = 'source-name';
            name.textContent = source.server;
            const result = document.createElement('span');
            result.className = 'source-offset';
            if (source.offsetMilliseconds == null) {
                item.className = 'down';
                result.textContent = panel.dataset.down;
            } else {
                item.className = source.inQuorum ? 'in' : 'out';
                result.textContent = number.format(source.offsetMilliseconds) + ' ms';
                if (!source.inQuorum)
                    item.title = panel.dataset.outlier;
            }
            item.append(name, result);
            return item;
        }));
    };

    const refresh = async () => {
        try {
            const response = await fetch('/clock-status', { cache: 'no-store' });
            if (!response.ok)
                throw new Error(String(response.status));
            const serverNow = Date.parse(response.headers.get('Date') || '') || Date.now();
            render(await response.json(), serverNow);
        } catch {
            show('--', 'unavailable');
            state.textContent = panel.dataset.unavailable;
            list.replaceChildren();
        }
    };

    refresh();
    setInterval(refresh, 10000);
})();
