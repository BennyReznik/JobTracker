// Records the clips for the video guide.
// It fills a DEMO copy of Job Tracker (APP_URL) with made-up jobs, then drives the app
// with Playwright and saves one .webm per scene to public/clips, plus public/clips.json
// with where each clip's useful part starts and ends.
// Never point APP_URL at your real tracker: this script deletes every job first.
import { chromium } from 'playwright';
import { mkdir, writeFile, rm } from 'node:fs/promises';
import path from 'node:path';

// Set by scripts/record.sh, which starts a throwaway copy inside the container.
const APP = process.env.APP_URL;
if (!APP) throw new Error('Run this through scripts/record.sh (see README.md).');
const OUT = path.resolve('public/clips');
const W = 1280;
const H = 720;

// ---------- demo data (all made up) ----------
const day = (offset) => {
  const d = new Date();
  d.setDate(d.getDate() + offset);
  return d.toISOString().slice(0, 10);
};

const demoJobs = [
  {
    company: 'Northwind Labs', role: 'Senior Backend Engineer', status: 'applied', applied: day(-6),
    nextStep: 'Recruiter call', nextDate: day(2), location: 'Haifa',
    carMin: 15, carMax: 30, transitMin: 35, transitMax: 50,
    notes: 'C# and AWS. Hybrid, 3 days in the office.',
  },
  {
    company: 'Contoso Cloud', role: 'Platform Engineer', status: 'interviewing', applied: day(-14),
    nextStep: 'System design interview', nextDate: day(1), location: 'Tel Aviv',
    carMin: 80, carMax: 120, transitMin: 75, transitMax: 105,
    notes: 'Kubernetes and Go. Ask about office days.',
  },
  {
    company: 'Fabrikam AI', role: 'Full Stack Developer', status: 'wishlist', applied: null,
    location: 'Remote', notes: 'Looks interesting. Apply this week.',
  },
  {
    company: 'Tailspin Data', role: 'Data Engineer', status: 'rejected', applied: day(-21),
    location: 'Herzliya', carMin: 75, carMax: 110, transitMin: 85, transitMax: 120,
    notes: 'Outcome: rejection received.',
  },
  {
    company: 'Adatum Security', role: 'Backend Developer', status: 'skipped', applied: null,
    location: 'Petah Tikva', notes: 'Skip reason: 5 office days a week, too far for that.',
  },
  {
    company: 'Litware', role: 'Software Engineer', status: 'applied', applied: day(-3),
    location: 'Yokneam', carMin: 25, carMax: 40, transitMin: 45, transitMax: 70,
    notes: 'Applied with resume only.',
  },
];

async function api(method, url, body) {
  const res = await fetch(APP + url, {
    method,
    headers: body ? { 'Content-Type': 'application/json' } : undefined,
    body: body ? JSON.stringify(body) : undefined,
  });
  if (!res.ok) throw new Error(`${method} ${url}: ${res.status} ${await res.text()}`);
  return res.status === 204 ? null : res.json().catch(() => null);
}

async function seed() {
  const existing = await api('GET', '/api/jobs');
  if (existing.length > 20) throw new Error(`APP_URL has ${existing.length} jobs. Is this your real tracker? Stopping.`);
  for (const j of existing) await api('DELETE', `/api/jobs/${j.id}`);
  // Oldest first, so the list (sorted by last updated) shows them in a nice order.
  for (const j of [...demoJobs].reverse()) await api('POST', '/api/jobs', j);
  await api('PUT', '/api/settings', { leaveFrom: '08:00', leaveTo: '09:00' });
}

// ---------- a visible mouse pointer (Playwright videos don't show one) ----------
const pointerScript = `
  window.addEventListener('DOMContentLoaded', () => {
    const p = document.createElement('div');
    p.id = '__pointer';
    p.innerHTML = '<svg width="26" height="26" viewBox="0 0 24 24"><path d="M4 2l15 9-7 1.6L8.6 20z" fill="white" stroke="black" stroke-width="1.4" stroke-linejoin="round"/></svg>';
    Object.assign(p.style, { position: 'fixed', left: '640px', top: '420px', zIndex: 2147483647,
      pointerEvents: 'none', transition: 'transform 120ms', transformOrigin: '4px 2px' });
    document.body.appendChild(p);
    document.addEventListener('mousemove', (e) => { p.style.left = e.clientX + 'px'; p.style.top = e.clientY + 'px'; }, true);
    document.addEventListener('mousedown', () => { p.style.transform = 'scale(0.8)'; }, true);
    document.addEventListener('mouseup', () => { p.style.transform = 'scale(1)'; }, true);
  });
`;

