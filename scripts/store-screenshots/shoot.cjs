// The shots themselves: signs the featured member in, opens each page at each device's size and puts it under a tagline.
// node shoot.cjs [device...]; see README.md.
const {chromium} = require('playwright');
const fs = require('fs'), path = require('path');
const base = process.env.APP_URL ?? 'http://localhost:5120', gateway = process.env.GATEWAY_URL ?? 'http://localhost:5110';
const out = path.resolve(process.env.OUT ?? 'out');
const [user, password] = [process.env.SHOT_USER ?? 'persona-tess', process.env.SHOT_PASSWORD ?? 'load-test'];

// width x height is the file; css is how wide the app thinks the screen is.
const devices = {
    'iphone-6.9': {width: 1320, height: 2868, css: 440},
    'ipad-13': {width: 2064, height: 2752, css: 1032},
    'android-phone': {width: 1080, height: 1920, css: 432},
    'android-tablet': {width: 1440, height: 2560, css: 900},
    'android-tv': {width: 1920, height: 1080, css: 960, tv: true},
};
const pages = [
    {name: 'home', url: '/', says: 'All your shows in one place', color: ['#3b1d5e', '#7a2f8f'], focus: '.show-card >> nth=1'},
    {name: 'up-next', url: '/up-next', says: 'Pick up where you left off', color: ['#8a2c0d', '#d9541e'], from: '.up-next:has(button)', focus: '.up-next button'},
    {name: 'show', url: 'show:' + (process.env.SHOW ?? 'The Lighthouse Keepers'), says: 'Every season, episode and score', color: ['#0d2b45', '#2f6485'], focus: 'main select', tvFrom: 'main .poster.large'},
    {name: 'calendar', url: '/shows?view=calendar', says: 'What’s on, day by day', color: ['#0f4c4a', '#1f8a80']},
    {name: 'tonight', url: '/tonight', says: 'Plan an evening that fits', color: ['#1e2a5e', '#4456b8'], focus: 'button:text-is("2 h")'},
    {name: 'for-you', url: '/for-you', says: 'Picks that match your taste', color: ['#6d1b3b', '#b83a63'], from: '.show-card', focus: '.show-card >> nth=1'},
    {name: 'my-shows', url: '/shows', says: 'Your library, light or dark', color: ['#0b0f1c', '#2c3350'], dark: true, focus: '.show-card >> nth=2'},
    {name: 'year', url: '/year', says: 'Look back on your year in TV', color: ['#5a3a06', '#b5791a']},
];
// from: on a phone, start the picture here rather than at the top. focus: what the remote is on, on a television.
const tvPages = ['home', 'my-shows', 'show', 'up-next', 'for-you', 'tonight'];

// The apps have no scrollbar. The mock's footer says the shows are invented; with real ones it credits their source, and stays.
const hide = '::-webkit-scrollbar{display:none}' + (process.env.SHOW ? '' : ' .app-footer{display:none!important}');
const inline = (bytes, type) => `data:image/${type};base64,${bytes.toString('base64')}`;

