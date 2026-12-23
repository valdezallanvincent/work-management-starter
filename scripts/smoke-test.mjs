// Checks a running copy of the application from the outside, the way a browser uses it. It works the same
// for the normal version, the microservices version and Kubernetes. Needs Node 20 or later.
//
//   node scripts/smoke-test.mjs [http://localhost:8080] [--ai on|off]
//
// Reads the demo password from SEED_DEFAULT_PASSWORD, or else from .env. With --ai it also checks that the
// assistant is on or off. It leaves one archived project behind for each run.
import { readFileSync } from 'node:fs';
import { setTimeout as sleep } from 'node:timers/promises';
import { parseArgs } from 'node:util';

const { values, positionals } = parseArgs({ allowPositionals: true, options: { ai: { type: 'string' } } });
const baseUrl = positionals[0] ?? 'http://localhost:8080';
const password = process.env.SEED_DEFAULT_PASSWORD ?? readFileSync(new URL('../.env', import.meta.url), 'utf8').match(/^SEED_DEFAULT_PASSWORD=(.*)$/m)[1].trim();
const MANAGER = 'dana.reyes@kestrel-logistics.test';
const MEMBER = 'lena.fischer@kestrel-logistics.test';

let failures = 0;
async function check(name, action) {
  try {
    await action();
    console.log(`  ok    ${name}`);
  } catch (error) {
    failures++;
    console.log(`  FAIL  ${name}\n        ${error.message}`);
  }
}

function expect(condition, message) {
  if (!condition) {
    throw new Error(message);
  }
}

/** Sends one request and fails on any other status than the expected one. */
async function call(session, method, path, body, expected = 200) {
  const response = await fetch(baseUrl + path, {
    method,
    headers: { 'Content-Type': 'application/json', ...(session && { Authorization: `Bearer ${session.accessToken}` }) },
    body: body === undefined ? undefined : JSON.stringify(body),
  });
  if (response.status === 429) {
    // Several runs within a minute can reach the limit for signing in.
    const seconds = Number(response.headers.get('retry-after'));
    expect(seconds >= 1 && seconds <= 60, `Retry-After is ${response.headers.get('retry-after')}`);
    console.log(`        (waiting ${seconds} seconds, as the rate limit asks)`);
    await sleep(seconds * 1000);
    return call(session, method, path, body, expected);
  }
  const text = await response.text();
  expect(response.status === expected, `${method} ${path} gave ${response.status} instead of ${expected}: ${text.slice(0, 200)}`);
  return text && response.headers.get('content-type')?.includes('json') ? JSON.parse(text) : text;
}

/** Messages are handled in the background, so their effect takes a moment. */
async function until(description, action, seconds = 60) {
  const end = Date.now() + seconds * 1000;
  for (;;) {
    const result = await action();
    if (result) {
      return result;
    }
    expect(Date.now() < end, `${description} did not happen within ${seconds} seconds`);
    await sleep(1000);
  }
}

console.log(`Checking ${baseUrl}`);
let manager, member, project, item;
const key = `T${Date.now().toString(36).slice(-7).toUpperCase()}`;

await check('The web page loads with its security policy and without inline scripts', async () => {
  const response = await until('The web server answering', () => fetch(baseUrl).catch(() => null));
  const html = await response.text();
  expect(response.ok && html.includes('<app-root'), `The page did not load (${response.status})`);
  expect(response.headers.get('content-security-policy')?.includes("script-src 'self'"), 'The Content-Security-Policy header is missing');
  expect(!/<script>|<script [^>]*>[^<]|onload=/.test(html), 'The page contains inline script, which the policy blocks');
});

await check('The API and what it depends on are ready', async () => {
  const health = await call(null, 'GET', '/health/ready');
  expect(health.status === 'Healthy', JSON.stringify(health));
});

await check('API answers have the security headers once and are not stored', async () => {
  const { headers } = await fetch(`${baseUrl}/api/v1/projects`);
  // A header that is sent twice arrives here as "nosniff, nosniff".
  expect(headers.get('x-content-type-options') === 'nosniff', `X-Content-Type-Options is ${headers.get('x-content-type-options')}`);
  expect(headers.get('cache-control') === 'no-store', `Cache-Control is ${headers.get('cache-control')}`);
});

