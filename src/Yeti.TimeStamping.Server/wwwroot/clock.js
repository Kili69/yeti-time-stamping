(() => {
    const language = document.documentElement.lang || undefined;
    const zone = Intl.DateTimeFormat().resolvedOptions().timeZone;
    const format = (timeZone) => ({
        time: new Intl.DateTimeFormat(language, { timeZone, hour: '2-digit', minute: '2-digit', second: '2-digit', hourCycle: 'h23' }),
        date: new Intl.DateTimeFormat(language, { timeZone, weekday: 'short', year: 'numeric', month: '2-digit', day: '2-digit' })
    });
    const utc = format('UTC');
    const local = format(zone);
    const set = (id, text) => { document.getElementById(id).textContent = text; };
    set('clock-zone', '(' + zone + ')');
    const tick = () => {
        const now = new Date();
        set('clock-utc', utc.time.format(now));
        set('clock-utc-date', utc.date.format(now));
        set('clock-local', local.time.format(now));
        set('clock-local-date', local.date.format(now));
        setTimeout(tick, 1000 - now.getMilliseconds());
    };
    tick();
})();