(async () => {
    const wanted = process.argv.slice(2);
    const browser = await chromium.launch();
    const first = await browser.newContext();
    const door = await first.newPage();
    await door.goto(base + '/account/login?returnUrl=/');
    await door.fill('#username', user);
    await door.fill('#password', password);
    await door.press('#password', 'Enter');
    await door.waitForURL(base + '/');
    const storageState = await first.storageState();
    const shows = (await (await door.request.get(gateway + '/catalog/api/v1/shows?pageSize=100')).json()).items;
    await first.close();
    const address = url => url.startsWith('show:') ? '/shows/' + found.id : url;
    const [found] = (await (await fetch(`${gateway}/catalog/api/v1/shows?search=${encodeURIComponent(pages.find(p => p.name === 'show').url.slice(5))}`)).json()).items;
    const problems = [];

    async function shoot(name, d, page, number) {
        const band = d.tv ? 0 : Math.round(d.height * .125), edge = d.tv ? 0 : Math.round(d.width * .035);
        const scale = (d.width - 2 * edge) / d.css;
        const context = await browser.newContext({
            storageState, viewport: {width: d.css, height: Math.ceil((d.height - band) / scale)}, deviceScaleFactor: scale,
            hasTouch: !d.tv, isMobile: !d.tv, colorScheme: page.dark || d.tv ? 'dark' : 'light',
        });
        const tab = await context.newPage();
        await tab.goto(base + address(page.url));
        await tab.addStyleTag({content: hide});
        await tab.waitForTimeout(1500);
        const busy = () => /Loading…|Planning…|Adding up|Working/.test(document.querySelector('main').innerText)
            || [...document.images].some(e => !e.complete && e.getBoundingClientRect().top < innerHeight * 1.5 && e.getBoundingClientRect().left < innerWidth);
        for (let calm = 0, n = 0; calm < 3 && n < 60; n++) {
            calm = await tab.evaluate(busy) ? 0 : calm + 1;
            await tab.waitForTimeout(500);
        }
        if (d.tv) {
            // As the app does on a television: the bigger layout, and arrows that move the focus.
            await tab.evaluate(async () => { (await import(new URL('_content/TvTracker.UI/tv.js', document.baseURI))).start?.(); });
            const on = tab.locator(page.focus).first();
            await on.focus();
            // Clear of the pinned header; the show's own picture is above its controls.
            await on.evaluate((e, [first, room]) => scrollBy(0, (first && document.querySelector(first) || e).getBoundingClientRect().top - room), [page.tvFrom, page.tvFrom ? 85 : 125]);
            await tab.waitForTimeout(600);
        } else if (page.from && d.css < 600) {
            await tab.locator(page.from).first().evaluate(e => scrollBy(0, e.getBoundingClientRect().top - 90));
            await tab.waitForTimeout(600);
        }
        const wrong = await tab.evaluate(() => ({
            alerts: [...document.querySelectorAll('[role=alert]')].map(e => e.innerText.trim()).filter(Boolean),
            loading: /Loading…/.test(document.querySelector('main').innerText),
            affiliate: !!document.querySelector('.affiliate-note'),
            broken: [...document.images].filter(e => e.complete && !e.naturalWidth).length,
            sideways: document.documentElement.scrollWidth - innerWidth,
        }));
        if (wrong.alerts.length || wrong.loading || wrong.affiliate || wrong.broken || wrong.sideways > 0) problems.push(`${name}/${page.name}: ${JSON.stringify(wrong)}`);
        const image = inline(await tab.screenshot(), 'png');
        await context.close();

        const frame = await browser.newPage({viewport: {width: d.width, height: d.height}});
        const size = Math.round(Math.min(d.width * .062, band * .3));
        await frame.setContent(`<style>*{margin:0;box-sizing:border-box}
            body{width:100vw;height:100vh;background:linear-gradient(160deg,${page.color});overflow:hidden}
            h1{height:${band}px;display:grid;place-items:center;font:800 ${size}px/1.1 "Inter Display",Inter,sans-serif;letter-spacing:-.02em;color:#fff}
            img{display:block;width:${d.width - 2 * edge}px;margin:0 auto;border-radius:${edge * 1.2}px ${edge * 1.2}px 0 0}</style>
            ${band ? `<h1>${page.says}</h1>` : ''}<img src="${image}">`);
        await frame.waitForTimeout(200);
        await frame.screenshot({path: path.join(out, name, `${number}-${page.name}.jpg`), type: 'jpeg', quality: 93});
        await frame.close();
    }

    for (const [name, d] of Object.entries(devices).filter(([n]) => !wanted.length || wanted.includes(n))) {
        fs.mkdirSync(path.join(out, name), {recursive: true});
        const list = d.tv ? tvPages.map(n => pages.find(p => p.name === n)) : pages;
        for (let i = 0; i < list.length; i += 4) await Promise.all(list.slice(i, i + 4).map((p, n) => shoot(name, d, p, i + n + 1)));

        // One look at the whole set.
        const files = fs.readdirSync(path.join(out, name)).filter(f => f.endsWith('.jpg'));
        const sheet = await browser.newPage({viewport: {width: 1600, height: 300}});
        await sheet.setContent(`<style>body{margin:12px;display:grid;grid-template-columns:repeat(${d.tv ? 3 : 8},1fr);gap:12px;background:#ddd}img{width:100%;display:block}</style>` +
            files.map(f => `<img src="${inline(fs.readFileSync(path.join(out, name, f)), 'jpeg')}">`).join(''));
        await sheet.waitForTimeout(500);
        await sheet.screenshot({path: path.join(out, `${name}-overview.png`), fullPage: true});
        await sheet.close();
        console.log(`${name}: ${list.length} at ${d.width}x${d.height}`);
    }
    if (!wanted.length || wanted.includes('graphics')) {
        // Google Play's feature graphic and TV banner: the mark and the name over a wall of the posters.
        const mark = inline(fs.readFileSync(path.join(__dirname, '../../src/Clients/WebApp/wwwroot/icon-512.png')), 'png');
        const wall = [...shows, ...shows].map(s => `<img src="${s.posterUrl}">`).join('');
        for (const [name, width, height] of [['play-feature-graphic', 1024, 500], ['play-tv-banner', 1280, 720]]) {
            const tab = await browser.newPage({viewport: {width, height}});
            await tab.setContent(`<style>*{margin:0;box-sizing:border-box}body{width:100vw;height:100vh;overflow:hidden;background:#140c22}
                .wall{position:absolute;inset:-18% -4%;display:grid;grid-template-columns:repeat(9,1fr);gap:1.1vw;transform:rotate(-7deg)}.wall img{width:100%;border-radius:.7vw}
                .shade{position:absolute;inset:0;background:radial-gradient(ellipse at center,#140c22f2 22%,#140c22b0 55%,#140c2255)}
                .name{position:absolute;inset:0;display:flex;align-items:center;justify-content:center;gap:2.5vw;color:#fff;font:800 7.6vw/1 "Inter Display",Inter,sans-serif;letter-spacing:-.03em}.name img{width:15vw}</style>
                <div class="wall">${wall}</div><div class="shade"></div><div class="name"><img src="${mark}">${process.env.APP_NAME ?? 'TV Tracker'}</div>`);
            await tab.waitForTimeout(1200);
            await tab.screenshot({path: path.join(out, name + '.jpg'), type: 'jpeg', quality: 93});
            await tab.close();
        }
        console.log('graphics: feature graphic 1024x500, TV banner 1280x720');
    }
    await browser.close();
    if (problems.length) {
        console.log('Look at these before using them:\n' + problems.join('\n'));
        process.exitCode = 1;
    }
})();
