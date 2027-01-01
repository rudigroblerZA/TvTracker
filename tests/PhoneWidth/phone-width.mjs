// Opens the web app's pages as a phone shows them and fails when one is wider than the screen, which on a phone lets
// the whole page slide sideways, or when words stick out of the card or button they are in. It needs the app running (dotnet run --project src/TvTracker.AppHost) and a Chrome:
//
//   npm ci --prefix tests/PhoneWidth
//   node tests/PhoneWidth/phone-width.mjs [http://localhost:5120]
//
// CHROME_PATH names the browser to use; without it, the Chrome installed on the machine.
import { chromium } from 'playwright-core';

const site = (process.argv[2] ?? 'http://localhost:5120').replace(/\/$/, '');

// The narrowest phones there are, a common one, and that one with its text enlarged (the phone's own setting).
const screens = [
  { width: 320, text: 100 },
  { width: 360, text: 100 },
  { width: 393, text: 100 },
  { width: 360, text: 130 },
];

// A new page goes in the list of whoever it is for, when its flag is on by default.
const visitor = ['/', '/shows', '/discover', '/lists', '/universes', '/calendar', '/about', '/privacy', '/terms', '/settings'];
const member = ['/', '/shows', '/discover', '/up-next', '/calendar', '/tonight', '/for-you', '/insights', '/stats', '/year', '/streaks',
  '/backlog', '/waiting', '/lists', '/universes', '/feed', '/inbox', '/blend', '/mixtape', '/match', '/milestones', '/networks',
  '/settings', '/settings/plan', '/settings/family', '/settings/import'];
const admin = ['/settings', '/settings/flags', '/settings/plans', '/settings/branding', '/settings/affiliates', '/settings/financials',
  '/settings/revenue', '/moderation'];

// Names and addresses are the member's own and can be long; the development ones are short, so they stand in for one.
const longAddress = 'bartholomew.featherstonehaugh-cholmondeley@mail.example.com';

/** Runs in the page: null when it fits, else how wide it is and the elements that stick out. */
function tooWide(width) {
  // The stylesheet cuts off what sticks out (.app); with that in place nothing could be seen to.
  document.querySelector('.app')?.style.setProperty('overflow-x', 'visible');
  const wide = Math.max(document.documentElement.scrollWidth, document.body.scrollWidth);
  if (wide <= width + 1) return null;
  // Inside something that scrolls or cuts off by itself, and fits, it is not what makes the page wide.
  const cutOff = e => {
    for (let around = e.parentElement; around && around !== document.body; around = around.parentElement) {
      if (getComputedStyle(around).overflowX !== 'visible' && around.getBoundingClientRect().right <= width + 1) return true;
    }
    return false;
  };
  const out = [...document.querySelectorAll('body *')].filter(e => {
    const box = e.getBoundingClientRect();
    return box.width > 0 && box.right > width + 1 && !cutOff(e);
  });
  const innermost = out.filter(e => !out.some(other => other !== e && e.contains(other)));
  return {
    wide,
    by: innermost.slice(0, 4).map(e => `<${e.tagName.toLowerCase()} class="${e.getAttribute('class') ?? ''}"> to ${Math.round(e.getBoundingClientRect().right)}: ${(e.textContent ?? '').trim().slice(0, 40)}`),
  };
}

/**
 * Runs in the page: words that stick out of the side of a card, button or label they are in, though the page itself fits.
 * What is placed by hand (a badge over a poster) or scrolls or is cut short with "…" is left out.
 */
function outOfTheirBox() {
  const plain = 'rgba(0, 0, 0, 0)';
  const isBox = style => style.display !== 'inline'
    && (style.backgroundColor !== plain || style.backgroundImage !== 'none'
      || (parseFloat(style.borderRightWidth) > 0 && parseFloat(style.borderLeftWidth) > 0));
  const found = [];
  const texts = document.createTreeWalker(document.querySelector('.app') ?? document.body, NodeFilter.SHOW_TEXT);
  while (texts.nextNode()) {
    const text = texts.currentNode;
    if (!text.data.trim() || text.parentElement.closest('option, script, style, svg')) continue;
    const words = document.createRange();
    words.selectNodeContents(text);
    // One a line; those of nothing are hidden, or folded away for a screen reader only.
    const lines = [...words.getClientRects()].filter(line => line.width > 1 && line.height > 1);
    if (lines.length === 0) continue;
    const left = Math.min(...lines.map(line => line.left)), right = Math.max(...lines.map(line => line.right));
    for (let around = text.parentElement; around && around !== document.body; around = around.parentElement) {
      const style = getComputedStyle(around);
      if (style.overflowX !== 'visible' && !around.matches('.app')) break;
      const box = around.getBoundingClientRect();
      if (isBox(style) && (right > box.right + 1 || left < box.left - 1)) {
        found.push(`"${text.data.trim().slice(0, 40)}" sticks out of <${around.tagName.toLowerCase()} class="${around.getAttribute('class') ?? ''}"> by ${Math.round(Math.max(right - box.right, box.left - left))}px`);
        break;
      }
      if (style.position === 'absolute' || style.position === 'fixed') break;
    }
  }
  return found;
}

