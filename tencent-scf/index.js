// EntryLens · 快速试用通道（腾讯云 SCF · Web 函数）
//
// 作用：客户端只认识一个叫 el-lite 的模型别名，真实厂商、真实模型名、Key 全留在这里。
// 客户端拿不到 Key，也看不出背后是谁。
//
// 为什么用「Web 函数」而不是普通云函数：
//   普通云函数的 handler 是「返回一个值，平台把它整体发回去」，
//   做不到边生成边推送；本程序弹窗是流式吐字的，必须走 Web 函数
//   （本质就是一个监听端口的 HTTP 服务器，SSE 天然支持）。
//
// 零依赖：只用 Node 内置模块，代码包直接传 index.js 一个文件即可。
//
// 环境变量（控制台 → 函数配置 → 环境变量）：
//   SF_KEY        硅基流动的 Key
//   REAL_MODEL    真实模型，默认 deepseek-ai/DeepSeek-V4-Flash
//   ENABLED       填 "false" 关闭通道；不填视为开启
//   DAILY_TOTAL   全局每天最多调用次数，默认 150
//   DAILY_DEVICE  单设备每天上限，默认 25

'use strict';

const http = require('http');

const PORT = Number(process.env.PORT) || 9000;
const ALIAS = 'el-lite';
const UPSTREAM = 'https://api.siliconflow.cn/v1/chat/completions';
// 划词查询是「解释一句、提取一句」的短任务，要的是首字快。
// DeepSeek-V4-Flash 默认开思考（上游默认 enable_thinking=true，先想十几秒再出字），
// 下面补了 enable_thinking:false 把它按到非思考模式，首字才回到几百毫秒。
// 换回 Qwen3-30B-A3B-Instruct 只需要改 REAL_MODEL 环境变量，代码不用动。
const DEFAULT_MODEL = 'deepseek-ai/DeepSeek-V4-Flash';
const DEFAULT_TOTAL = 150;
const DEFAULT_DEVICE = 25;
const MAX_TOKENS_CAP = 800;
const MAX_MESSAGES = 6;
const MAX_CHARS = 3000;
const MAX_BODY = 512 * 1024;

// 当日计数放实例内存：Web 函数实例闲置一段时间会被回收，计数随之清零。
// 也就是说这是「防手滑」，不是「防攻击」。真正的成本上限是上游 Key 的余额，
// 为了几十个人的量去挂 Redis（最便宜的按量实例也要四十几块一个月）不值当。
let counter = { day: '', total: 0, devices: new Map() };
const BOOT_AT = new Date();

function rollDay() {
  const day = beijingDay();
  if (counter.day !== day) {
    counter = { day, total: 0, devices: new Map() };
  }
  return counter;
}

const server = http.createServer((req, res) => {
  handle(req, res).catch((err) => {
    console.error('handler error', err);
    if (!res.headersSent) fail(res, 500, '试用通道出错了，稍后再试。');
    else res.end();
  });
});

server.listen(PORT, '0.0.0.0', () => {
  console.log(`entrylens free channel listening on ${PORT}, model=${realModel()}`);
});