let mouse = { x: 640, y: 420 };

async function moveTo(page, locator) {
  await locator.scrollIntoViewIfNeeded();
  const box = await locator.boundingBox();
  const x = box.x + Math.min(box.width / 2, 60);
  const y = box.y + box.height / 2;
  const dist = Math.hypot(x - mouse.x, y - mouse.y);
  await page.mouse.move(x, y, { steps: Math.max(8, Math.round(dist / 18)) });
  mouse = { x, y };
}

async function click(page, locator, pause = 500) {
  await moveTo(page, locator);
  await page.waitForTimeout(150);
  await locator.click();
  await page.waitForTimeout(pause);
}

async function type(page, locator, text) {
  await click(page, locator, 150);
  await locator.pressSequentially(text, { delay: 45 });
  await page.waitForTimeout(250);
}

// ---------- recording ----------
const clips = [];

async function record(browser, name, scene) {
  const ctx = await browser.newContext({
    viewport: { width: W, height: H },
    colorScheme: 'dark',
    locale: 'en-GB', // day/month dates and a 24-hour clock
    recordVideo: { dir: path.join(OUT, 'tmp'), size: { width: W, height: H } },
  });
  await ctx.addInitScript(pointerScript);
  const t0 = Date.now();
  const page = await ctx.newPage();
  await page.goto(APP);
  await page.locator('article.card').first().waitFor();
  mouse = { x: 640, y: 420 };
  await page.mouse.move(mouse.x, mouse.y);
  await page.waitForTimeout(700);
  const start = (Date.now() - t0) / 1000;
  const marks = {};
  const mark = (label) => { marks[label] = +((Date.now() - t0) / 1000 - start).toFixed(2); };

  await scene(page, mark);

  await page.waitForTimeout(900);
  const end = (Date.now() - t0) / 1000;
  const video = page.video();
  await ctx.close();
  await video.saveAs(path.join(OUT, `${name}.webm`));
  clips.push({ name, start: +start.toFixed(2), end: +end.toFixed(2), marks });
  console.log(`recorded ${name}: ${(end - start).toFixed(1)} s`);
}

const tile = (page, label) => page.locator('button.stat', { hasText: label });
const card = (page, company) => page.locator('article.card', { hasText: company });