/** Runs in the page: resolves once it shows something and has stopped changing. */
function settled() {
  return new Promise((resolve, reject) => {
    const started = Date.now();
    let changed = Date.now();
    const watch = new MutationObserver(() => { changed = Date.now(); });
    watch.observe(document.documentElement, { childList: true, subtree: true, characterData: true });
    const timer = setInterval(() => {
      const ready = document.querySelector('.app-main')?.innerText.trim() && Date.now() - changed > 700;
      if (!ready && Date.now() - started < 15000) return;
      clearInterval(timer);
      watch.disconnect();
      if (ready || document.querySelector('.app-main')?.innerText.trim()) resolve();
      else reject(new Error('nothing was shown'));
    }, 100);
  });
}

/**
 * Runs in the page: a new address for the example ones, whatever is folded open, and one wide font. The stylesheet takes
 * the device's own font, so without this a page could fit here and not on a phone, or on CI's machine.
 */
function lengthen(address) {
  const font = document.createElement('style');
  font.textContent = 'body { font-family: "DejaVu Sans", Verdana, sans-serif !important; }';
  document.head.append(font);
  document.querySelectorAll('details').forEach(d => { d.open = true; });
  const texts = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
  while (texts.nextNode()) {
    texts.currentNode.data = texts.currentNode.data.replace(/[\w.-]+@example\.com/g, address);
  }
}

const problems = [];

async function measure(page, where) {
  for (const { width, text } of screens) {
    await page.setViewportSize({ width, height: 780 });
    await page.evaluate(percent => {
      document.documentElement.style.fontSize = `${percent}%`;
      return new Promise(done => requestAnimationFrame(() => requestAnimationFrame(done)));
    }, text);
    const found = await page.evaluate(tooWide, width);
    const at = `${where} at ${width}px${text === 100 ? '' : `, text at ${text}%`}`;
    if (found) problems.push(`${at} is ${found.wide}px wide\n    ${found.by.join('\n    ')}`);
    const out = await page.evaluate(outOfTheirBox);
    if (out.length > 0) problems.push(`${at} has words outside their box\n    ${out.slice(0, 4).join('\n    ')}`);
  }
}

async function check(browser, who, pages) {
  const context = await browser.newContext({ viewport: { width: 360, height: 780 }, isMobile: true, hasTouch: true });
  if (who !== 'visitor') {
    const page = await context.newPage();
    await page.goto(`${site}/account/login?returnUrl=%2F`);
    await measure(page, 'The sign-in page');
    await page.fill('#username', who);
    await page.fill('#password', who);
    await page.click('[type=submit]');
    await page.waitForSelector('.account-me', { state: 'attached', timeout: 60000 });
    await page.close();
  }
  const left = [...pages];
  await Promise.all(Array.from({ length: 3 }, async () => {
    const page = await context.newPage();
    for (let path = left.shift(); path; path = left.shift()) {
      try {
        await page.setViewportSize({ width: 360, height: 780 });
        await page.goto(site + path, { waitUntil: 'domcontentloaded' });
        await page.waitForSelector('.app-main', { timeout: 30000 });
        await page.evaluate(settled);
        // A page that broke, isn't there or lost the sign-in would fit any screen.
        if (await page.locator('.page-broke, .session-ended').count() > 0) throw new Error('the page broke, or the session ended');
        const title = await page.locator('.app-main').innerText();
        if (/^(Not found|Not available)/.test(title.trim())) throw new Error(title.trim().split('\n')[0]);
        if (who !== 'visitor' && await page.locator('.account-me').count() === 0) throw new Error('not signed in');
        await page.evaluate(lengthen, longAddress);
        await measure(page, `${path} (${who})`);
      } catch (e) {
        problems.push(`${path} (${who}) couldn't be checked: ${e.message.split('\n')[0]}`);
      }
    }
    await page.close();
  }));
  await context.close();
}

const browser = await chromium.launch(process.env.CHROME_PATH ? { executablePath: process.env.CHROME_PATH } : { channel: 'chrome' });
try {
  await check(browser, 'visitor', visitor);
  await check(browser, 'demo', member);
  await check(browser, 'admin', admin);
} finally {
  await browser.close();
}

const total = visitor.length + member.length + admin.length;
if (problems.length > 0) {
  console.error(`${problems.length} problem(s) in ${total} pages:\n`);
  problems.forEach(p => console.error(`  ${p}`));
  process.exit(1);
}
console.log(`${total} pages fit a phone's screen, and their words their cards, at ${screens.length} widths and text sizes.`);