async function handle(req, res) {
  // 健康检查：部署完先在浏览器打开这个地址，看到 {"ok":true} 就说明函数活了
  if (req.method === 'GET') {
    // /diag 连打两次对比 boot 值：一样就是同一个实例（说明不慢在冷启动），
    // 不一样就是每次请求都在起新容器 —— 那才叫冷启动慢。
    if ((req.url || '').split('?')[0] === '/diag') {
      // 带上额度：改完限额不用真发 40 次请求，看一眼就够
      const dev = String(req.headers['x-el-device'] || '').slice(0, 64);
      const c = rollDay();
      return json(res, 200, {
        boot: BOOT_AT.toISOString(),
        uptime: Math.round(process.uptime()),
        node: process.version,
        model: realModel(),
        day: beijingDay(),
        total: c.total,
        totalLimit: num(process.env.DAILY_TOTAL, DEFAULT_TOTAL),
        deviceLimit: num(process.env.DAILY_DEVICE, DEFAULT_DEVICE),
        deviceUsed: dev ? c.devices.get(dev) || 0 : null,
      });
    }
    return json(res, 200, { ok: true, enabled: enabled() });
  }

  if (req.method !== 'POST') return fail(res, 405, '只接受 POST。');

  const t0 = Date.now();

  if (!enabled()) return fail(res, 503, '试用通道已关闭，请在设置里填自己的 Key。');
  if (!process.env.SF_KEY) return fail(res, 503, '试用通道未配置。');
  if (disabledByBalance()) return fail(res, 503, '试用通道已停用，请在设置里填自己的 Key。');

  let raw;
  try {
    raw = await readBody(req);
  } catch {
    return fail(res, 413, '请求内容过长。');
  }

  let payload;
  try {
    payload = JSON.parse(raw);
  } catch {
    return fail(res, 400, '请求格式不对。');
  }

  // 只认别名：客户端传真模型名一律拒，免得被拿去跑贵的模型
  if (payload.model !== ALIAS) return fail(res, 400, '不支持的模型。');

  const messages = sanitizeMessages(payload.messages);
  if (!messages) return fail(res, 400, '请求内容为空或过长。');

  const device = String(req.headers['x-el-device'] || 'anon').slice(0, 64);
  const c = rollDay();
  const totalLimit = num(process.env.DAILY_TOTAL, DEFAULT_TOTAL);
  const deviceLimit = num(process.env.DAILY_DEVICE, DEFAULT_DEVICE);

  // 全局额度先查：它是成本闸门，单设备额度只是体面
  if (c.total >= totalLimit) {
    return fail(res, 429, '今天的试用次数用完了，明天再来，或在设置里填自己的 Key。');
  }
  const used = c.devices.get(device) || 0;
  if (used >= deviceLimit) {
    return fail(res, 429, '这台设备的试用次数用完了，明天再来，或在设置里填自己的 Key。');
  }

  c.total += 1;
  c.devices.set(device, used + 1);

  const stream = payload.stream === true;
  const body = {
    model: realModel(),
    messages,
    stream,
    // 客户端不再发 max_tokens（截断用户看不到原因），这里统一按上限给足
    max_tokens: MAX_TOKENS_CAP,
    temperature: clamp(num(payload.temperature, 0.7), 0, 1.5),
  };

  // 客户端本来会发 thinking:{type:"disabled"}，这里被清洗掉了，得补回来：
  // 硅基流动的字段叫 enable_thinking（不是 DeepSeek 原厂那个 thinking 对象），
  // 不开成 false 就会先想十几秒才出第一个字。
  if (/deepseek/i.test(body.model)) body.enable_thinking = false;

  let upstream;
  const t1 = Date.now();
  try {
    upstream = await fetch(UPSTREAM, {
      method: 'POST',
      headers: {
        Authorization: `Bearer ${process.env.SF_KEY}`,
        'Content-Type': 'application/json',
      },
      body: JSON.stringify(body),
      signal: AbortSignal.timeout(120000),
    });
  } catch (err) {
    console.error('upstream fetch failed', err && err.message, `after ${Date.now() - t1}ms`);
    return fail(res, 502, '试用通道连不上上游，稍后再试。');
  }

  console.log(`timing upstream=${Date.now() - t1}ms total=${Date.now() - t0}ms model=${body.model} device=${device}`);

  // 失败一律换成本地文案：上游报错里带着平台名、余额、模型全名，
  // 原样透出去等于把「背后是谁」写在脸上。
  if (!upstream.ok) {
    const text = await upstream.text().catch(() => '');
    console.warn('upstream', upstream.status, text.slice(0, 300));

    // 余额不足这类一次性的死局，直接把通道关掉，别让后面每个人都在等超时
    if (/insufficient|balance|余额/i.test(text)) markBalanceEmpty();

    const status = upstream.status === 429 ? 429 : 502;
    return fail(res, status, '试用通道暂时不可用，稍后再试，或在设置里填自己的 Key。');
  }

  if (stream) return pipeStream(upstream, res);
  return pipeJson(upstream, res);
}

