// Captures the README screenshots from a REAL SkillHub window that runs against a throwaway demo profile.
//
//   node tests/live/capture-screenshots.mjs <path to SkillHub.exe> [output folder]
//
// The app starts with --home <temp folder>, which moves ~/.skillhub, every AI tool folder (~/.claude, ~/.agents,
// ~/.gemini, ~/.codex), AppData and the WebView2 profile into that folder, and gives it its own single-instance lock
// and MCP pipe. Your own library and running SkillHub are never read or touched. The window runs on a hidden desktop
// through ghostrun. Before each screenshot is saved, the page text is checked for your user name, your home path and
// the names of the skills in your real ~/.skillhub/skills; a match aborts without saving.
import { spawn } from 'node:child_process';
import { existsSync, readdirSync } from 'node:fs';
import { mkdir, rm, writeFile } from 'node:fs/promises';
import { homedir, tmpdir, userInfo } from 'node:os';
import { join, resolve, sep } from 'node:path';

const exe = process.argv[2] && resolve(process.argv[2]);
const out = resolve(process.argv[3] ?? join(process.cwd(), 'docs', 'screenshots'));
if (!exe || !existsSync(exe)) { console.error('Usage: node tests/live/capture-screenshots.mjs <SkillHub.exe> [output folder]'); process.exit(2); }
const home = join(tmpdir(), 'skillhub-demo-' + process.pid);
if (!resolve(home).startsWith(resolve(tmpdir()) + sep)) throw new Error('The demo profile must live in the temp folder.');
const port = String(9400 + (process.pid % 400));
const delay = ms => new Promise(done => setTimeout(done, ms));

// Words that must never appear in a screenshot. Only counted in the log, never printed.
const realSkills = (() => {
  try { return readdirSync(join(homedir(), '.skillhub', 'skills')).filter(name => !name.startsWith('.') && name.length > 3 && name !== '00-skillhub-bootstrap'); } catch { return []; }
})();
const forbidden = [userInfo().username, homedir(), homedir().replaceAll('\\', '/'), ...realSkills].filter(Boolean);

// --- A generic demo profile -------------------------------------------------------------------------------------------
const skill = (name, description, body) => `---\nname: ${name}\ndescription: ${description}\n---\n\n# ${name}\n\n${body}\n`;
const demo = {
  '.claude/skills/pdf-forms/SKILL.md': skill('pdf-forms', 'Fill and check PDF forms. Use when a task mentions a PDF form, AcroForm fields or a form to complete.', 'Read every field first, then fill them in order and verify the result.'),
  '.claude/skills/pdf-forms/reference.md': '# Field types\n\nText, checkbox, radio and signature fields.\n',
  '.claude/skills/react-testing/SKILL.md': skill('react-testing', 'Write React component tests. Use when adding or fixing tests for React components.', 'Test behaviour through the DOM with Testing Library.'),
  '.claude/skills/commit-messages/SKILL.md': skill('commit-messages', 'Write clear commit messages. Use before every git commit.', 'Imperative subject under 72 characters, then the why.'),
  '.claude/skills/incident-runbook/SKILL.md': skill('incident-runbook', 'Run a production incident. Use when an alert fires or a service is down.', 'Stabilize, communicate, then find the cause.'),
  '.claude/skills/api-docs/SKILL.md': skill('api-docs', 'Document HTTP APIs. Use when an endpoint is added or changed.', 'One example request and response per endpoint.'),
  '.agents/skills/react-testing/SKILL.md': skill('react-testing', 'Write React component tests. Use when adding or fixing tests for React components.', 'Use Vitest with jsdom and mock network calls.'),
  '.agents/skills/sql-review/SKILL.md': skill('sql-review', 'Review SQL migrations. Use when a migration or schema change is in a diff.', 'Check locks, defaults on large tables and rollback steps.'),
  '.agents/skills/terraform-plan/SKILL.md': skill('terraform-plan', 'Read Terraform plans. Use before applying infrastructure changes.', 'List every destroy and replace first.'),
  '.codex/skills/sql-review/SKILL.md': skill('sql-review', 'Review SQL migrations. Use when a migration or schema change is in a diff.', 'Check locks, defaults on large tables and rollback steps.'),
  '.gemini/skills/playwright-e2e/SKILL.md': skill('playwright-e2e', 'Write Playwright end-to-end tests. Use for browser flows such as sign-in or checkout.', 'Prefer role locators and web-first assertions.'),
  '.claude/projects/.keep': '',
  'Projects/acme-web/README.md': '# acme-web\n',
  'Projects/game-studio/arena/README.md': '# arena\n',
  'Projects/game-studio/racer/README.md': '# racer\n'
};
for (const [relative, content] of Object.entries(demo)) {
  const path = join(home, ...relative.split('/'));
  await mkdir(join(path, '..'), { recursive: true });
  await writeFile(path, content);
}