const scenes = {
  // 1. The list, status tiles and search.
  async overview(page) {
    await page.waitForTimeout(600);
    await click(page, tile(page, 'Interviewing'), 1300);
    await click(page, tile(page, 'Skipped'), 1300);
    await click(page, tile(page, 'All'), 700);
    await type(page, page.locator('input[type=search]'), 'Haifa');
    await page.waitForTimeout(1300);
    await page.locator('input[type=search]').fill('');
    await page.waitForTimeout(600);
  },

  // 2. Adding a job.
  async add(page) {
    await click(page, page.getByRole('button', { name: '+ Add job' }), 700);
    const f = page.locator('form.dialog');
    await type(page, f.locator('input[name=company]'), 'Woodgrove Bank');
    await type(page, f.locator('input[name=role]'), 'Senior Software Engineer');
    await moveTo(page, f.locator('select[name=status]'));
    await f.locator('select[name=status]').selectOption('applied');
    await click(page, f.locator('input[name=applied]'), 100);
    await f.locator('input[name=applied]').fill(day(0));
    await type(page, f.locator('input[name=nextStep]'), 'Wait for a reply');
    await type(page, f.locator('input[name=location]'), 'Haifa');
    await type(page, f.locator('input[name=carMin]'), '20');
    await type(page, f.locator('input[name=carMax]'), '35');
    await type(page, f.locator('input[name=transitMin]'), '40');
    await type(page, f.locator('input[name=transitMax]'), '55');
    await type(page, f.locator('textarea[name=notes]'), 'Found on LinkedIn. Hybrid, 2 office days.');
    await click(page, f.getByRole('button', { name: 'Save' }), 1500);
    await moveTo(page, card(page, 'Woodgrove Bank'));
    await page.waitForTimeout(1200);
  },

  // 3. Updating status and next step.
  async update(page) {
    await click(page, card(page, 'Northwind Labs').locator('h2'), 800);
    const f = page.locator('form.dialog');
    await moveTo(page, f.locator('select[name=status]'));
    await f.locator('select[name=status]').selectOption('interviewing');
    await page.waitForTimeout(500);
    await f.locator('input[name=nextStep]').fill('');
    await type(page, f.locator('input[name=nextStep]'), 'Technical interview');
    await click(page, f.locator('input[name=nextDate]'), 100);
    await f.locator('input[name=nextDate]').fill(day(3));
    await page.waitForTimeout(400);
    await click(page, f.getByRole('button', { name: 'Save' }), 1200);
    await click(page, tile(page, 'Interviewing'), 1800);
    await click(page, tile(page, 'All'), 600);
  },

  // 4. Commute times and the leave-home window.
  async commute(page) {
    await moveTo(page, card(page, 'Contoso Cloud').locator('.meta').nth(1));
    await page.waitForTimeout(1500);
    const from = page.locator('.leave input[type=time]').first();
    await click(page, from, 200);
    await from.fill('07:00');
    await from.dispatchEvent('change');
    await page.waitForTimeout(500);
    const to = page.locator('.leave input[type=time]').nth(1);
    await click(page, to, 200);
    await to.fill('07:30');
    await to.dispatchEvent('change');
    await page.waitForTimeout(600);
    await moveTo(page, card(page, 'Contoso Cloud').locator('.meta').nth(1));
    await page.waitForTimeout(2000);
  },

  // 5. Connect your AI app with one click.
  async connect(page) {
    await click(page, page.getByRole('button', { name: /Connect your AI/ }), 1200);
    const d = page.locator('section.dialog');
    await click(page, d.locator('nav button', { hasText: 'Cursor' }), 700);
    await click(page, d.locator('nav button', { hasText: 'VS Code (Copilot)' }), 700);
    await click(page, d.locator('nav button', { hasText: 'Claude Desktop' }), 900);
    await click(page, d.getByRole('button', { name: 'Set it up for me' }), 600);
    await d.locator('pre.result').waitFor();
    await moveTo(page, d.locator('pre.result'));
    await page.waitForTimeout(2800);
    await click(page, d.getByTitle('Close'), 600);
  },

  // 6. Adding your resume (a made-up one) in Your profile.
  async resume(page) {
    await click(page, page.getByRole('button', { name: /Your profile/ }), 1000);
    const d = page.locator('section.dialog');
    await type(page, d.locator('textarea').first(), 'I live in Haifa. Backend roles, up to 3 office days a week.');
    await click(page, d.getByRole('button', { name: 'Save', exact: true }), 700);
    await click(page, d.getByRole('button', { name: 'Paste text' }), 500);
    const box = d.locator('textarea[placeholder="Paste your resume here."]');
    await click(page, box, 200);
    await box.fill(DEMO_RESUME);
    await page.waitForTimeout(900);
    await click(page, d.getByRole('button', { name: 'Save resume' }), 900);
    await moveTo(page, d.locator('pre.text'));
    await page.waitForTimeout(2600);
    await click(page, d.getByTitle('Close'), 600);
  },

  // 7. Using it: the AI app adds jobs from a pasted link and a pasted description.
  // The chat is drawn by Remotion; here the tracker gets the same connector calls an AI app makes,
  // and `mark` records when, so the chat and the app stay in step.
  async use(page, mark) {
    await page.waitForTimeout(500);
    mark('u1'); // the pasted link appears in the chat
    await page.waitForTimeout(3200);
    await mcp('add_job', {
      company: 'Proseware', role: 'Backend Engineer', status: 'wishlist',
      url: 'https://careers.proseware.example/jobs/backend-engineer', location: 'Tel Aviv, near the train station',
      carMin: 80, carMax: 115, transitMin: 70, transitMax: 100,
      notes: 'From the posting: C#, .NET and Azure, 5+ years. Hybrid, 2 office days. Ask about salary and equity.',
    });
    mark('a1'); // the AI app answers
    await page.waitForTimeout(1300);
    await click(page, page.getByRole('button', { name: /Refresh/ }), 400);
    await moveTo(page, card(page, 'Proseware'));
    await page.waitForTimeout(2600);

    mark('u2'); // the pasted description appears
    await page.waitForTimeout(3600);
    await mcp('add_job', {
      company: 'Fourth Coffee', role: 'Senior .NET Developer', status: 'wishlist', location: 'Haifa',
      carMin: 15, carMax: 30, transitMin: 30, transitMax: 50,
      notes: 'From the description: C# and SQL Server, 6+ years, hybrid with 2 office days. Strong match.',
    });
    mark('a2');
    await page.waitForTimeout(1300);
    await click(page, page.getByRole('button', { name: /Refresh/ }), 400);
    await moveTo(page, card(page, 'Fourth Coffee'));
    await page.waitForTimeout(3200);
  },

  // 8. Should I apply? The AI app reads the resume, gives a verdict and drafts a cover letter.
  async fit(page, mark) {
    await page.waitForTimeout(500);
    mark('u1'); // "Should I apply?" with a link
    await page.waitForTimeout(3400);
    await mcp('get_resume', {});
    await mcp('add_job', {
      company: 'Relecloud', role: 'Senior Backend Engineer', status: 'wishlist',
      url: 'https://relecloud.example/careers/senior-backend', location: 'Haifa',
      carMin: 15, carMax: 25, transitMin: 30, transitMax: 45,
      notes: 'Fit: good fit. Strengths: 8 years of C# and .NET, AWS, Kubernetes. Gaps: no Kafka. Hybrid, 2 office days.',
    });
    mark('a1'); // the verdict and the three choices
    await page.waitForTimeout(1300);
    await click(page, page.getByRole('button', { name: /Refresh/ }), 400);
    await moveTo(page, card(page, 'Relecloud'));
    await page.waitForTimeout(4200);

    mark('u2'); // "Draft a cover letter"
    await page.waitForTimeout(3000);
    const id = (await api('GET', '/api/jobs')).find((j) => j.company === 'Relecloud').id;
    await mcp('update_job', { id, notesAppend: `Cover letter drafted on ${day(0)}.` });
    mark('a2'); // the letter
    await page.waitForTimeout(5200);

    mark('u3'); // "Sent it"
    await page.waitForTimeout(2600);
    await mcp('update_job', { id, status: 'applied', applied: day(0) });
    mark('a3');
    await page.waitForTimeout(1300);
    await click(page, page.getByRole('button', { name: /Refresh/ }), 400);
    await moveTo(page, card(page, 'Relecloud'));
    await page.waitForTimeout(3200);
  },
};