// 流式：边读上游边写回，顺手把每个 chunk 里的 model 改回别名。
// 上游 SSE 每行都带 "model":"deepseek-ai/..."，原样透传等于自己公布平台。
async function pipeStream(upstream, res) {
  res.writeHead(200, {
    'Content-Type': 'text/event-stream; charset=utf-8',
    'Cache-Control': 'no-cache, no-transform',
    Connection: 'keep-alive',
    'X-Accel-Buffering': 'no',
  });

  const reader = upstream.body.getReader();
  const decoder = new TextDecoder();
  let buf = '';

  try {
    for (;;) {
      const { done, value } = await reader.read();
      if (done) break;

      buf += decoder.decode(value, { stream: true });

      // 按行切：最后一段可能被截断，留到下一轮再处理
      const cut = buf.lastIndexOf('\n');
      if (cut < 0) continue;

      const ready = buf.slice(0, cut + 1);
      buf = buf.slice(cut + 1);
      res.write(maskLines(ready));
    }

    if (buf) res.write(maskLines(buf));
  } catch (err) {
    console.error('stream error', err);
  } finally {
    res.end();
  }
}

// 非流式：只留正文，其余字段全部重造，避免带上上游的 id、模型名、用量
async function pipeJson(upstream, res) {
  let data;
  try {
    data = await upstream.json();
  } catch {
    return fail(res, 502, '试用通道返回格式异常。');
  }

  const content = data?.choices?.[0]?.message?.content ?? '';
  json(res, 200, {
    id: 'el',
    object: 'chat.completion',
    created: Math.floor(Date.now() / 1000),
    model: ALIAS,
    choices: [
      { index: 0, message: { role: 'assistant', content }, finish_reason: 'stop' },
    ],
  });
}

function maskLines(text) {
  return text
    .split('\n')
    .map((line) => {
      const trimmed = line.trim();
      if (!trimmed.startsWith('data:')) return line;

      const raw = trimmed.slice(5).trim();
      if (!raw || raw === '[DONE]') return line;

      try {
        const obj = JSON.parse(raw);
        if (obj && obj.model) obj.model = ALIAS;
        // 万一上游不认 enable_thinking 又自己开了思考，reasoning_content 会被
        // 客户端的兜底逻辑当成正文显示出来 —— 用户会看到一段内心独白。
        // 这里直接摘掉，只放正文过去。
        const delta = obj && obj.choices && obj.choices[0] && obj.choices[0].delta;
        if (delta && delta.reasoning_content) delete delta.reasoning_content;
        return `data: ${JSON.stringify(obj)}`;
      } catch {
        return line;
      }
    })
    .join('\n');
}

function sanitizeMessages(raw) {
  if (!Array.isArray(raw) || raw.length === 0) return null;

  const kept = [];
  for (const item of raw.slice(-MAX_MESSAGES)) {
    if (!item || typeof item.content !== 'string') continue;
    const content = item.content.slice(0, MAX_CHARS);
    if (!content) continue;
    kept.push({ role: item.role === 'assistant' ? 'assistant' : 'user', content });
  }

  return kept.length > 0 ? kept : null;
}

function readBody(req) {
  return new Promise((resolve, reject) => {
    let size = 0;
    const chunks = [];

    req.on('data', (chunk) => {
      size += chunk.length;
      if (size > MAX_BODY) {
        reject(new Error('too large'));
        req.destroy();
        return;
      }
      chunks.push(chunk);
    });
    req.on('end', () => resolve(Buffer.concat(chunks).toString('utf8')));
    req.on('error', reject);
  });
}

function json(res, status, obj) {
  const text = JSON.stringify(obj);
  res.writeHead(status, {
    'Content-Type': 'application/json; charset=utf-8',
    'Content-Length': Buffer.byteLength(text),
  });
  res.end(text);
}

function fail(res, status, message) {
  json(res, status, { error: { message, type: 'el_free_channel' } });
}

function enabled() {
  return String(process.env.ENABLED ?? 'true').toLowerCase() !== 'false';
}

function realModel() {
  return process.env.REAL_MODEL || DEFAULT_MODEL;
}

// 余额空了就彻底停：否则每次请求都要等上游超时，客户端表现像是网络坏了
let balanceEmpty = false;
function markBalanceEmpty() {
  balanceEmpty = true;
}
function disabledByBalance() {
  return balanceEmpty;
}

function beijingDay() {
  return new Date(Date.now() + 8 * 3600 * 1000).toISOString().slice(0, 10);
}

function num(value, fallback) {
  const n = Number(value);
  return Number.isFinite(n) ? n : fallback;
}

function clamp(n, min, max) {
  return Math.min(Math.max(n, min), max);
}