await check('A request that is too large gets a normal error', async () => {
  const problem = await call(null, 'POST', '/api/v1/auth/login', { email: MANAGER, password: 'x'.repeat(1_200_000) }, 413);
  expect(problem.status === 413 && problem.detail, `The answer is ${JSON.stringify(problem).slice(0, 200)}`);
});

await check('A wrong password is refused', () => call(null, 'POST', '/api/v1/auth/login', { email: MANAGER, password: 'wrong password' }, 401));

await check('A manager and a member can sign in', async () => {
  manager = await call(null, 'POST', '/api/v1/auth/login', { email: MANAGER, password });
  member = await call(null, 'POST', '/api/v1/auth/login', { email: MEMBER, password });
});
if (!manager || !member) {
  console.log('Cannot go on without signing in.');
  process.exit(1);
}

await check('Every part of the API refuses requests without a token', async () => {
  for (const path of ['/api/v1/projects', '/api/v1/notifications', '/api/v1/assistant']) {
    await call(null, 'GET', path, undefined, 401);
  }
});

await check('A manager can create a project and assign work in it', async () => {
  project = await call(manager, 'POST', '/api/v1/projects', { key, name: `Smoke test ${key}`, ownerId: manager.user.id }, 201);
  item = await call(manager, 'POST', '/api/v1/work-items', {
    projectId: project.id, title: `Replace label printer ${key}`, description: 'The printer in Leeds jams.', priority: 'High', assigneeId: member.user.id,
  }, 201);
});

await check('The assignee is notified and can mark that as read', async () => {
  const find = async () => (await call(member, 'GET', '/api/v1/notifications')).items.find((n) => n.workItemId === item.id);
  const notification = await until('The notification', find);
  expect(notification.message.startsWith(manager.user.displayName), `Unexpected text: ${notification.message}`);
  await call(member, 'POST', `/api/v1/notifications/${notification.id}/read`, undefined, 204);
  expect((await find()).readAtUtc, 'The notification is still unread');
});

await check('The assignee can work on the item, and an outdated change is refused', async () => {
  const started = await call(member, 'PUT', `/api/v1/work-items/${item.id}/status`, { status: 'InProgress', rowVersion: item.rowVersion });
  expect(started.status === 'InProgress', `The status is ${started.status}`);
  await call(manager, 'PUT', `/api/v1/work-items/${item.id}/priority`, { priority: 'Low', rowVersion: item.rowVersion }, 409);
  await call(member, 'POST', `/api/v1/work-items/${item.id}/comments`, { body: 'Waiting for a spare roller from the supplier.' }, 201);
});

if (values.ai === 'off') {
  await check('With AI off, the assistant says so', async () => {
    expect((await call(member, 'GET', '/api/v1/assistant')).enabled === false, 'The assistant is on');
    await call(member, 'POST', '/api/v1/assistant/similar-work-items', { projectId: project.id, title: 'Replace label printer' }, 404);
  });
}

if (values.ai === 'on') {
  const similar = async (title) => call(member, 'POST', '/api/v1/assistant/similar-work-items', { projectId: project.id, title });

  await check('The assistant finds a similar work item', async () => {
    expect((await call(member, 'GET', '/api/v1/assistant')).enabled, 'The assistant is off');
    const [match] = await until('Indexing the work item', async () => {
      const matches = await similar(`Replace label printer ${key}`);
      return matches.length > 0 && matches;
    });
    expect(match.id === item.id, `It found ${match.title}`);
  });

  await check('The assistant answers from a comment and names it as the source', async () => {
    const answer = await until('An answer', async () => {
      const result = await call(member, 'POST', `/api/v1/assistant/projects/${project.id}/questions`, { question: 'What are we waiting for from the supplier?' });
      return result.sources.some((s) => s.isComment) && result;
    }, 90);
    expect(answer.sources.every((s) => s.workItemId === item.id), 'A source is from another work item');
    console.log(`        answer: ${answer.answer}`);
  });
}

await check('A finished project can be archived', async () => {
  const current = await call(member, 'GET', `/api/v1/work-items/${item.id}`);
  await call(member, 'PUT', `/api/v1/work-items/${item.id}/status`, { status: 'Cancelled', rowVersion: current.rowVersion });
  const archived = await call(manager, 'POST', `/api/v1/projects/${project.id}/archive`, { rowVersion: project.rowVersion });
  expect(archived.status === 'Archived', `The project is ${archived.status}`);
});

console.log(failures === 0 ? 'All checks passed.' : `${failures} checks failed.`);
process.exit(failures === 0 ? 0 : 1);