// A made-up resume for the demo.
const DEMO_RESUME = `Dana Example
Senior Backend Engineer · Haifa

Experience
Northwind Traders, Senior Software Engineer (2020 to now)
- Built C# and .NET services on AWS that handle 2 million orders a day
- Moved 14 services to Kubernetes and cut cloud costs by 30%

Contoso, Software Engineer (2017 to 2020)
- Wrote REST APIs in C# with SQL Server

Skills: C#, .NET, AWS, Kubernetes, SQL Server, Docker`;

// Calls the tracker's AI connector (MCP) the same way an AI app does.
let mcpId = 0;
async function mcp(name, args) {
  const res = await fetch(APP + '/mcp', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', Accept: 'application/json, text/event-stream' },
    body: JSON.stringify({ jsonrpc: '2.0', id: ++mcpId, method: 'tools/call', params: { name, arguments: args } }),
  });
  const text = await res.text();
  if (!res.ok || text.includes('"isError":true')) throw new Error(`MCP ${name} failed: ${res.status} ${text}`);
}

await rm(OUT, { recursive: true, force: true });
await mkdir(OUT, { recursive: true });
await seed();
const browser = await chromium.launch({ args: ['--lang=en-GB'] });
try {
  for (const [name, scene] of Object.entries(scenes)) await record(browser, name, scene);
} finally {
  await browser.close();
}
await rm(path.join(OUT, 'tmp'), { recursive: true, force: true });
await writeFile(path.resolve('public/clips.json'), JSON.stringify(clips, null, 2));
console.log('done:', clips.map((c) => c.name).join(', '));
