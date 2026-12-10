(() => {
    const links = [...document.querySelectorAll('.site-nav a[href^="#"]')];
    const sections = links.map(link => document.querySelector(link.hash)).filter(Boolean);
    if (!sections.length)
        return;
    const update = () => {
        const offset = document.querySelector('.site-nav').offsetHeight + 40;
        const atBottom = window.innerHeight + window.scrollY >= document.documentElement.scrollHeight - 2;
        let current = sections[0];
        for (const section of sections)
            if (section.getBoundingClientRect().top <= offset)
                current = section;
        if (atBottom)
            current = sections[sections.length - 1];
        links.forEach(link => {
            const active = link.hash === '#' + current.id;
            link.classList.toggle('active', active);
            if (active) link.setAttribute('aria-current', 'location'); else link.removeAttribute('aria-current');
        });
    };
    let queued = false;
    const schedule = () => {
        if (queued) return;
        queued = true;
        requestAnimationFrame(() => { queued = false; update(); });
    };
    window.addEventListener('scroll', schedule, { passive: true });
    window.addEventListener('resize', schedule);
    update();
})();