// --- Launch the app on a hidden desktop --------------------------------------------------------------------------------
const app = spawn('ghostrun', ['-t', '900', '--', exe, '--home', home], {
  env: { ...process.env, WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS: '--remote-debugging-port=' + port }, stdio: 'ignore'
});
let socket;
try {
  let page;
  for (let attempt = 0; attempt < 90 && !page; attempt++) {
    try { page = (await (await fetch(`http://127.0.0.1:${port}/json/list`)).json()).find(t => t.type === 'page' && t.url.startsWith('http://127.0.0.1:')); } catch { /* starting */ }
    if (!page) await delay(1000);
  }
  if (!page) throw new Error('The demo SkillHub window did not open.');
  socket = new WebSocket(page.webSocketDebuggerUrl);
  await new Promise(done => socket.addEventListener('open', done, { once: true }));
  let id = 0;
  const pending = new Map();
  socket.addEventListener('message', event => { const message = JSON.parse(event.data); pending.get(message.id)?.(message); });
  const send = (method, params = {}) => new Promise((done, fail) => {
    const requestId = ++id;
    pending.set(requestId, message => message.error ? fail(new Error(message.error.message)) : done(message.result));
    socket.send(JSON.stringify({ id: requestId, method, params }));
  });
  const evaluate = async expression => {
    const result = await send('Runtime.evaluate', { expression, awaitPromise: true, returnByValue: true });
    if (result.exceptionDetails) throw new Error(result.exceptionDetails.exception?.description ?? 'evaluation failed');
    return result.result.value;
  };
  const until = async (expression, label, timeout = 120000) => {
    const end = Date.now() + timeout;
    while (Date.now() < end) { if (await evaluate(expression)) return; await delay(300); }
    throw new Error('Timed out waiting for ' + label);
  };
  const click = selector => evaluate(`document.querySelector(${JSON.stringify(selector)})?.click()`);
  const textButton = text => evaluate(`[...document.querySelectorAll("button")].find(b => !b.closest("[hidden]") && b.textContent.trim() === ${JSON.stringify(text)})?.click()`);
  // The demo profile is the app's home folder: show it as ~ (both slash styles).
  const tidy = () => evaluate(`(() => {
    const prefixes = ${JSON.stringify([home, home.replaceAll('\\', '/')])};
    const fix = text => prefixes.reduce((value, prefix) => value.split(prefix).join('~'), text);
    const walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
    while (walker.nextNode()) { const next = fix(walker.currentNode.textContent); if (next !== walker.currentNode.textContent) walker.currentNode.textContent = next; }
    for (const input of document.querySelectorAll('input, textarea')) input.value = fix(input.value);
    for (const element of document.querySelectorAll('[title]')) element.title = fix(element.title);
  })()`);
  const shot = async name => {
    await tidy();
    // A demo build may be older than the latest release: its update strip is not part of the screenshot.
    await evaluate('document.getElementById("update-banner").hidden = true; document.activeElement?.blur?.()');
    await delay(500);
    const visible = await evaluate(`[document.body.innerText, ...[...document.querySelectorAll('input, textarea')].map(i => i.value),
      ...[...document.querySelectorAll('[title]')].map(e => e.title)].join('\\n').toLowerCase()`);
    const leaks = forbidden.filter(word => visible.includes(word.toLowerCase()));
    if (leaks.length) {
      if (process.env.SKILLHUB_SHOW_LEAKS === '1') console.error('Matched: ' + leaks.join(', '));
      throw new Error(`Refusing to save ${name}.png: ${leaks.length} personal term(s) are visible (SKILLHUB_SHOW_LEAKS=1 lists them).`);
    }
    const { data } = await send('Page.captureScreenshot', { format: 'png' });
    await writeFile(join(out, name + '.png'), Buffer.from(data, 'base64'));
    console.log('saved ' + name + '.png (checked against ' + forbidden.length + ' personal terms)');
  };
  await mkdir(out, { recursive: true });
  await send('Emulation.setDeviceMetricsOverride', { width: 1440, height: 900, deviceScaleFactor: 1, mobile: false });

  // 1. Inspect-only first launch.
  await until('document.querySelector("dialog.inspect-sheet[open] .inspect-steps")', 'inspect sheet');
  await delay(800);
  await shot('inspect');

  // Enable sync, then set up a small realistic library.
  await evaluate(`(async () => {
    const { api } = await import('/js/api.js');
    await api.enableSync();
    await api.setScope({ scope: 'project', names: ['incident-runbook', 'terraform-plan', 'playwright-e2e'] });
    await api.onboarding(true);
  })()`);
  await evaluate('location.reload()');
  await until('document.readyState === "complete" && document.documentElement.dataset.mode === "active" && document.querySelector("#library-results .result-button")', 'library');
  await evaluate('document.querySelector("dialog[open]")?.close()');

  // 2. Library: personal skills, budget and help buttons.
  await click('[data-route=library]');
  await click('[data-control=category-user]');
  await delay(1000);
  await shot('library');

  // 3. Projects: a project and an umbrella folder.
  await evaluate(`(async () => {
    const { api } = await import('/js/api.js');
    const web = await api.addWorkspace(${JSON.stringify(join(home, 'Projects', 'acme-web'))}, 'acme-web');
    await api.updateWorkspace(web.id, { skills: ['playwright-e2e', 'terraform-plan', 'pdf-forms'], targets: ['claude', 'codex', 'gemini'] });
    const studio = await api.addWorkspace(${JSON.stringify(join(home, 'Projects', 'game-studio'))}, 'game-studio');
    await api.updateWorkspace(studio.id, { skills: ['incident-runbook'], targets: ['claude', 'codex'], umbrella: true });
    return web.id;
  })()`);
  await click('[data-route=projects]');
  await until('[...document.querySelectorAll("#projects-screen .workspace-tab")].some(b => b.textContent.includes("acme-web"))', 'projects');
  await evaluate('[...document.querySelectorAll("#projects-screen .workspace-tab")].find(b => b.textContent.includes("acme-web")).click()');
  await until('document.querySelectorAll("#projects-screen .workspace-card").length >= 3', 'project cards');
  await delay(800);
  await shot('projects');

  // 4. Explore: a public repository with a bundle preview open.
  await click('[data-route=explore]');
  await until('[...(document.querySelector("#explore-screen select")?.options ?? [])].some(o => o.value === "anthropics/skills")', 'explore sources');
  await evaluate(`(() => { const select = document.querySelector("#explore-screen select"); select.value = "anthropics/skills"; select.dispatchEvent(new Event("change", { bubbles: true })); })()`);
  await until('document.querySelectorAll("#explore-screen .result-row").length > 5', 'repository');
  await evaluate(`[...document.querySelectorAll("#explore-screen .result-button")].find(row => /skill.creator/i.test(row.textContent))?.click()`);
  await until('document.querySelector("#explore-preview .file-tabs, #explore-preview .file-picker")', 'bundle preview');
  await delay(1000);
  await shot('explore');

  // 5. Editor on a demo skill.
  await click('[data-route=library]');
  await click('[data-control=category-user]');
  await until('document.querySelector("[data-control=row-pdf-forms]")', 'pdf-forms');
  await click('[data-control=row-pdf-forms]');
  await until('[...document.querySelectorAll("#reader-screen button")].some(b => b.textContent.trim() === "Edit skill")', 'reader');
  await textButton('Edit skill');
  await until('document.querySelector(".editor-workspace .editor-toolbar")', 'editor');
  await delay(1200);
  await shot('editor');
  await send('Emulation.clearDeviceMetricsOverride').catch(() => {});
} finally {
  socket?.close();
  app.kill();
  await delay(1500);
  await rm(home, { recursive: true, force: true, maxRetries: 5, retryDelay: 500 });
}
